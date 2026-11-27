using System.Xml.Linq;

using CMS.DataEngine;

using Microsoft.Extensions.Logging;

using Migration.Tool.Common.Enumerations;
using Migration.Tool.Common.Services;
using Migration.Tool.KXP.Api.Auxiliary;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source.Contexts;

using Newtonsoft.Json;

namespace Migration.Tool.Extensions.CustomMigrations;

/// <summary>
/// Converts a Kentico 13 GUID field using the selectdocument
/// form control into Pages and reusable content using the
/// Combined content selector.
/// </summary>
public sealed class UniqueIdentifierToCombinedSelectorMigration(
    UniqueIdentifierToCombinedSelectorMapping mapping,
    ISpoiledGuidContext spoiledGuidContext,
    ILogger<UniqueIdentifierToCombinedSelectorMigration> logger)
    : IFieldMigration
{
    private const string MaximumItems = "1";

    public int Rank => 100;

    public bool ShallMigrate(
        FieldMigrationContext context)
    {
        if (!string.Equals(
                context.SourceDataType,
                KsFieldDataType.Guid,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(
                context.SourceFormControl,
                Kx13FormControls.UserControlForText.Selectdocument,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(
                context.FieldName,
                mapping.SourceFieldName,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        /*
         * While migrating the field definition, the migration tool
         * does not provide the source class name.
         *
         * While migrating page values, the class name is available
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
        // Pages and reusable content data type.
        columnTypeAttr?.SetValue(
            FieldDataType.ContentItemReference);

        field.SetAttributeValue(
            FormDefinitionPatcher.FieldAttrSize,
            FormDefinitionPatcher.FieldAttrSizeZero);

        field.SetAttributeValue(
            FormDefinitionPatcher.FieldAttrVisible,
            true);

        field.SetAttributeValue(
            FormDefinitionPatcher.FieldAttrEnabled,
            true);

        XElement settings = EnsureChildElement(
            field,
            FormDefinitionPatcher.FieldElemSettings);

        // The old selectdocument settings are not valid for XbyK.
        settings.RemoveNodes();

        AddSetting(
            settings,
            FormDefinitionPatcher.SettingsElemControlname,
            FormComponents.AdminContentItemSelectorComponent);

        AddSetting(
            settings,
            FormDefinitionPatcher.SettingsMaximumitems,
            MaximumItems);

        logger.LogInformation(
            "Changed Unique identifier field " +
            "'{ClassName}.{FieldName}' to Pages and reusable content " +
            "with Combined content selector.",
            mapping.SourceClassName,
            fieldDescriptor);
    }

    public Task<FieldMigrationResult> MigrateValue(
        object? sourceValue,
        FieldMigrationContext context)
    {
        if (IsEmptyValue(sourceValue))
        {
            return SuccessWithNull();
        }

        if (context.SourceObjectContext
            is not DocumentSourceObjectContext documentContext)
        {
            logger.LogWarning(
                "Unique identifier field '{ClassName}.{FieldName}' " +
                "is not in a page context. Migrating null.",
                mapping.SourceClassName,
                mapping.SourceFieldName);

            return SuccessWithNull();
        }

        if (!string.Equals(
                documentContext.NodeClass.ClassName,
                mapping.SourceClassName,
                StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Unique identifier field mapping expected class " +
                "'{ExpectedClass}' but received '{ActualClass}'. " +
                "Migrating null.",
                mapping.SourceClassName,
                documentContext.NodeClass.ClassName);

            return SuccessWithNull();
        }

        if (!TryGetGuid(
                sourceValue,
                out Guid sourceNodeGuid))
        {
            logger.LogWarning(
                "Unique identifier value could not be read: " +
                "class '{ClassName}', field '{FieldName}', " +
                "value '{Value}'. Migrating null.",
                mapping.SourceClassName,
                mapping.SourceFieldName,
                sourceValue);

            return SuccessWithNull();
        }

        /*
         * The K13 selectdocument field stores a NodeGUID.
         * EnsureNodeGuid returns the corresponding target GUID.
         */
        Guid targetGuid =
            spoiledGuidContext.EnsureNodeGuid(
                sourceNodeGuid,
                documentContext.Site.SiteID);

        /*
         * Avoid ContentItemReference because it is not available
         * in this migration-tool version.
         *
         * The anonymous object produces the same expected JSON:
         * [{"Identifier":"target-guid"}]
         */
        var targetReferences = new[]
        {
            new
            {
                Identifier = targetGuid
            }
        };

        string migratedValue =
            JsonConvert.SerializeObject(
                targetReferences);

        logger.LogInformation(
            "Unique identifier converted: class '{ClassName}', " +
            "field '{FieldName}', source NodeGUID '{SourceGuid}', " +
            "target GUID '{TargetGuid}'.",
            mapping.SourceClassName,
            mapping.SourceFieldName,
            sourceNodeGuid,
            targetGuid);

        return Task.FromResult(
            new FieldMigrationResult(
                true,
                migratedValue));
    }

    private static bool IsEmptyValue(
        object? sourceValue) =>
        sourceValue is null
        || sourceValue == DBNull.Value
        || string.IsNullOrWhiteSpace(
            sourceValue.ToString());

    private static bool TryGetGuid(
        object? sourceValue,
        out Guid value)
    {
        if (sourceValue is Guid sourceGuid
            && sourceGuid != Guid.Empty)
        {
            value = sourceGuid;
            return true;
        }

        if (sourceValue is string sourceText
            && Guid.TryParse(
                sourceText.Trim(),
                out Guid parsedGuid)
            && parsedGuid != Guid.Empty)
        {
            value = parsedGuid;
            return true;
        }

        value = Guid.Empty;
        return false;
    }

    private static Task<FieldMigrationResult>
        SuccessWithNull() =>
        Task.FromResult(
            new FieldMigrationResult(
                true,
                null));

    private static XElement EnsureChildElement(
        XElement parent,
        XName elementName)
    {
        XElement? existingElement =
            parent.Element(elementName);

        if (existingElement is not null)
        {
            return existingElement;
        }

        var newElement =
            new XElement(elementName);

        parent.Add(newElement);

        return newElement;
    }

    private static void AddSetting(
        XElement settings,
        XName settingName,
        string settingValue)
    {
        XElement setting =
            EnsureChildElement(
                settings,
                settingName);

        setting.Value = settingValue;
    }
}

public sealed record UniqueIdentifierToCombinedSelectorMapping(
    string SourceClassName,
    string SourceFieldName);
