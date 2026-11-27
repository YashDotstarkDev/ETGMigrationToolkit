using System.Collections.Immutable;
using System.Data;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Xml.Linq;
using CMS.ContentEngine;
using CMS.Core;
using CMS.DataEngine;
using CMS.FormEngine;
using CMS.Modules;
using Kentico.Xperience.UMT.Services;
using MediatR;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

using Migration.Tool.Common;
using Migration.Tool.Common.Abstractions;
using Migration.Tool.Common.Enumerations;
using Migration.Tool.Common.Helpers;
using Migration.Tool.Common.MigrationProtocol;
using Migration.Tool.Common.Services;
using Migration.Tool.Common.Services.BulkCopy;
using Migration.Tool.KXP.Api;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source.Contexts;
using Migration.Tool.Source.Helpers;
using Migration.Tool.Source.Mappers;
using Migration.Tool.Source.Model;
using Migration.Tool.Source.Providers;
using Newtonsoft.Json;

namespace Migration.Tool.Source.Handlers;

public class MigrateCustomModulesCommandHandler(
    ILogger<MigrateCustomModulesCommandHandler> logger,
    KxpClassFacade kxpClassFacade,
    IEntityMapper<ICmsClass, DataClassInfo> dataClassMapper,
    IEntityMapper<ICmsResource, ResourceInfo> resourceMapper,
    IEntityMapper<AlternativeFormMapperSource, AlternativeFormInfo> alternativeFormMapper,
    ToolConfiguration toolConfiguration,
    PrimaryKeyMappingContext primaryKeyMappingContext,
    IProtocol protocol,
    BulkDataCopyService bulkDataCopyService,
    FieldMigrationService fieldMigrationService,
    ModelFacade modelFacade,
    ClassMappingProvider classMappingProvider,
    IUmtMapper<CustomModuleItemMapperSource> contentItemMapper,
    IImporter importer,
    InvokedCommands invokedCommands)
    : IRequestHandler<MigrateCustomModulesCommand, CommandResult>
{
    public async Task<CommandResult> Handle(MigrateCustomModulesCommand request, CancellationToken cancellationToken)
    {
        var entityConfiguration = toolConfiguration.EntityConfigurations.GetEntityConfiguration<DataClassInfo>();

        await MigrateResources(cancellationToken);

        await MigrateClasses(entityConfiguration, cancellationToken);

        return new GenericCommandResult();
    }

    private async Task MigrateClasses(EntityConfiguration entityConfiguration, CancellationToken cancellationToken)
    {
        var dataClassEntityConfiguration = toolConfiguration.EntityConfigurations.GetEntityConfiguration<DataClassInfo>();
        var manualMappings = classMappingProvider.ExecuteMappings();

        using var cmsClasses = EnumerableHelper.CreateDeferrableItemWrapper(
            modelFacade.SelectWhere<ICmsClass>("(ClassIsForm=0 OR ClassIsForm IS NULL) AND (ClassIsDocumentType=0 OR ClassIsDocumentType IS NULL)")
                .OrderBy(x => x.ClassID)
        );

        while (cmsClasses.GetNext(out var di))
        {
            var (_, cmsClass) = di;

            DataClassInfo? remappedClass = null;
            var remapped = () => remappedClass is not null;

            if (manualMappings.TryGetValue(cmsClass.ClassName, out var mappedToClass))
            {
                if (toolConfiguration.ClassNamesConvertToContentHub.Contains(cmsClass.ClassName, StringComparer.InvariantCultureIgnoreCase))
                {
                    remappedClass = mappedToClass.target;
                }
                else
                {
                    logger.LogError("Class {ClassName} has custom mapping, but is not listed as to be converted to reusable item by appsettings ConvertClassesToContentHub", cmsClass.ClassName);
                }
            }

            var resource = modelFacade.SelectById<ICmsResource>(cmsClass.ClassResourceID);
            if (resource?.ResourceName.StartsWith("CMS.") == true)
            {
                continue;
            }

            if (cmsClass.ClassIsCustomTable)
            {
                continue;
            }

            if (dataClassEntityConfiguration.ExcludeCodeNames.Contains(cmsClass.ClassName,
                    StringComparer.InvariantCultureIgnoreCase))
            {
                continue;
            }

            if (!remapped())
            {
                if (cmsClass.ClassInheritsFromClassID is { } classInheritsFromClassId && !primaryKeyMappingContext.HasMapping<ICmsClass>(c => c.ClassID, classInheritsFromClassId))
                {
                    // defer migration to later stage
                    if (cmsClasses.TryDeferItem(di))
                    {
                        logger.LogTrace("Class {Class} inheritance parent not found, deferring migration to end. Attempt {Attempt}", Printer.GetEntityIdentityPrint(cmsClass), di.Recurrence);
                    }
                    else
                    {
                        logger.LogErrorMissingDependency(cmsClass, nameof(cmsClass.ClassInheritsFromClassID), cmsClass.ClassInheritsFromClassID, typeof(DataClassInfo));
                        protocol.Append(HandbookReferences
                            .MissingRequiredDependency<ICmsClass>(nameof(ICmsClass.ClassID), classInheritsFromClassId)
                            .NeedsManualAction()
                        );
                    }

                    continue;
                }
            }

            protocol.FetchedSource(cmsClass);

            string? k12ResourceName = modelFacade.SelectById<ICmsResource>(cmsClass.ClassResourceID)?.ResourceName;
            if (k12ResourceName != null && K12SystemResource.All.Contains(k12ResourceName) && !K12SystemResource.ConvertToNonSysResource.Contains(k12ResourceName))
            {
                if (!K12SystemClass.Customizable.Contains(cmsClass.ClassName))
                {
                    logger.LogDebug("Class '{ClassClassName}' is part of system resource '{ResourceName}' and is not customizable", cmsClass.ClassName, cmsClass.ClassName);
                    continue;
                }

                logger.LogInformation("Class '{ClassClassName}' is part of system resource '{ResourceName}' and is customizable => migrated partially", cmsClass.ClassName,
                    cmsClass.ClassName);
            }

            if (entityConfiguration.ExcludeCodeNames.Contains(cmsClass.ClassName, StringComparer.InvariantCultureIgnoreCase))
            {
                protocol.Warning(HandbookReferences.EntityExplicitlyExcludedByCodeName(cmsClass.ClassName, "CustomModule"), cmsClass);
                logger.LogWarning("CmsClass: {ClassName} was skipped => it is explicitly excluded in configuration", cmsClass.ClassName);
                continue;
            }

            var xbkDataClass = kxpClassFacade.GetClass(cmsClass.ClassGUID);

            protocol.FetchedTarget(xbkDataClass);

            DataClassInfo? savedDataClass = remapped() ? remappedClass : SaveClassUsingKxoApi(cmsClass, xbkDataClass);

            if (savedDataClass is not null)
            {
                Debug.Assert(savedDataClass.ClassID != 0, "xbkDataClass.ClassID != 0");
                xbkDataClass = DataClassInfoProvider.ProviderObject.Get(savedDataClass.ClassID);
                await MigrateAlternativeForms(cmsClass, savedDataClass, cancellationToken);

                var codeNameProvider = Service.Resolve<IContentItemCodeNameProvider>();
                if (toolConfiguration.ClassNamesConvertToContentHub.Any(x => cmsClass.ClassName.Equals(x, StringComparison.InvariantCultureIgnoreCase)))
                {
                    var fi = new FormInfo(cmsClass.ClassFormDefinition);

                    string? guidColumn = fi.GetFields(true, true).FirstOrDefault(x => x.Caption == "GUID" && x.DataType == KsFieldDataType.Guid)?.Name;
                    if (guidColumn is null)
                    {
                        logger.LogError($"Guid column not found for class {cmsClass.ClassName}");
                        continue;
                    }

                    string? lastModifiedColumn = fi.GetFields(true, true).FirstOrDefault(x => x.Caption == "Last modified" && x.DataType == KsFieldDataType.DateTime)?.Name;
                    if (lastModifiedColumn is null)
                    {
                        logger.LogWarning($"Last modified column not found for class {cmsClass.ClassName}. Current date will be used.");
                    }

                    DateTime now = DateTime.Now;
                    int counter = 1;
                    var items = modelFacade.SelectAllAsDictionary(cmsClass.ClassTableName!);
                    foreach (var item in items)
                    {
                        if (item is null)
                        {
                            continue;
                        }

                        Guid sourceGuid = (Guid)item[guidColumn!]!;
                        DateTime lastModifiedDate = lastModifiedColumn is not null ? (DateTime)item[lastModifiedColumn]! : now;

                        string name = await codeNameProvider.Get($"{xbkDataClass.ClassName}-{counter++}");

                        string displayName = string.Empty;
                        if (toolConfiguration.CustomModuleClassDisplayNamePatterns is { } displayNamePatterns
                            && displayNamePatterns.TryGetValue(cmsClass.ClassName, out string? pattern)
                            && pattern is not null)
                        {
                            displayName = pattern;
                            foreach (var kv in item)
                            {
                                displayName = displayName.Replace($"{{{kv.Key}}}", kv.Value?.ToString() ?? string.Empty);
                            }
                        }
                        displayName = string.IsNullOrEmpty(displayName) ? name : displayName;

                        CustomModuleItemMapperSource src = new(name, displayName, sourceGuid, lastModifiedDate, cmsClass, xbkDataClass, item!);
                        var models = contentItemMapper.Map(src);
                        foreach (var umtModel in models)
                        {
                            switch (await importer.ImportAsync(umtModel))
                            {
                                case { Success: false } result:
                                {
                                    logger.LogError("Failed to import: {Exception}, {ValidationResults}", result.Exception, JsonConvert.SerializeObject(result.ModelValidationResults));
                                    break;
                                }
                                default:
                                    break;
                            }
                        }
                    }
                }
                else
                {
                    #region Migrate coupled data class data

                    if (cmsClass.ClassShowAsSystemTable is false)
                    {
                        Debug.Assert(xbkDataClass.ClassTableName != null, "k12Class.ClassTableName != null");

                        XNamespace nsSchema = "http://www.w3.org/2001/XMLSchema";
                        XNamespace msSchema = "urn:schemas-microsoft-com:xml-msdata";
                        if (string.IsNullOrEmpty(xbkDataClass.ClassXmlSchema))
                        {
                            logger.LogError("CmsClass: {ClassName} has no XML schema. Migration incomplete", cmsClass.ClassName);
                            continue;
                        }
                        var xDoc = XDocument.Parse(xbkDataClass.ClassXmlSchema);
                        var autoIncrementColumns = xDoc.Descendants(nsSchema + "element")
                            .Where(x => x.Attribute(msSchema + "AutoIncrement")?.Value == "true")
                            .Select(x => x.Attribute("name")?.Value).ToImmutableHashSet();

                        Debug.Assert(autoIncrementColumns.Count == 1, "autoIncrementColumns.Count == 1");

                        var r = (xbkDataClass.ClassTableName, xbkDataClass.ClassGUID, autoIncrementColumns);
                        logger.LogTrace("Class '{ClassGuild}' Resolved as: {Result}", cmsClass.ClassGUID, r);

                        try
                        {
                            // check if data is present in target tables
                            if (bulkDataCopyService.CheckIfDataExistsInTargetTable(xbkDataClass.ClassTableName))
                            {
                                logger.LogWarning("Data exists in target coupled data table '{TableName}' - cannot migrate, skipping form data migration", r.ClassTableName);
                                protocol.Append(HandbookReferences.DataMustNotExistInTargetInstanceTable(xbkDataClass.ClassTableName));
                                continue;
                            }

                            using var mediaStage = await PrepareModuleMediaValues(
                                cmsClass, xbkDataClass, cancellationToken);
                            if (mediaStage is not null)
                            {
                                logger.LogInformation("Prepared {Count} module rows to disk for {ClassName}",
                                    mediaStage.RowCount, cmsClass.ClassName);
                            }

                            var bulkCopyRequest = new BulkCopyRequest(
                                xbkDataClass.ClassTableName,
                                s => true, // s => !autoIncrementColumns.Contains(s),
                                _ => true,
                                20000,
                                ValueInterceptor: mediaStage is null ? null : mediaStage.Intercept,
                                OrderBy: mediaStage?.OrderBy
                            )
                            {
                                UseTransaction = mediaStage is not null,
                                RequireEmptyTarget = mediaStage is not null,
                                ValidateCopy = mediaStage is null ? null : mediaStage.ValidateComplete
                            };

                            logger.LogTrace("Bulk data copy request: {Request}", bulkCopyRequest);
                            bulkDataCopyService.CopyTableToTable(bulkCopyRequest);
                        }
                        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                        {
                            throw;
                        }
                        catch (Exception ex)
                        {
                            logger.LogError(ex, "Error while copying module class {ClassName}", cmsClass.ClassName);
                            protocol.Append(HandbookReferences.InvalidSourceData<ICmsClass>()
                                .WithData(new { ClassName = cmsClass.ClassName, TableName = xbkDataClass.ClassTableName })
                                .WithMessage(ex.Message));
                            // Propagate failure to the command pipeline rather than silently continuing.
                            throw;
                        }
                    }
                }
                #endregion
            }
        }

        // special case - member migration (CMS_User splits into CMS_User and CMS_Member in XbyK)
        await MigrateMemberClass(cancellationToken);
    }


    private async Task<PreparedFieldValueStage?> PrepareModuleMediaValues(
        ICmsClass sourceClass, DataClassInfo targetClass, CancellationToken cancellationToken)
    {
        if (toolConfiguration.MigrateMediaToMediaLibrary)
        {
            return null;
        }

        var sourceForm = new FormInfo(sourceClass.ClassFormDefinition);
        var fields = sourceForm.GetFields(true, true).Where(field =>
            Kx13FormControls.UserControlForText.MediaSelectionControl.Equals(
                field.Settings["controlname"]?.ToString(), StringComparison.InvariantCultureIgnoreCase)).ToArray();
        if (fields.Length == 0)
        {
            return null;
        }
        if (!invokedCommands.Commands.Any(command => command is MigrateMediaLibrariesCommand))
        {
            throw new InvalidOperationException(
                $"Include --media-libraries when migrating Media selection fields in {sourceClass.ClassName}.");
        }
        var targetForm = new FormInfo(targetClass.ClassFormDefinition);
        foreach (var field in fields)
        {
            if (targetForm.GetFormField(field.Name)?.DataType != FieldDataType.ContentItemReference)
            {
                throw new InvalidOperationException(
                    $"Target {sourceClass.ClassName}.{field.Name} must be a content item reference.");
            }
        }

        var keys = sourceForm.GetFields(true, true).Where(field => field.PrimaryKey).ToArray();
        if (keys.Length != 1)
        {
            throw new InvalidOperationException(
                $"Module media preparation requires one primary key: {sourceClass.ClassName}.");
        }
        string primaryKey = keys[0].Name;
        var stage = new PreparedFieldValueStage(primaryKey, fields.Select(field => field.Name), cancellationToken);
        try
        {
            using var connection = new SqlConnection(toolConfiguration.KxConnectionString);
            using var command = connection.CreateCommand();
            var columns = new[] { primaryKey }.Concat(fields.Select(field => field.Name))
                .Select(PreparedFieldValueStage.QuoteIdentifier);
            command.CommandText = $"SELECT {string.Join(", ", columns)} FROM {PreparedFieldValueStage.QuoteIdentifier(sourceClass.ClassTableName!)} ORDER BY {stage.OrderBy}";
            command.CommandTimeout = 1200;
            await connection.OpenAsync(cancellationToken);
            using var reader = await command.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                string key = PreparedFieldValueStage.GetRowKey(reader.GetValue(0));
                var sourceValues = new string?[fields.Length];
                var targetValues = new string?[fields.Length];
                for (int index = 0; index < fields.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var field = fields[index];
                    try
                    {
                        sourceValues[index] = reader.IsDBNull(index + 1) ? null : reader.GetString(index + 1);
                        if (string.IsNullOrWhiteSpace(sourceValues[index]))
                        {
                            continue;
                        }
                        var context = new FieldMigrationContext(field.DataType,
                            field.Settings["controlname"]?.ToString(), field.Name,
                            new CustomModuleSourceObjectContext($"{sourceClass.ClassGUID:D}|{key}"));
                        var migration = fieldMigrationService.GetFieldMigration(context);
                        if (migration is null or FieldMigration)
                        {
                            throw new InvalidOperationException("No executable media value migration is available.");
                        }
                        var result = await migration.MigrateValue(sourceValues[index], context);
                        if (!result.Success || result.MigratedValue is not string value || string.IsNullOrWhiteSpace(value))
                        {
                            throw new InvalidOperationException("Asset converter returned no valid reference.");
                        }
                        // The module path must never copy a raw URL returned by a custom converter.
                        var references = System.Text.Json.JsonDocument.Parse(value);
                        using (references)
                        {
                            var items = references.RootElement;
                            if (items.ValueKind != System.Text.Json.JsonValueKind.Array || items.GetArrayLength() != 1
                                || !items[0].TryGetProperty("Identifier", out var identifier)
                                || identifier.ValueKind != System.Text.Json.JsonValueKind.String
                                || !Guid.TryParse(identifier.GetString(), out var guid) || guid == Guid.Empty)
                            {
                                throw new InvalidOperationException("Expected a single content item Identifier reference.");
                            }
                        }
                        targetValues[index] = value;
                    }
                    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception exception)
                    {
                        throw new InvalidOperationException(
                            $"Module {sourceClass.ClassName}, record {key}, field {field.Name}: {exception.Message}", exception);
                    }
                }
                stage.WriteRow(key, sourceValues, targetValues);
            }
            stage.Seal();
            return stage;
        }
        catch
        {
            stage.Dispose();
            throw;
        }
    }

    private Task MigrateMemberClass(CancellationToken cancellationToken)
    {
        var cmsUser = modelFacade.SelectAll<ICmsClass>().FirstOrDefault(x => x.ClassName == K12SystemClass.cms_user);
        var cmsUserSettings = modelFacade.SelectAll<ICmsClass>().FirstOrDefault(x => x.ClassName == K12SystemClass.cms_usersettings);

        if (cmsUser == null)
        {
            protocol.Warning<ICmsUser>(HandbookReferences.InvalidSourceData<ICmsUser>().WithMessage($"{K12SystemClass.cms_user} class not found"), null);
            return Task.CompletedTask;
        }

        if (cmsUserSettings == null)
        {
            protocol.Warning<ICmsUserSetting>(HandbookReferences.InvalidSourceData<ICmsUserSetting>().WithMessage($"{K12SystemClass.cms_usersettings} class not found"), null);
            return Task.CompletedTask;
        }

        var target = kxpClassFacade.GetClass("CMS.Member");

        PatchClass(cmsUser, out var cmsUserCsi, out var cmsUserFi);
        PatchClass(cmsUserSettings, out var cmsUserSettingsCsi, out var cmsUserSettingsFi);

        var memberFormInfo = new FormInfo(target.ClassFormDefinition);

        string[] includedSystemFields = toolConfiguration.MemberIncludeUserSystemFields?.Split('|', StringSplitOptions.RemoveEmptyEntries) ?? Array.Empty<string>();

        var memberColumns = memberFormInfo.GetColumnNames();

        foreach (string? uColumn in cmsUserFi.GetColumnNames())
        {
            var field = cmsUserFi.GetFormField(uColumn);

            if (
                !memberColumns.Contains(uColumn) &&
                !field.PrimaryKey &&
                !MemberInfoMapper.MigratedUserFields.Contains(uColumn, StringComparer.InvariantCultureIgnoreCase)
                && (includedSystemFields.Contains(uColumn) || !field.System)
            )
            {
                field.System = false; // no longer system field
                memberFormInfo.AddFormItem(field);
            }
        }

        foreach (string? usColumn in cmsUserSettingsFi.GetColumnNames())
        {
            var field = cmsUserSettingsFi.GetFormField(usColumn);

            if (
                !memberColumns.Contains(usColumn) &&
                !field.PrimaryKey
                && (includedSystemFields.Contains(usColumn) || !field.System))
            {
                field.System = false; // no longer system field
                memberFormInfo.AddFormItem(field);
            }
        }

        target.ClassFormDefinition = memberFormInfo.GetXmlDefinition();
        DataClassInfoProvider.ProviderObject.Set(target);
        return Task.CompletedTask;
    }

    private void PatchClass(ICmsClass cmsClass, out ClassStructureInfo classStructureInfo, out FormInfo cmsUserFormInfo)
    {
        classStructureInfo = new ClassStructureInfo(cmsClass.ClassName, cmsClass.ClassXmlSchema, cmsClass.ClassTableName);
        var patcher = new FormDefinitionPatcher(
            logger,
            cmsClass.ClassFormDefinition,
            fieldMigrationService,
            cmsClass.ClassIsForm.GetValueOrDefault(false),
            cmsClass.ClassIsDocumentType,
            false,
            false
        );
        patcher.PatchFields();
        patcher.RemoveCategories();
        string? result = patcher.GetPatched();
        cmsUserFormInfo = new FormInfo(result);
    }

    private Task MigrateAlternativeForms(ICmsClass k12Class, DataClassInfo xbkDataClass, CancellationToken cancellationToken)
    {
        var k12AlternativeForms = modelFacade.SelectAll<ICmsAlternativeForm>()
            .Where(af => af.FormClassID == k12Class.ClassID);

        foreach (var k12AlternativeForm in k12AlternativeForms)
        {
            protocol.FetchedSource(k12AlternativeForm);

            var xbkAlternativeForm = AlternativeFormInfoProvider.ProviderObject.Get(k12AlternativeForm.FormGUID);
            protocol.FetchedTarget(xbkAlternativeForm);

            var mappingSource = new AlternativeFormMapperSource(k12AlternativeForm, xbkDataClass);
            var mapped = alternativeFormMapper.Map(mappingSource, xbkAlternativeForm);
            protocol.MappedTarget(mapped);

            try
            {
                if (mapped is { Success: true })
                {
                    (var alternativeFormInfo, bool newInstance) = mapped;
                    ArgumentNullException.ThrowIfNull(alternativeFormInfo, nameof(alternativeFormInfo));

                    AlternativeFormInfoProvider.ProviderObject.Set(alternativeFormInfo);

                    protocol.Success(k12AlternativeForm, alternativeFormInfo, mapped);
                    logger.LogEntitySetAction(newInstance, alternativeFormInfo);

                    primaryKeyMappingContext.SetMapping<ICmsAlternativeForm>(
                        r => r.FormID,
                        k12AlternativeForm.FormID,
                        alternativeFormInfo.FormID
                    );
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error while saving alternative form {ResourceName}", k12AlternativeForm.FormName);
            }
        }
        return Task.CompletedTask;
    }

    private Task<List<ICmsClass>> GetResourceClasses(int k12ResourceId) => Task.FromResult(modelFacade
        .SelectWhere<ICmsClass>("ClassResourceID = @classResourceId", new SqlParameter("classResourceId", k12ResourceId))
        .ToList());

    private async Task MigrateResources(CancellationToken cancellationToken)
    {
        var k12CmsResources = modelFacade.SelectAll<ICmsResource>();

        foreach (var k12CmsResource in k12CmsResources)
        {
            protocol.FetchedSource(k12CmsResource);

            var xbkResource = ResourceInfo.Provider.Get().WithGuid(k12CmsResource.ResourceGUID).SingleOrDefault();

            protocol.FetchedTarget(xbkResource);

            bool sysResourceInclude = K12SystemResource.ConvertToNonSysResource.Contains(k12CmsResource.ResourceName);
            bool isSystemResource = K12SystemResource.All.Contains(k12CmsResource.ResourceName);
            if (isSystemResource)
            {
                if (sysResourceInclude)
                {
                    logger.LogDebug("CMSResource is system resource ({Resource}) and is included in migration", Printer.GetEntityIdentityPrint(k12CmsResource));
                }
                else
                {
                    logger.LogDebug("CMSResource is system resource ({Resource})", Printer.GetEntityIdentityPrint(k12CmsResource));

                    var k12Classes = await GetResourceClasses(k12CmsResource.ResourceID);
                    if (k12Classes.Any(x => K12SystemClass.Customizable.Contains(x.ClassName)))
                    {
                        logger.LogDebug("CMSResource ({Resource}) contains customizable classes", Printer.GetEntityIdentityPrint(k12CmsResource));
                        if (xbkResource != null)
                        {
                            var handbookRef = HandbookReferences
                                .NotSupportedSkip<ICmsResource>()
                                .WithIdentityPrint(k12CmsResource);

                            logger.LogInformation("CMSResource is system resource and exists in target instance ({Resource}) => skipping", Printer.GetEntityIdentityPrint(k12CmsResource));
                            protocol.Append(handbookRef);
                            continue;
                        }

                        logger.LogInformation("CMSResource is system resource and NOT exists in target instance ({Resource}), contains customizable classes => will be migrated",
                            Printer.GetEntityIdentityPrint(k12CmsResource));
                    }
                    else
                    {
                        var handbookRef = HandbookReferences
                            .NotSupportedSkip<ICmsResource>()
                            .WithIdentityPrint(k12CmsResource);

                        logger.LogInformation("CMSResource is system resource and exists in target instance ({Resource}) => skipping", Printer.GetEntityIdentityPrint(k12CmsResource));
                        protocol.Append(handbookRef);
                        continue;
                    }
                }
            }
            else
            {
                logger.LogDebug("CMSResource is CUSTOM resource ({Resource})", Printer.GetEntityIdentityPrint(k12CmsResource));
            }

            var mapped = resourceMapper.Map(k12CmsResource, xbkResource);
            protocol.MappedTarget(mapped);

            try
            {
                if (mapped is { Success: true })
                {
                    (var resourceInfo, bool newInstance) = mapped;
                    ArgumentNullException.ThrowIfNull(resourceInfo, nameof(resourceInfo));

                    ResourceInfo.Provider.Set(resourceInfo);

                    protocol.Success(k12CmsResource, resourceInfo, mapped);
                    logger.LogEntitySetAction(newInstance, resourceInfo);

                    primaryKeyMappingContext.SetMapping<ICmsResource>(
                        r => r.ResourceID,
                        k12CmsResource.ResourceID,
                        resourceInfo.ResourceID
                    );
                }
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Error while saving resource {ResourceName}", k12CmsResource.ResourceName);
            }
        }
    }

    private DataClassInfo? SaveClassUsingKxoApi(ICmsClass k12Class, DataClassInfo kxoDataClass)
    {
        var mapped = dataClassMapper.Map(k12Class, kxoDataClass);
        protocol.MappedTarget(mapped);

        try
        {
            if (mapped is { Success: true } result)
            {
                (var dataClassInfo, bool newInstance) = result;
                ArgumentNullException.ThrowIfNull(dataClassInfo, nameof(dataClassInfo));

                kxpClassFacade.SetClass(dataClassInfo);

                protocol.Success(k12Class, dataClassInfo, mapped);
                logger.LogEntitySetAction(newInstance, dataClassInfo);

                primaryKeyMappingContext.SetMapping<ICmsClass>(
                    r => r.ClassID,
                    k12Class.ClassID,
                    dataClassInfo.ClassID
                );

                return dataClassInfo;
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Error while saving page type {ClassName}", k12Class.ClassName);
        }

        return null;
    }

    // Disk-backed state is private to the existing module handler.
    private sealed class PreparedFieldValueStage : IDisposable
    {
        private readonly string primaryKey;
        private readonly string[] fields;
        private readonly Dictionary<string, int> fieldIndexes;
        private readonly FileStream stream;
        private readonly BinaryWriter writer;
        private readonly BinaryReader reader;
        private readonly CancellationToken cancellationToken;
        private readonly string?[] original;
        private readonly string?[] migrated;
        private readonly bool[] visited;
        private string? currentKey;
        private int visitedCount;
        private bool sealedForCopy;

        public PreparedFieldValueStage(string primaryKey, IEnumerable<string> fields,
            CancellationToken cancellationToken = default)
        {
            this.primaryKey = primaryKey;
            this.fields = fields.ToArray();
            if (this.fields.Length == 0)
            {
                throw new ArgumentException("At least one field is required.", nameof(fields));
            }
            fieldIndexes = this.fields.Select((field, index) => (field, index))
                .ToDictionary(pair => pair.field, pair => pair.index, StringComparer.OrdinalIgnoreCase);
            this.cancellationToken = cancellationToken;
            original = new string?[this.fields.Length];
            migrated = new string?[this.fields.Length];
            visited = new bool[this.fields.Length];
            string path = Path.Combine(Path.GetTempPath(), $"kentico-module-media-{Guid.NewGuid():N}.tmp");
            var options = new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.ReadWrite,
                Share = FileShare.None,
                BufferSize = 65536,
                Options = FileOptions.DeleteOnClose | FileOptions.SequentialScan
            };
            if (!OperatingSystem.IsWindows())
            {
                options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            }
            stream = new FileStream(path, options);
            writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
            reader = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true);
        }

        public long RowCount { get; private set; }
        public long CopiedRowCount { get; private set; }
        public string OrderBy => QuoteIdentifier(primaryKey);

        public static string QuoteIdentifier(string value) => "[" + value.Replace("]", "]]") + "]";

        public static string GetRowKey(object value)
        {
            if (value is DBNull)
            {
                throw new InvalidOperationException("Source primary key cannot be NULL.");
            }
            return Convert.ToString(value, CultureInfo.InvariantCulture)
                ?? throw new InvalidOperationException("Source primary key is missing.");
        }

        public void WriteRow(string key, IReadOnlyList<string?> sourceValues, IReadOnlyList<string?> targetValues)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (sealedForCopy || sourceValues.Count != fields.Length || targetValues.Count != fields.Length)
            {
                throw new InvalidOperationException("Invalid prepared row or stage is already sealed.");
            }
            writer.Write(key);
            for (int i = 0; i < fields.Length; i++)
            {
                WriteNullable(sourceValues[i]);
                WriteNullable(targetValues[i]);
            }
            RowCount++;
        }

        public void Seal()
        {
            if (sealedForCopy)
            {
                throw new InvalidOperationException("Stage is already sealed.");
            }
            writer.Flush();
            stream.Position = 0;
            sealedForCopy = true;
        }

        public ValueInterceptorResult Intercept(int ordinal, string columnName, object value,
            Dictionary<string, object?> row)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!fieldIndexes.TryGetValue(columnName, out int index))
            {
                return ValueInterceptorResult.DoNothing;
            }
            if (!sealedForCopy)
            {
                throw new InvalidOperationException("Stage must be sealed before copying.");
            }
            object? id = row.FirstOrDefault(pair =>
                string.Equals(pair.Key, primaryKey, StringComparison.OrdinalIgnoreCase)).Value;
            string key = id is null
                ? throw new InvalidOperationException($"Missing primary key {primaryKey}.")
                : GetRowKey(id);

            // Every field is intercepted once per row. Do not infer a row boundary from
            // field order: SQL column order need not match form-definition order.
            if (currentKey is null || visitedCount == fields.Length)
            {
                if (stream.Position >= stream.Length)
                {
                    throw Changed(key, columnName);
                }
                currentKey = reader.ReadString();
                Array.Clear(visited);
                visitedCount = 0;
                for (int i = 0; i < fields.Length; i++)
                {
                    original[i] = ReadNullable();
                    migrated[i] = ReadNullable();
                }
                CopiedRowCount++;
            }

            string? source = value is null or DBNull ? null
                : value as string ?? throw new InvalidOperationException($"Expected text in {columnName}.");
            if (key != currentKey || visited[index] || !string.Equals(source, original[index], StringComparison.Ordinal))
            {
                throw Changed(key, columnName);
            }
            visited[index] = true;
            visitedCount++;
            return ValueInterceptorResult.ReplaceValue((object?)migrated[index] ?? DBNull.Value);
        }

        public void ValidateComplete()
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!sealedForCopy || CopiedRowCount != RowCount || stream.Position != stream.Length
                || (currentKey is not null && visitedCount != fields.Length))
            {
                throw new InvalidOperationException(
                    "Prepared/source row counts differ or fields were not copied. The target table transaction will roll back.");
            }
        }

        private static InvalidOperationException Changed(string key, string field) =>
            new($"Source media data changed or copy order differs at record {key}, field {field}. Use a stable source snapshot.");

        private void WriteNullable(string? value)
        {
            writer.Write(value is not null);
            if (value is not null)
            {
                writer.Write(value);
            }
        }

        private string? ReadNullable() => reader.ReadBoolean() ? reader.ReadString() : null;

        public void Dispose()
        {
            try
            {
                writer.Dispose();
            }
            finally
            {
                reader.Dispose();
                stream.Dispose();
            }
        }
    }

}

