using System.Text.RegularExpressions;
using System.Xml.Linq;

using CMS.DataEngine;
using CMS.FormEngine;
using CMS.Websites;

using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;

using Migration.Tool.Common.Enumerations;
using Migration.Tool.Common.Services;
using Migration.Tool.KXP.Api.Auxiliary;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source;
using Migration.Tool.Source.Contexts;
using Migration.Tool.Source.Model;

using Newtonsoft.Json;

namespace Migration.Tool.Extensions.CustomMigrations;

public enum UniSelectorTarget
{
    Pages,
    PagesAndReusableContent,
    ObjectGlobalIdentifiers,
    ObjectCodeNames
}

public sealed record UniSelectorMapping(
    string SourceClassName,
    string TargetFieldName,
    string ObjectType,
    string ReturnColumnName,
    UniSelectorTarget TargetType);

public sealed class UniSelectorToSelectorMigration(
    UniSelectorMapping mapping,
    ModelFacade modelFacade,
    ISpoiledGuidContext spoiledGuidContext,
    ILogger<UniSelectorToSelectorMigration> logger)
    : IFieldMigration
{
    private const string ObjectTypeSetting = "ObjectType";
    private const string MaximumSelection = "50";

    private static readonly Regex safeIdentifierRegex = new(
        "^[A-Za-z_][A-Za-z0-9_]*$",
        RegexOptions.CultureInvariant);

    private readonly HashSet<int> allowedPageClassIds = [];

    public int Rank => 100;

    public bool ShallMigrate(
        FieldMigrationContext context)
    {
        if (!string.Equals(
                context.SourceFormControl,
                Kx13FormControls.UserControlForText.UniSelector,
                StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                context.FieldName,
                mapping.TargetFieldName,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        /*
         * The migration tool does not provide the source class name
         * while migrating the field definition.
         *
         * During page-value migration, the source class is available
         * through DocumentSourceObjectContext.
         */
        return context.SourceObjectContext
                   is not DocumentSourceObjectContext documentContext
               || string.Equals(
                   documentContext.NodeClass.ClassName,
                   mapping.SourceClassName,
                   StringComparison.OrdinalIgnoreCase);
    }

    public void MigrateFieldDefinition(
        FormDefinitionPatcher formDefinitionPatcher,
        XElement field,
        XAttribute? columnTypeAttr,
        string fieldDescriptor)
    {
        XElement settings = EnsureChildElement(
            field,
            FormDefinitionPatcher.FieldElemSettings);

        /*
         * Remove old K13 Uni selector settings.
         *
         * The target XbyK selector needs a new and clean set
         * of settings.
         */
        settings.RemoveNodes();

        FieldConfiguration fieldConfiguration =
            mapping.TargetType switch
            {
                UniSelectorTarget.Pages =>
                    new FieldConfiguration(
                        "webpages",
                        FormComponents
                            .Kentico_Xperience_Admin_Websites_WebPageSelectorComponent,
                        FormDefinitionPatcher.SettingsMaximumpages),

                UniSelectorTarget.PagesAndReusableContent =>
                    new FieldConfiguration(
                        FieldDataType.ContentItemReference,
                        FormComponents.AdminContentItemSelectorComponent,
                        FormDefinitionPatcher.SettingsMaximumitems),

                UniSelectorTarget.ObjectGlobalIdentifiers =>
                    new FieldConfiguration(
                        FieldDataType.ObjectGuids,
                        FormComponents.AdminObjectGuidSelectorComponent,
                        FormDefinitionPatcher.SettingsMaximumitems),

                UniSelectorTarget.ObjectCodeNames =>
                    new FieldConfiguration(
                        FieldDataType.ObjectCodeNames,
                        FormComponents.AdminObjectCodeNameSelectorComponent,
                        FormDefinitionPatcher.SettingsMaximumitems),

                _ => throw new ArgumentOutOfRangeException(
                    nameof(mapping.TargetType),
                    mapping.TargetType,
                    null)
            };

        /*
         * Change the target XbyK data type.
         *
         * Examples:
         *
         * ObjectGlobalIdentifiers -> objectguids
         * ObjectCodeNames         -> objectcodenames
         */
        columnTypeAttr?.SetValue(
            fieldConfiguration.DataType);

        AddSetting(
            settings,
            FormDefinitionPatcher.SettingsElemControlname,
            fieldConfiguration.FormComponent);

        AddSetting(
            settings,
            fieldConfiguration.MaximumSetting,
            MaximumSelection);

        /*
         * Both object selector variants need the XbyK object type.
         *
         * Examples:
         * etg.articleauthor
         * etg.tourtype
         */
        if (mapping.TargetType is
            UniSelectorTarget.ObjectGlobalIdentifiers
            or UniSelectorTarget.ObjectCodeNames)
        {
            AddSetting(
                settings,
                ObjectTypeSetting,
                mapping.ObjectType);
        }

        logger.LogInformation(
            "Changed Uni selector field " +
            "'{ClassName}.{FieldName}' to target '{TargetType}'. " +
            "Target data type: '{DataType}', " +
            "form component: '{FormComponent}', " +
            "maximum selection: {MaximumSelection}.",
            mapping.SourceClassName,
            fieldDescriptor,
            mapping.TargetType,
            fieldConfiguration.DataType,
            fieldConfiguration.FormComponent,
            MaximumSelection);
    }

    public Task<FieldMigrationResult> MigrateValue(
        object? sourceValue,
        FieldMigrationContext context)
    {
        string[] values = SplitValues(
            sourceValue);

        if (values.Length == 0)
        {
            /*
             * Object GUID and Object Code Name fields are stored as
             * serialized collections.
             *
             * An empty JSON collection prevents required database
             * columns from receiving SQL NULL.
             */
            if (mapping.TargetType ==
                UniSelectorTarget.ObjectGlobalIdentifiers)
            {
                return SuccessWithValue(
                    JsonConvert.SerializeObject(
                        Array.Empty<Guid>()));
            }

            if (mapping.TargetType ==
                UniSelectorTarget.ObjectCodeNames)
            {
                return SuccessWithValue(
                    JsonConvert.SerializeObject(
                        Array.Empty<string>()));
            }

            return SuccessWithNull();
        }

        /*
         * GUID-based object selection.
         *
         * Example:
         * ArticleAuthorGuid
         */
        if (mapping.TargetType ==
            UniSelectorTarget.ObjectGlobalIdentifiers)
        {
            return Task.FromResult(
                MigrateObjectGuids(values));
        }

        /*
         * Code-name-based object selection.
         *
         * Example:
         * TourTypeCodeName
         */
        if (mapping.TargetType ==
            UniSelectorTarget.ObjectCodeNames)
        {
            return Task.FromResult(
                MigrateObjectCodeNames(values));
        }

        /*
         * Page selector targets require a page context because
         * page values must be resolved from the K13 content tree.
         */
        if (context.SourceObjectContext
            is not DocumentSourceObjectContext documentContext)
        {
            logger.LogWarning(
                "Uni selector '{ClassName}.{FieldName}' is not in a " +
                "page context. Migrating null.",
                mapping.SourceClassName,
                mapping.TargetFieldName);

            return SuccessWithNull();
        }

        ICmsClass? selectedPageClass =
            FindSelectedPageClass();

        if (selectedPageClass is null)
        {
            logger.LogWarning(
                "Uni selector '{ClassName}.{FieldName}' object type " +
                "'{ObjectType}' does not resolve to a K13 page type. " +
                "Migrating null.",
                mapping.SourceClassName,
                mapping.TargetFieldName,
                mapping.ObjectType);

            return SuccessWithNull();
        }

        var targetGuids =
            new List<Guid>();

        foreach (string value in values)
        {
            ResolvedNode? sourceNode =
                ResolveSourceNode(
                    value,
                    selectedPageClass,
                    documentContext.Site.SiteID);

            if (sourceNode is null)
            {
                logger.LogWarning(
                    "Uni selector value was not resolved: " +
                    "class '{ClassName}', field '{FieldName}', " +
                    "object type '{ObjectType}', " +
                    "return column '{ReturnColumn}', value '{Value}'.",
                    mapping.SourceClassName,
                    mapping.TargetFieldName,
                    mapping.ObjectType,
                    mapping.ReturnColumnName,
                    value);

                continue;
            }

            Guid targetGuid =
                spoiledGuidContext.EnsureNodeGuid(
                    sourceNode.NodeGuid,
                    sourceNode.NodeSiteID,
                    sourceNode.NodeID);

            if (mapping.TargetType ==
                UniSelectorTarget.PagesAndReusableContent)
            {
                EnsureAllowedContentType(
                    documentContext.NodeClass.ClassName,
                    context.FieldName,
                    selectedPageClass.ClassID);
            }

            if (!targetGuids.Contains(targetGuid))
            {
                targetGuids.Add(targetGuid);
            }
        }

        if (targetGuids.Count == 0)
        {
            return SuccessWithNull();
        }

        object targetValue =
            mapping.TargetType switch
            {
                UniSelectorTarget.Pages =>
                    targetGuids
                        .Select(
                            guid =>
                                new WebPageRelatedItem
                                {
                                    WebPageGuid = guid
                                })
                        .ToArray(),

                UniSelectorTarget.PagesAndReusableContent =>
                    targetGuids
                        .Select(
                            guid =>
                                new
                                {
                                    Identifier = guid
                                })
                        .ToArray(),

                UniSelectorTarget.ObjectGlobalIdentifiers =>
                    throw new InvalidOperationException(
                        "Object GUID values must be handled before " +
                        "page-reference conversion."),

                UniSelectorTarget.ObjectCodeNames =>
                    throw new InvalidOperationException(
                        "Object code-name values must be handled before " +
                        "page-reference conversion."),

                _ => throw new ArgumentOutOfRangeException(
                    nameof(mapping.TargetType),
                    mapping.TargetType,
                    null)
            };

        logger.LogInformation(
            "Uni selector converted: class '{ClassName}', " +
            "field '{FieldName}', resolved {ResolvedCount} of " +
            "{SourceCount} value(s) to '{TargetType}'.",
            mapping.SourceClassName,
            mapping.TargetFieldName,
            targetGuids.Count,
            values.Length,
            mapping.TargetType);

        return SuccessWithValue(
            JsonConvert.SerializeObject(
                targetValue));
    }

    private void EnsureAllowedContentType(
        string targetClassName,
        string targetFieldName,
        int sourceNodeClassId)
    {
        if (allowedPageClassIds.Contains(sourceNodeClassId))
        {
            return;
        }

        DataClassInfo targetClass =
            DataClassInfoProvider.GetDataClassInfo(targetClassName);

        var formInfo = new FormInfo(targetClass.ClassFormDefinition);
        FormFieldInfo? fieldInfo = formInfo.GetFormField(targetFieldName);

        if (fieldInfo is null)
        {
            return;
        }

        var allowedTypeGuids = new HashSet<Guid>();
        string? existingSettings =
            fieldInfo.Settings[
                FormDefinitionPatcher.AllowedContentItemTypeIdentifiers]
            as string;

        if (!string.IsNullOrWhiteSpace(existingSettings))
        {
            allowedTypeGuids.UnionWith(
                JsonConvert.DeserializeObject<Guid[]>(existingSettings)
                ?? []);
        }

        ICmsClass selectedPageType =
            modelFacade.SelectById<ICmsClass>(sourceNodeClassId)!;

        allowedTypeGuids.Add(selectedPageType.ClassGUID);

        fieldInfo.Settings[
            FormDefinitionPatcher.AllowedContentItemTypeIdentifiers] =
            JsonConvert.SerializeObject(allowedTypeGuids.ToArray());

        formInfo.UpdateFormField(targetFieldName, fieldInfo);
        targetClass.ClassFormDefinition = formInfo.GetXmlDefinition();
        DataClassInfoProvider.SetDataClassInfo(targetClass);

        allowedPageClassIds.Add(sourceNodeClassId);

        logger.LogInformation(
            "Allowed content type '{AllowedClassName}' added to " +
            "'{TargetClassName}.{TargetFieldName}'.",
            selectedPageType.ClassName,
            targetClassName,
            targetFieldName);
    }

    private FieldMigrationResult MigrateObjectGuids(
        IEnumerable<string> values)
    {
        string[] sourceValues =
            values.ToArray();

        Guid[] guids =
            sourceValues
                .Select(
                    value =>
                        Guid.TryParse(
                            value,
                            out Guid guid)
                            ? guid
                            : Guid.Empty)
                .Where(
                    guid =>
                        guid != Guid.Empty)
                .Distinct()
                .ToArray();

        if (guids.Length == 0)
        {
            logger.LogWarning(
                "Uni selector '{ClassName}.{FieldName}' contains no " +
                "valid object GUID values. Object type: '{ObjectType}', " +
                "return column: '{ReturnColumn}'. " +
                "Migrating an empty collection.",
                mapping.SourceClassName,
                mapping.TargetFieldName,
                mapping.ObjectType,
                mapping.ReturnColumnName);

            return new FieldMigrationResult(
                true,
                JsonConvert.SerializeObject(
                    Array.Empty<Guid>()));
        }

        if (guids.Length != sourceValues.Length)
        {
            logger.LogWarning(
                "Uni selector '{ClassName}.{FieldName}' migrated " +
                "{MigratedCount} of {SourceCount} value(s) as object GUIDs. " +
                "Some source values were not valid GUIDs.",
                mapping.SourceClassName,
                mapping.TargetFieldName,
                guids.Length,
                sourceValues.Length);
        }

        string serializedGuids =
            JsonConvert.SerializeObject(
                guids);

        logger.LogInformation(
            "Uni selector converted: class '{ClassName}', " +
            "field '{FieldName}', migrated {Count} object GUID(s) " +
            "for object type '{ObjectType}'.",
            mapping.SourceClassName,
            mapping.TargetFieldName,
            guids.Length,
            mapping.ObjectType);

        return new FieldMigrationResult(
            true,
            serializedGuids);
    }

    private FieldMigrationResult MigrateObjectCodeNames(
        IEnumerable<string> values)
    {
        string[] codeNames =
            values
                .Where(
                    value =>
                        !string.IsNullOrWhiteSpace(value))
                .Select(
                    value =>
                        value.Trim())
                .Distinct(
                    StringComparer.OrdinalIgnoreCase)
                .ToArray();

        if (codeNames.Length == 0)
        {
            logger.LogWarning(
                "Uni selector '{ClassName}.{FieldName}' contains no " +
                "valid object code names. Object type: '{ObjectType}', " +
                "return column: '{ReturnColumn}'. " +
                "Migrating an empty collection.",
                mapping.SourceClassName,
                mapping.TargetFieldName,
                mapping.ObjectType,
                mapping.ReturnColumnName);

            return new FieldMigrationResult(
                true,
                JsonConvert.SerializeObject(
                    Array.Empty<string>()));
        }

        string serializedCodeNames =
            JsonConvert.SerializeObject(
                codeNames);

        logger.LogInformation(
            "Uni selector converted: class '{ClassName}', " +
            "field '{FieldName}', migrated {Count} object code name(s) " +
            "for object type '{ObjectType}'. Values: {Values}.",
            mapping.SourceClassName,
            mapping.TargetFieldName,
            codeNames.Length,
            mapping.ObjectType,
            string.Join(
                ";",
                codeNames));

        return new FieldMigrationResult(
            true,
            serializedCodeNames);
    }

    private ICmsClass? FindSelectedPageClass()
    {
        const string documentObjectTypePrefix =
            "cms.document.";

        if (!mapping.ObjectType.StartsWith(
                documentObjectTypePrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string pageTypeCodeName =
            mapping.ObjectType[
                documentObjectTypePrefix.Length..];

        return modelFacade
            .SelectWhere<ICmsClass>(
                "ClassName = @className " +
                "AND ClassIsDocumentType = 1",
                new SqlParameter(
                    "className",
                    pageTypeCodeName))
            .SingleOrDefault();
    }

    private ResolvedNode? ResolveSourceNode(
        string value,
        ICmsClass pageClass,
        int siteId)
    {
        if (string.Equals(
                mapping.ReturnColumnName,
                "NodeGuid",
                StringComparison.OrdinalIgnoreCase))
        {
            if (!Guid.TryParse(
                    value,
                    out Guid nodeGuid)
                || nodeGuid == Guid.Empty)
            {
                return null;
            }

            return modelFacade
                .SelectWhere<ICmsTree>(
                    "NodeGUID = @nodeGuid " +
                    "AND NodeSiteID = @siteId " +
                    "AND NodeClassID = @classId",
                    new SqlParameter(
                        "nodeGuid",
                        nodeGuid),
                    new SqlParameter(
                        "siteId",
                        siteId),
                    new SqlParameter(
                        "classId",
                        pageClass.ClassID))
                .Select(
                    node =>
                        new ResolvedNode(
                            node.NodeID,
                            node.NodeGUID,
                            node.NodeSiteID))
                .SingleOrDefault();
        }

        return ResolveNodeByCoupledColumn(
            value,
            pageClass,
            siteId);
    }

    private ResolvedNode? ResolveNodeByCoupledColumn(
        string value,
        ICmsClass pageClass,
        int siteId)
    {
        string? tableName =
            pageClass.ClassTableName;

        if (!IsSafeIdentifier(tableName)
            || !IsSafeIdentifier(
                mapping.ReturnColumnName))
        {
            logger.LogError(
                "Unsafe or missing table/column configuration for " +
                "object type '{ObjectType}': table '{TableName}', " +
                "column '{ColumnName}'.",
                mapping.ObjectType,
                tableName,
                mapping.ReturnColumnName);

            return null;
        }

        string? primaryKey =
            GetPrimaryKeyColumn(
                tableName!);

        if (!IsSafeIdentifier(primaryKey)
            || !ColumnExists(
                tableName!,
                mapping.ReturnColumnName))
        {
            logger.LogError(
                "Cannot query page type '{PageType}'. " +
                "Primary key or return column '{ReturnColumn}' " +
                "was not found in table '{TableName}'.",
                pageClass.ClassName,
                mapping.ReturnColumnName,
                tableName);

            return null;
        }

        string query = $"""
            SELECT DISTINCT
                T.NodeID,
                T.NodeGUID,
                T.NodeSiteID
            FROM CMS_Tree AS T
            INNER JOIN CMS_Document AS D
                ON D.DocumentNodeID = T.NodeID
            INNER JOIN [{tableName}] AS C
                ON C.[{primaryKey}] =
                   D.DocumentForeignKeyValue
            WHERE T.NodeSiteID = @siteId
              AND T.NodeClassID = @classId
              AND CONVERT(
                    nvarchar(4000),
                    C.[{mapping.ReturnColumnName}]
                  ) = @returnValue
            """;

        ResolvedNode[] matches =
            modelFacade
                .Select(
                    query,
                    (reader, _) =>
                        new ResolvedNode(
                            reader.GetInt32(
                                reader.GetOrdinal("NodeID")),
                            reader.GetGuid(
                                reader.GetOrdinal("NodeGUID")),
                            reader.GetInt32(
                                reader.GetOrdinal("NodeSiteID"))),
                    new SqlParameter(
                        "siteId",
                        siteId),
                    new SqlParameter(
                        "classId",
                        pageClass.ClassID),
                    new SqlParameter(
                        "returnValue",
                        value))
                .GroupBy(
                    node =>
                        node.NodeID)
                .Select(
                    group =>
                        group.First())
                .ToArray();

        if (matches.Length != 1)
        {
            logger.LogWarning(
                "Expected one '{PageType}' page where " +
                "'{ReturnColumn}' is '{Value}', but found {Count} " +
                "on site {SiteId}.",
                pageClass.ClassName,
                mapping.ReturnColumnName,
                value,
                matches.Length,
                siteId);

            return null;
        }

        return matches[0];
    }

    private string? GetPrimaryKeyColumn(
        string tableName) =>
        modelFacade
            .Select(
                """
                SELECT
                    COL_NAME(
                        IC.object_id,
                        IC.column_id
                    )
                FROM sys.indexes AS I
                INNER JOIN sys.index_columns AS IC
                    ON IC.object_id = I.object_id
                   AND IC.index_id = I.index_id
                WHERE I.is_primary_key = 1
                  AND I.object_id =
                      OBJECT_ID(@tableName)
                ORDER BY IC.key_ordinal
                """,
                (reader, _) =>
                    reader.GetString(0),
                new SqlParameter(
                    "tableName",
                    tableName))
            .FirstOrDefault();

    private bool ColumnExists(
        string tableName,
        string columnName) =>
        modelFacade
            .Select(
                """
                SELECT CAST(
                    CASE
                        WHEN COL_LENGTH(
                            @tableName,
                            @columnName
                        ) IS NULL
                            THEN 0
                        ELSE 1
                    END
                    AS bit
                )
                """,
                (reader, _) =>
                    reader.GetBoolean(0),
                new SqlParameter(
                    "tableName",
                    tableName),
                new SqlParameter(
                    "columnName",
                    columnName))
            .Single();

    private static bool IsSafeIdentifier(
        string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && safeIdentifierRegex.IsMatch(value);

    private static string[] SplitValues(
        object? sourceValue)
    {
        string? rawValue =
            sourceValue switch
            {
                null => null,
                DBNull => null,
                Guid guid => guid.ToString(),
                _ => Convert.ToString(sourceValue)
            };

        return string.IsNullOrWhiteSpace(rawValue)
            ? []
            : rawValue
                .Split(
                    ';',
                    StringSplitOptions.RemoveEmptyEntries
                    | StringSplitOptions.TrimEntries)
                .Where(
                    value =>
                        !string.IsNullOrWhiteSpace(value))
                .Distinct(
                    StringComparer.OrdinalIgnoreCase)
                .ToArray();
    }

    private static void AddSetting(
        XElement settings,
        string name,
        string value)
    {
        XElement setting =
            EnsureChildElement(
                settings,
                name);

        setting.Value =
            value;
    }

    private static XElement EnsureChildElement(
        XElement parent,
        XName name)
    {
        XElement? existingElement =
            parent.Element(
                name);

        if (existingElement is not null)
        {
            return existingElement;
        }

        var newElement =
            new XElement(
                name);

        parent.Add(
            newElement);

        return newElement;
    }

    private static Task<FieldMigrationResult>
        SuccessWithNull() =>
        Task.FromResult(
            new FieldMigrationResult(
                true,
                null));

    private static Task<FieldMigrationResult>
        SuccessWithValue(
            object value) =>
        Task.FromResult(
            new FieldMigrationResult(
                true,
                value));

    private sealed record ResolvedNode(
        int NodeID,
        Guid NodeGuid,
        int NodeSiteID);

    private sealed record FieldConfiguration(
        string DataType,
        string FormComponent,
        string MaximumSetting);
}
