using System.Xml.Linq;
using CMS.ContentEngine;
using CMS.DataEngine;
using CMS.FormEngine;
//using Kentico.Xperience.UMT.Model;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common;
using Migration.Tool.Common.Enumerations;
using Migration.Tool.Common.Services;
using Migration.Tool.KXP.Api.Auxiliary;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source;
using Migration.Tool.Source.Contexts;
using Migration.Tool.Source.Model;
using Newtonsoft.Json;

namespace Migration.Tool.Extensions.CustomMigrations;

public sealed record SinglePathSelectorMapping(
    string SourceClassName,
    string SourceFieldName);

public sealed class SinglePathSelectorToCombinedSelectorMigration(
    IReadOnlyCollection<SinglePathSelectorMapping> mappings,
    ModelFacade modelFacade,
    ISpoiledGuidContext spoiledGuidContext,
    ILogger<SinglePathSelectorToCombinedSelectorMigration> logger)
    : IFieldMigration
{
    // Page values may be migrated in parallel. Always verify the current
    // target form definition instead of relying on an in-memory cache.
    private static readonly object allowedContentTypesLock = new();

    // Custom migrations must have a lower rank than default migrations.
    public int Rank => 100;

    public bool ShallMigrate(FieldMigrationContext context)
    {
        if (!string.Equals(
                context.SourceDataType,
                FieldDataType.Text,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IsSinglePathSelector(context.SourceFormControl))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(context.FieldName))
        {
            return false;
        }

        // During page-type creation, the standard migration tool does not
        // provide the page type code name. Therefore, match the field name.
        if (context.SourceObjectContext is EmptySourceObjectContext)
        {
            return mappings.Any(mapping =>
                string.Equals(
                    mapping.SourceFieldName,
                    context.FieldName,
                    StringComparison.OrdinalIgnoreCase));
        }

        // During page-data migration, DocumentSourceObjectContext contains
        // the page type. Here we check both class name and field name.
        if (context.SourceObjectContext is DocumentSourceObjectContext documentContext)
        {
            return mappings.Any(mapping =>
                string.Equals(
                    mapping.SourceClassName,
                    documentContext.NodeClass.ClassName,
                    StringComparison.OrdinalIgnoreCase)
                &&
                string.Equals(
                    mapping.SourceFieldName,
                    context.FieldName,
                    StringComparison.OrdinalIgnoreCase));
        }

        return false;
    }

    public void MigrateFieldDefinition(
        FormDefinitionPatcher formDefinitionPatcher,
        XElement field,
        XAttribute? columnTypeAttr,
        string fieldDescriptor)
    {
        // "contentitemreference" appears in the Xperience administration as
        // "Pages and reusable content".
        columnTypeAttr?.SetValue(FieldDataType.ContentItemReference);

        var settings = field.EnsureElement(
            FormDefinitionPatcher.FieldElemSettings);

        settings.RemoveNodes();

        settings.EnsureElement(
            FormDefinitionPatcher.SettingsElemControlname,
            element =>
                element.Value = FormComponents.AdminContentItemSelectorComponent);

        logger.LogInformation(
            "Changed Single path selector field '{FieldName}' to Combined content selector.",
            fieldDescriptor);
    }

    public Task<FieldMigrationResult> MigrateValue(
        object? sourceValue,
        FieldMigrationContext context)
    {
        // Empty K13 field remains empty.
        if (sourceValue is not string sourcePath ||
            string.IsNullOrWhiteSpace(sourcePath))
        {
            return Task.FromResult(
                new FieldMigrationResult(true, null));
        }

        if (context.SourceObjectContext is not DocumentSourceObjectContext documentContext)
        {
            logger.LogWarning(
                "Field '{FieldName}' cannot be converted because it is not in a page context.",
                context.FieldName);

            return Task.FromResult(
                new FieldMigrationResult(false, null));
        }

        SinglePathSelectorMapping? mapping = mappings.FirstOrDefault(item =>
            string.Equals(
                item.SourceClassName,
                documentContext.NodeClass.ClassName,
                StringComparison.OrdinalIgnoreCase)
            &&
            string.Equals(
                item.SourceFieldName,
                context.FieldName,
                StringComparison.OrdinalIgnoreCase));

        if (mapping is null)
        {
            return Task.FromResult(
                new FieldMigrationResult(false, null));
        }

        string? normalizedPath = NormalizeInternalPath(sourcePath);

        if (normalizedPath is null)
        {
            logger.LogWarning(
                "Field '{FieldName}' contains an invalid internal path '{Path}'.",
                context.FieldName,
                sourcePath);

            return Task.FromResult(
                new FieldMigrationResult(false, null));
        }

        // Find the K13 page by NodeAliasPath and current site.
        var matchingNodes = modelFacade.SelectWhere<ICmsTree>(
                "NodeSiteID = @siteId AND NodeAliasPath = @nodeAliasPath",
                new SqlParameter(
                    "siteId",
                    documentContext.Site.SiteID),
                new SqlParameter(
                    "nodeAliasPath",
                    normalizedPath))
            .ToList();

        if (matchingNodes.Count != 1)
        {
            logger.LogWarning(
                "Field '{FieldName}': expected one page for path '{Path}', but found {Count}.",
                context.FieldName,
                normalizedPath,
                matchingNodes.Count);

            return Task.FromResult(
                new FieldMigrationResult(false, null));
        }

        ICmsTree sourceNode = matchingNodes[0];

        EnsureAllowedContentType(
            documentContext.NodeClass.ClassName,
            context.FieldName,
            sourceNode.NodeClassID);

        // Get the final GUID used by the migrated Xperience content item.
        Guid targetContentItemGuid = spoiledGuidContext.EnsureNodeGuid(
            sourceNode.NodeGUID,
            sourceNode.NodeSiteID,
            sourceNode.NodeID);

        var references = new[]
        {
            new ContentItemReference
            {
                Identifier = targetContentItemGuid
            }
        };

        string targetValue = JsonConvert.SerializeObject(references);

        logger.LogInformation(
            "Single path selector converted: class '{ClassName}', field '{FieldName}', path '{Path}', target GUID '{Guid}'.",
            documentContext.NodeClass.ClassName,
            context.FieldName,
            normalizedPath,
            targetContentItemGuid);

        return Task.FromResult(
            new FieldMigrationResult(true, targetValue));
    }

    private void EnsureAllowedContentType(
        string targetClassName,
        string targetFieldName,
        int sourceNodeClassId)
    {
        lock (allowedContentTypesLock)
        {
            DataClassInfo targetClass =
                DataClassInfoProvider.GetDataClassInfo(targetClassName);

            var formInfo = new FormInfo(targetClass.ClassFormDefinition);
            FormFieldInfo? fieldInfo = formInfo.GetFormField(targetFieldName);

            if (fieldInfo is null)
            {
                logger.LogWarning(
                    "Allowed content type was not added because target field " +
                    "'{TargetClassName}.{TargetFieldName}' was not found.",
                    targetClassName,
                    targetFieldName);

                return;
            }

            ICmsClass? selectedPageType =
                modelFacade.SelectById<ICmsClass>(sourceNodeClassId);

            if (selectedPageType is null)
            {
                logger.LogWarning(
                    "Allowed content type was not added because source class " +
                    "ID '{SourceClassId}' was not found.",
                    sourceNodeClassId);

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

            // Read the database value again on every call. This restores the
            // setting if another migration operation saved an older form
            // definition after an earlier update.
            if (allowedTypeGuids.Contains(selectedPageType.ClassGUID))
            {
                return;
            }

            allowedTypeGuids.Add(selectedPageType.ClassGUID);

            fieldInfo.Settings[
                FormDefinitionPatcher.AllowedContentItemTypeIdentifiers] =
                JsonConvert.SerializeObject(allowedTypeGuids.ToArray());

            formInfo.UpdateFormField(targetFieldName, fieldInfo);
            targetClass.ClassFormDefinition = formInfo.GetXmlDefinition();
            DataClassInfoProvider.SetDataClassInfo(targetClass);

            logger.LogInformation(
                "Allowed content type '{AllowedClassName}' added to " +
                "'{TargetClassName}.{TargetFieldName}' and persisted.",
                selectedPageType.ClassName,
                targetClassName,
                targetFieldName);
        }
    }

    private static bool IsSinglePathSelector(string? formControl) =>
        string.Equals(
            formControl,
            Kx13FormControls.UserControlForText.Selectsinglepath,
            StringComparison.OrdinalIgnoreCase)
        ||
        string.Equals(
            formControl,
            Kx13FormControls.UserControlForText.SinglePathSelectorWithPermissions,
            StringComparison.OrdinalIgnoreCase);

    private static string? NormalizeInternalPath(string sourceValue)
    {
        string value = sourceValue
            .Trim()
            .Replace('\\', '/');

        // External URLs cannot be converted into content references.
        if (Uri.TryCreate(value, UriKind.Absolute, out _) ||
            value.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ||
            value.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        int queryOrFragmentPosition = value.IndexOfAny(['?', '#']);

        if (queryOrFragmentPosition >= 0)
        {
            value = value[..queryOrFragmentPosition];
        }

        if (value.StartsWith("~/", StringComparison.Ordinal))
        {
            value = value[1..];
        }

        if (!value.StartsWith('/'))
        {
            value = "/" + value;
        }

        if (value.Length > 1)
        {
            value = value.TrimEnd('/');
        }

        return string.IsNullOrWhiteSpace(value)
            ? null
            : value;
    }
}
