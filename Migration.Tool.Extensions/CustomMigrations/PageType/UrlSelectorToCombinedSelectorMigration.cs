using System.Xml.Linq;
using CMS.ContentEngine;
using CMS.DataEngine;
using CMS.FormEngine;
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

public sealed record UrlSelectorMapping(
    string SourceClassName,
    string SourceFieldName);

public sealed class UrlSelectorToCombinedSelectorMigration(
    IReadOnlyCollection<UrlSelectorMapping> mappings,
    IReadOnlySet<string> internalDomains,
    ModelFacade modelFacade,
    ISpoiledGuidContext spoiledGuidContext,
    ILogger<UrlSelectorToCombinedSelectorMigration> logger) : IFieldMigration
{
    private readonly Dictionary<string, HashSet<int>> fieldAllowedTypes =
        new(StringComparer.OrdinalIgnoreCase);

    public int Rank => 100;

    public bool ShallMigrate(FieldMigrationContext context)
    {
        if (!string.Equals(context.SourceDataType, FieldDataType.Text, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(
                context.SourceFormControl,
                Kx13FormControls.UserControlForText.UrlSelector,
                StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(context.FieldName))
        {
            return false;
        }

        // The standard field-definition context contains the field name, but not
        // its page type. The page type is also checked below during value migration.
        if (context.SourceObjectContext is EmptySourceObjectContext)
        {
            return mappings.Any(mapping =>
                string.Equals(mapping.SourceFieldName, context.FieldName, StringComparison.OrdinalIgnoreCase));
        }

        return context.SourceObjectContext is DocumentSourceObjectContext documentContext
            && mappings.Any(mapping =>
                string.Equals(
                    mapping.SourceClassName,
                    documentContext.NodeClass.ClassName,
                    StringComparison.OrdinalIgnoreCase)
                && string.Equals(
                    mapping.SourceFieldName,
                    context.FieldName,
                    StringComparison.OrdinalIgnoreCase));
    }

    public void MigrateFieldDefinition(
        FormDefinitionPatcher formDefinitionPatcher,
        XElement field,
        XAttribute? columnTypeAttr,
        string fieldDescriptor)
    {
        columnTypeAttr?.SetValue(FieldDataType.ContentItemReference);

        var settings = field.EnsureElement(FormDefinitionPatcher.FieldElemSettings);
        settings.RemoveNodes();
        settings.EnsureElement(
            FormDefinitionPatcher.SettingsElemControlname,
            element => element.Value = FormComponents.AdminContentItemSelectorComponent);

        logger.LogInformation(
            "Changed URL selector field '{FieldName}' to Combined content selector.",
            fieldDescriptor);
    }

    public Task<FieldMigrationResult> MigrateValue(
        object? sourceValue,
        FieldMigrationContext context)
    {
        if (sourceValue is not string rawValue || string.IsNullOrWhiteSpace(rawValue))
        {
            return SuccessWithNull();
        }

        if (context.SourceObjectContext is not DocumentSourceObjectContext documentContext)
        {
            logger.LogWarning(
                "URL selector field '{FieldName}' is not in a page context. Migrating null.",
                context.FieldName);
            return SuccessWithNull();
        }

        if (!TryGetInternalPath(rawValue, out string? internalPath, out string? reason))
        {
            logger.LogWarning(
                "URL selector skipped: class '{ClassName}', field '{FieldName}', value '{Value}'. {Reason} Migrating null.",
                documentContext.NodeClass.ClassName,
                context.FieldName,
                rawValue,
                reason);
            return SuccessWithNull();
        }

        var matchingNodes = modelFacade.SelectWhere<ICmsTree>(
                "NodeSiteID = @siteId AND NodeAliasPath = @nodeAliasPath",
                new SqlParameter("siteId", documentContext.Site.SiteID),
                new SqlParameter("nodeAliasPath", internalPath))
            .ToList();

        if (matchingNodes.Count != 1)
        {
            logger.LogWarning(
                "URL selector path not resolved: class '{ClassName}', field '{FieldName}', path '{Path}', matches {Count}. Migrating null.",
                documentContext.NodeClass.ClassName,
                context.FieldName,
                internalPath,
                matchingNodes.Count);
            return SuccessWithNull();
        }

        ICmsTree sourceNode = matchingNodes[0];

        EnsureAllowedContentType(
            documentContext.NodeClass.ClassName,
            context.FieldName,
            sourceNode.NodeClassID);

        Guid targetContentItemGuid = spoiledGuidContext.EnsureNodeGuid(
            sourceNode.NodeGUID,
            sourceNode.NodeSiteID,
            sourceNode.NodeID);

        string targetValue = JsonConvert.SerializeObject(
            new[]
            {
                new ContentItemReference { Identifier = targetContentItemGuid }
            });

        logger.LogInformation(
            "URL selector converted: class '{ClassName}', field '{FieldName}', value '{Value}', path '{Path}', target GUID '{Guid}'.",
            documentContext.NodeClass.ClassName,
            context.FieldName,
            rawValue,
            internalPath,
            targetContentItemGuid);

        return Task.FromResult(new FieldMigrationResult(true, targetValue));
    }

    private void EnsureAllowedContentType(
        string targetClassName,
        string targetFieldName,
        int sourceNodeClassId)
    {
        string key = $"{targetClassName}|{targetFieldName}";

        if (!fieldAllowedTypes.TryGetValue(key, out HashSet<int>? allowedClassIds))
        {
            allowedClassIds = [];
            fieldAllowedTypes[key] = allowedClassIds;
        }

        if (allowedClassIds.Contains(sourceNodeClassId))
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

        allowedClassIds.Add(sourceNodeClassId);

        logger.LogInformation(
            "Allowed content type '{AllowedClassName}' added to " +
            "'{TargetClassName}.{TargetFieldName}'.",
            selectedPageType.ClassName,
            targetClassName,
            targetFieldName);
    }

    private bool TryGetInternalPath(
        string rawValue,
        out string? internalPath,
        out string? reason)
    {
        string value = rawValue.Trim().Replace('\\', '/');

        if (value.StartsWith("~/", StringComparison.Ordinal))
        {
            internalPath = NormalizePath(value[1..]);
            reason = null;
            return internalPath is not null;
        }

        if (value.StartsWith("/", StringComparison.Ordinal)
            && !value.StartsWith("//", StringComparison.Ordinal))
        {
            internalPath = NormalizePath(value);
            reason = null;
            return internalPath is not null;
        }

        if (!TryCreateHttpUri(value, out Uri? uri))
        {
            internalPath = null;
            reason = "The value is not a supported internal path or HTTP/HTTPS URL.";
            return false;
        }

        if (!internalDomains.Contains(uri.Host))
        {
            internalPath = null;
            reason = $"Domain '{uri.Host}' is external.";
            return false;
        }

        internalPath = NormalizePath(Uri.UnescapeDataString(uri.AbsolutePath));
        reason = internalPath is null ? "The internal URL does not contain a usable page path." : null;
        return internalPath is not null;
    }

    private static bool TryCreateHttpUri(
        string value,
        out Uri? uri)
    {
        // Fully qualified URL, for example:
        // https://www.entiretravel.com.au/store
        if (Uri.TryCreate(value, UriKind.Absolute, out uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps))
        {
            return true;
        }

        // Protocol-relative URL, for example:
        // //www.entiretravel.com.au/store
        string valueWithScheme = value.StartsWith("//", StringComparison.Ordinal)
            ? $"https:{value}"
            : $"https://{value}";

        // Domain and path without a scheme, for example:
        // www.entiretravel.com.au/store
        return Uri.TryCreate(valueWithScheme, UriKind.Absolute, out uri)
            && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps);
    }

    private static string? NormalizePath(string rawPath)
    {
        string path = rawPath.Trim();
        int queryOrFragmentPosition = path.IndexOfAny(['?', '#']);

        if (queryOrFragmentPosition >= 0)
        {
            path = path[..queryOrFragmentPosition];
        }

        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        if (path.Length > 1)
        {
            path = path.TrimEnd('/');
        }

        return string.IsNullOrWhiteSpace(path) ? null : path;
    }

    private static Task<FieldMigrationResult> SuccessWithNull() =>
        Task.FromResult(new FieldMigrationResult(true, null));
}
