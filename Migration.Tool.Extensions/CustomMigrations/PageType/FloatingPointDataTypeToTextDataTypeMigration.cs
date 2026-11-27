using System.Globalization;
using System.Xml.Linq;

using CMS.DataEngine;

using Microsoft.Extensions.Logging;

using Migration.Tool.Common.Enumerations;
using Migration.Tool.KXP.Api.Auxiliary;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source.Contexts;

namespace Migration.Tool.Extensions.CustomMigrations;

/// <summary>
/// Converts Kentico 13 Floating-point fields to XbyK Text fields.
///
/// TextBoxControl becomes Text input.
/// RadioButtonsControl becomes Radio button group.
/// </summary>
public sealed class FloatingPointDataTypeToTextDataTypeMigration(
    FloatingPointToTextMapping mapping,
    ILogger<FloatingPointDataTypeToTextDataTypeMigration> logger)
    : IFieldMigration
{
    private const int TargetTextSize = 200;

    public int Rank => 100;

    public bool ShallMigrate(
        FieldMigrationContext context)
    {
        if (!string.Equals(
                context.SourceDataType,
                KsFieldDataType.Double,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!IsSupportedFormControl(
                context.SourceFormControl))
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
         * Class information is available only while the page value
         * is being migrated.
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
        string? sourceFormControl =
            GetSettingValue(
                field,
                FormDefinitionPatcher.SettingsElemControlname);

        string targetFormComponent =
            GetTargetFormComponent(
                sourceFormControl);

        // Change Double to Text.
        columnTypeAttr?.SetValue(
            FieldDataType.Text);

        field.SetAttributeValue(
            FormDefinitionPatcher.FieldAttrSize,
            TargetTextSize);

        field.SetAttributeValue(
            FormDefinitionPatcher.FieldAttrVisible,
            true);

        field.SetAttributeValue(
            FormDefinitionPatcher.FieldAttrEnabled,
            true);

        XElement settings =
            EnsureChildElement(
                field,
                FormDefinitionPatcher.FieldElemSettings);

        XElement controlNameElement =
            EnsureChildElement(
                settings,
                FormDefinitionPatcher.SettingsElemControlname);

        controlNameElement.Value =
            targetFormComponent;

        /*
         * Do not delete the remaining settings.
         *
         * RadioButtonsControl stores its radio options in the
         * field settings. Those options need to remain.
         */

        logger.LogInformation(
            "Changed Floating-point field " +
            "'{ClassName}.{FieldName}' to Text. " +
            "Source control '{SourceControl}' changed to " +
            "'{TargetComponent}'.",
            mapping.SourceClassName,
            fieldDescriptor,
            sourceFormControl,
            targetFormComponent);
    }

    public Task<FieldMigrationResult> MigrateValue(
        object? sourceValue,
        FieldMigrationContext context)
    {
        if (sourceValue is null
            || sourceValue == DBNull.Value)
        {
            return SuccessWithNull();
        }

        if (context.SourceObjectContext
            is DocumentSourceObjectContext documentContext
            && !string.Equals(
                documentContext.NodeClass.ClassName,
                mapping.SourceClassName,
                StringComparison.OrdinalIgnoreCase))
        {
            logger.LogWarning(
                "Floating-point migration expected class " +
                "'{ExpectedClass}' but received '{ActualClass}'. " +
                "Migrating null.",
                mapping.SourceClassName,
                documentContext.NodeClass.ClassName);

            return SuccessWithNull();
        }

        string migratedValue =
            ConvertToInvariantString(
                sourceValue);

        logger.LogInformation(
            "Floating-point value converted to Text: " +
            "class '{ClassName}', field '{FieldName}', " +
            "value '{Value}'.",
            mapping.SourceClassName,
            mapping.SourceFieldName,
            migratedValue);

        return Task.FromResult(
            new FieldMigrationResult(
                true,
                migratedValue));
    }

    private static bool IsSupportedFormControl(
        string? sourceFormControl) =>
        string.Equals(
            sourceFormControl,
            Kx13FormControls.UserControlForText.TextBoxControl,
            StringComparison.OrdinalIgnoreCase)
        ||
        string.Equals(
            sourceFormControl,
            Kx13FormControls.UserControlForText.RadioButtonsControl,
            StringComparison.OrdinalIgnoreCase);

    private static string GetTargetFormComponent(
        string? sourceFormControl) =>
        string.Equals(
            sourceFormControl,
            Kx13FormControls.UserControlForText.RadioButtonsControl,
            StringComparison.OrdinalIgnoreCase)
            ? FormComponents.AdminRadioGroupComponent
            : FormComponents.AdminTextInputComponent;

    private static string ConvertToInvariantString(
        object sourceValue)
    {
        if (sourceValue is double doubleValue)
        {
            return doubleValue.ToString(
                "R",
                CultureInfo.InvariantCulture);
        }

        if (sourceValue is float floatValue)
        {
            return floatValue.ToString(
                "R",
                CultureInfo.InvariantCulture);
        }

        if (sourceValue is IFormattable formattableValue)
        {
            return formattableValue.ToString(
                       null,
                       CultureInfo.InvariantCulture)
                   ?? string.Empty;
        }

        return sourceValue.ToString()
               ?? string.Empty;
    }

    private static string? GetSettingValue(
        XElement field,
        XName settingName) =>
        field
            .Element(
                FormDefinitionPatcher.FieldElemSettings)?
            .Element(settingName)?
            .Value;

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

    private static Task<FieldMigrationResult>
        SuccessWithNull() =>
        Task.FromResult(
            new FieldMigrationResult(
                true,
                null));
}

public sealed record FloatingPointToTextMapping(
    string SourceClassName,
    string SourceFieldName);
