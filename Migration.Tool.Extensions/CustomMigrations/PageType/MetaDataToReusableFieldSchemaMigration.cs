using CMS.ContentEngine.Internal;
using CMS.DataEngine;
using CMS.FormEngine;
using MediatR;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common;
using Migration.Tool.Common.Abstractions;
using Migration.Tool.Common.Helpers;
using Migration.Tool.Common.Services;
using Migration.Tool.KXP.Api;
using Migration.Tool.KXP.Api.Auxiliary;
using Migration.Tool.Source;
using Migration.Tool.Source.Providers;
using Migration.Tool.Source.Services;

namespace Migration.Tool.Extensions.MetaData;

public sealed class MetaDataSchemaPostProcessor(
    ILogger<MetaDataSchemaPostProcessor> logger,
    ModelFacade modelFacade,
    ReusableSchemaService reusableSchemaService,
    ISpoiledGuidContext spoiledGuidContext,
    KxpClassFacade kxpClassFacade,
    ClassMappingProvider classMappingProvider)
{
    public const string SchemaName = "MetaDataSchema";
    private const string SchemaDisplayName = "Meta data";
    private const string SchemaDescription = "Page title, description and keywords migrated from Kentico 13 page metadata.";

    // Field names follow the tool's own convention: "<Schema>__<Field>" (RFS field names must be globally unique).
    public static readonly string TitleField = ReusableSchemaService.GetUniqueFieldName(SchemaName, "PageTitle");
    public static readonly string DescriptionField = ReusableSchemaService.GetUniqueFieldName(SchemaName, "PageDescription");
    public static readonly string KeywordsField = ReusableSchemaService.GetUniqueFieldName(SchemaName, "PageKeywords");

    private const int TitleMaxLength = 400;

    private sealed record SourceClassRow(int ClassId, string ClassName, Guid ClassGuid);

    public void Execute()
    {
        // DocumentPageTitle / Description / KeyWords exist only in Kentico Xperience 12 and 13 (same rule the tool uses).
        var version = modelFacade.SelectVersion();
        if (version is not { Major: 12 or 13 })
        {
            logger.LogWarning("MetaDataSchema: source version {Version} has no page metadata columns. Skipping.", version);
            return;
        }

        // 1) Create the schema (idempotent).
        var schemaGuid = EnsureSchema();
        logger.LogInformation("MetaDataSchema: reusable field schema '{Schema}' ensured ({Guid}).", SchemaName, schemaGuid);

        // 2) Which source page types actually have pages in the migrated sites?
        var sourceClasses = GetSourceClassesWithPages();

        var totals = new Totals();
        foreach (var sourceClass in sourceClasses)
        {
            try
            {
                var target = ResolveTargetClass(sourceClass);
                if (target is null)
                {
                    logger.LogWarning("MetaDataSchema: no target content type found for source class '{Class}'. Skipped.", sourceClass.ClassName);
                    totals.ClassesSkipped++;
                    continue;
                }

                // 3) THE RULE: only page content types get the schema. Reusable content types are skipped.
                if (!string.Equals(target.ClassContentTypeType, ClassContentTypeType.WEBSITE, StringComparison.OrdinalIgnoreCase))
                {
                    logger.LogInformation("MetaDataSchema: '{Class}' is migrated as '{Type}' content (not a page). Schema NOT attached.",
                        target.ClassName, target.ClassContentTypeType);
                    totals.ClassesSkipped++;
                    continue;
                }

                AttachSchema(target, schemaGuid);
                totals.ClassesPatched++;

                // 4) Bind Kentico 13 metadata -> schema fields.
                CopyMetadata(sourceClass, totals);
            }
            catch (Exception ex)
            {
                // Continue-on-error, same as the tool's recommended post-processing pattern.
                logger.LogError(ex, "MetaDataSchema: failed for source class '{Class}'.", sourceClass.ClassName);
                totals.ClassesFailed++;
            }
        }

        logger.LogInformation(
            "MetaDataSchema summary: classes patched={Patched}, skipped={Skipped}, failed={Failed}; pages updated={Updated}, unchanged={Unchanged}, not found in target={Missing}.",
            totals.ClassesPatched, totals.ClassesSkipped, totals.ClassesFailed, totals.PagesUpdated, totals.PagesUnchanged, totals.PagesMissing);
    }

    private Guid EnsureSchema() => reusableSchemaService.EnsureReusableFieldSchema(
        SchemaName,
        SchemaDisplayName,
        SchemaDescription,
        BuildField("PageTitle", TitleField, "Page Title", FieldDataType.Text, TitleMaxLength, FormComponents.AdminTextInputComponent),
        BuildField("PageDescription", DescriptionField, "Page Description", FieldDataType.LongText, 0, FormComponents.AdminTextAreaComponent),
        BuildField("PageKeywords", KeywordsField, "Page Keywords", FieldDataType.LongText, 0, FormComponents.AdminTextAreaComponent));

    private static FormFieldInfo BuildField(string shortName, string fieldName, string caption, string dataType, int size, string component)
    {
        var field = new FormFieldInfo
        {
            Name = fieldName,
            Caption = caption,
            // Deterministic GUID => repeated runs never create a second field.
            Guid = GuidHelper.CreateFieldGuid($"{SchemaName}|{shortName}"),
            DataType = dataType,
            AllowEmpty = true,
            Visible = true,
            Enabled = true,
            Settings = { ["controlname"] = component }
        };
        if (size > 0)
        {
            field.Size = size;
        }

        return field;
    }

    private List<SourceClassRow> GetSourceClassesWithPages()
    {
        // Respect the tool's own site exclusions.
        var siteIds = modelFacade.GetMigratedSites().Select(s => s.SiteID).ToArray();
        if (siteIds.Length == 0)
        {
            return [];
        }

        // Only ints are concatenated here (never user input) - safe.
        string siteList = string.Join(",", siteIds);
        string query = $"""
                        SELECT DISTINCT C.ClassID, C.ClassName, C.ClassGUID
                        FROM CMS_Tree T
                             JOIN CMS_Class C ON T.NodeClassID = C.ClassID
                        WHERE T.NodeSiteID IN ({siteList})
                        """;

        return modelFacade.Select(query, (reader, _) => new SourceClassRow(
            reader.Unbox<int>("ClassID"),
            reader.Unbox<string>("ClassName") ?? string.Empty,
            reader.Unbox<Guid>("ClassGUID"))).ToList();
    }

    private DataClassInfo? ResolveTargetClass(SourceClassRow sourceClass)
    {
        // Default migration keeps the source class GUID on the target content type.
        if (DataClassInfoProvider.ProviderObject.Get(sourceClass.ClassGuid) is { } direct)
        {
            return direct;
        }

        // Otherwise the class may have been remodeled by a custom IClassMapping.
        return classMappingProvider.GetMapping(sourceClass.ClassName) is { } mapping
            ? kxpClassFacade.GetClass(mapping.TargetClassName)
            : null;
    }

    private void AttachSchema(DataClassInfo target, Guid schemaGuid)
    {
        if (reusableSchemaService.HasClassReusableSchema(target, schemaGuid))
        {
            logger.LogDebug("MetaDataSchema: '{Class}' already has the schema.", target.ClassName);
            return;
        }

        reusableSchemaService.AddReusableSchemaToDataClass(target, schemaGuid);
        DataClassInfoProvider.SetDataClassInfo(target);
        logger.LogInformation("MetaDataSchema: attached to page content type '{Class}'.", target.ClassName);
    }

    private void CopyMetadata(SourceClassRow sourceClass, Totals totals)
    {
        const string query = """
                             SELECT D.DocumentGUID, T.NodeSiteID, T.NodeID, D.DocumentID,
                                    D.DocumentPageTitle, D.DocumentPageDescription, D.DocumentPageKeyWords
                             FROM CMS_Document D
                                  JOIN CMS_Tree T ON D.DocumentNodeID = T.NodeID
                             WHERE T.NodeClassID = @classId
                             """;

        // One row per page per culture.
        var documents = modelFacade.Select(query, (reader, _) => new
        {
            DocumentGuid = spoiledGuidContext.EnsureDocumentGuid(
                reader.Unbox<Guid>("DocumentGUID"),
                reader.Unbox<int>("NodeSiteID"),
                reader.Unbox<int>("NodeID"),
                reader.Unbox<int>("DocumentID")),
            Title = reader.Unbox<string?>("DocumentPageTitle"),
            Description = reader.Unbox<string?>("DocumentPageDescription"),
            Keywords = reader.Unbox<string?>("DocumentPageKeyWords")
        }, new SqlParameter("classId", sourceClass.ClassId));

        foreach (var doc in documents)
        {
            // The tool stores the migrated page's common data under the (possibly "spoiled") source DocumentGUID.
            var common = ContentItemCommonDataInfo.Provider.Get()
                .WhereEquals(nameof(ContentItemCommonDataInfo.ContentItemCommonDataGUID), doc.DocumentGuid)
                .FirstOrDefault();

            if (common is null)
            {
                logger.LogWarning("MetaDataSchema: migrated page not found for DocumentGUID {Guid} (class '{Class}').", doc.DocumentGuid, sourceClass.ClassName);
                totals.PagesMissing++;
                continue;
            }

            // Published + draft rows of the same item and language.
            var rows = ContentItemCommonDataInfo.Provider.Get()
                .WhereEquals(nameof(ContentItemCommonDataInfo.ContentItemCommonDataContentItemID), common.ContentItemCommonDataContentItemID)
                .WhereEquals(nameof(ContentItemCommonDataInfo.ContentItemCommonDataContentLanguageID), common.ContentItemCommonDataContentLanguageID);

            foreach (var row in rows)
            {
                bool changed = false;
                changed |= SetIfDifferent(row, TitleField, Truncate(Normalize(doc.Title), TitleMaxLength));
                changed |= SetIfDifferent(row, DescriptionField, Normalize(doc.Description));
                changed |= SetIfDifferent(row, KeywordsField, Normalize(doc.Keywords));

                if (changed)
                {
                    ContentItemCommonDataInfo.Provider.Set(row);
                    totals.PagesUpdated++;
                }
                else
                {
                    totals.PagesUnchanged++;
                }
            }
        }
    }

    private static bool SetIfDifferent(ContentItemCommonDataInfo row, string fieldName, string? value)
    {
        string? current = row[fieldName] as string;
        if (string.Equals(current, value, StringComparison.Ordinal))
        {
            return false;
        }

        row[fieldName] = value;
        return true;
    }

    private static string? Normalize(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string? Truncate(string? value, int max) => value is not null && value.Length > max ? value[..max] : value;

    private sealed class Totals
    {
        public int ClassesPatched;
        public int ClassesSkipped;
        public int ClassesFailed;
        public int PagesUpdated;
        public int PagesUnchanged;
        public int PagesMissing;
    }
}

public sealed class MetaDataSchemaPostPagesBehavior(
    ILogger<MetaDataSchemaPostPagesBehavior> logger,
    MetaDataSchemaPostProcessor processor)
    : IPipelineBehavior<MigratePagesCommand, CommandResult>
{
    public async Task<CommandResult> Handle(
        MigratePagesCommand request,
        RequestHandlerDelegate<CommandResult> next,
        CancellationToken cancellationToken)
    {
        var result = await next();

        try
        {
            logger.LogInformation("MetaDataSchema post-processing started.");
            processor.Execute();
            logger.LogInformation("MetaDataSchema post-processing finished.");
        }
        catch (Exception ex)
        {
            // Continue-on-error: metadata post-processing must not fail the whole --pages command.
            logger.LogError(ex, "MetaDataSchema post-processing failed.");
        }

        return result;
    }
}

public static class MetaDataServiceCollectionExtensions
{
    /// <summary>
    /// Enables the MetaDataSchema customization.
    /// Call once from UseCustomizations() in Migration.Tool.Extensions/ServiceCollectionExtensions.cs.
    /// </summary>
    public static IServiceCollection AddMetaDataSchemaMigration(this IServiceCollection services)
    {
        services.AddTransient<MetaDataSchemaPostProcessor>();

        // Closed generic, command-scoped registration (the pattern documented in Pipeline-Behaviors.md).
        services.AddTransient(
            typeof(IPipelineBehavior<MigratePagesCommand, CommandResult>),
            typeof(MetaDataSchemaPostPagesBehavior));

        return services;
    }
}
