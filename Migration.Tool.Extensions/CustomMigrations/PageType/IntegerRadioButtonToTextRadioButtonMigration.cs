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
/// Converts a configured Kentico 13 Integer field using
/// RadioButtonsControl into an XbyK Text field using
/// the Radio button group component.
/// </summary>
public sealed class IntegerRadioButtonToTextRadioButtonMigration(
    IntegerRadioButtonToTextRadioButtonMapping mapping,
    ILogger<IntegerRadioButtonToTextRadioButtonMigration> logger)
    : IFieldMigration
{
    private const int TargetTextSize = 200;

    public int Rank => 100;

    public bool ShallMigrate(
        FieldMigrationContext context)
    {
        if (!string.Equals(
                context.SourceDataType,
                KsFieldDataType.Integer,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(
                context.SourceFormControl,
                Kx13FormControls.UserControlForText.RadioButtonsControl,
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
        // Convert the Integer data type to Text.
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

        // Convert the K13 radio control to the XbyK radio group.
        controlNameElement.Value =
            FormComponents.AdminRadioGroupComponent;

        /*
         * Do not clear the remaining settings.
         *
         * The K13 radio options are stored in the field settings.
         * Keeping those settings allows the option list to migrate.
         */

        logger.LogInformation(
            "Changed Integer radio-button field " +
            "'{ClassName}.{FieldName}' to Text with Radio button group.",
            mapping.SourceClassName,
            fieldDescriptor);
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
                "Integer radio-button migration expected class " +
                "'{ExpectedClass}' but received '{ActualClass}'. " +
                "Migrating null.",
                mapping.SourceClassName,
                documentContext.NodeClass.ClassName);

            return SuccessWithNull();
        }

        string migratedValue =
            ConvertToText(
                sourceValue);

        logger.LogInformation(
            "Integer radio-button value converted to Text: " +
            "class '{ClassName}', field '{FieldName}', value '{Value}'.",
            mapping.SourceClassName,
            mapping.SourceFieldName,
            migratedValue);

        return Task.FromResult(
            new FieldMigrationResult(
                true,
                migratedValue));
    }

    private static string ConvertToText(
        object sourceValue)
    {
        if (sourceValue is int integerValue)
        {
            return integerValue.ToString(
                CultureInfo.InvariantCulture);
        }

        if (sourceValue is long longValue)
        {
            return longValue.ToString(
                CultureInfo.InvariantCulture);
        }

        if (sourceValue is short shortValue)
        {
            return shortValue.ToString(
                CultureInfo.InvariantCulture);
        }

        if (sourceValue is byte byteValue)
        {
            return byteValue.ToString(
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

public sealed record IntegerRadioButtonToTextRadioButtonMapping(
    string SourceClassName,
    string SourceFieldName);
