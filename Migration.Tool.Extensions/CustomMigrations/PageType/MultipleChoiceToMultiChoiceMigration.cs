using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using CMS.DataEngine;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common;
using Migration.Tool.Common.Enumerations;
using Migration.Tool.KXP.Api.Auxiliary;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source.Contexts;

namespace Migration.Tool.Extensions.CustomMigrations;

public sealed record MultipleChoiceMapping(
    string SourceClassName,
    string SourceFieldName);

public sealed class MultipleChoiceToMultiChoiceMigration(
    IReadOnlyCollection<MultipleChoiceMapping> mappings,
    ILogger<MultipleChoiceToMultiChoiceMigration> logger)
    : IFieldMigration
{
    private const string TargetComponentIdentifier = "ReusableComponents.MultiChoiceSelector";
    private const string K13OptionsElement = "Options";
    private const string K13SelectedValuesSeparatorElement = "Separator";
    private const string K13MacroElement = "Macro";
    private const string TargetOptionsElement = "Options";
    private const string TargetDataSourceValueSeparatorElement = "DataSourceValueSeparator";
    private const string TargetSeparator = ";";

    public int Rank => 100;

    public bool ShallMigrate(FieldMigrationContext context)
    {
        if (!string.Equals(
                context.SourceFormControl,
                Kx13FormControls.UserControlForText.MultipleChoiceControl,
                StringComparison.OrdinalIgnoreCase)
            || string.IsNullOrWhiteSpace(context.FieldName))
        {
            return false;
        }

        if (context.SourceObjectContext is EmptySourceObjectContext)
        {
            return mappings.Any(mapping =>
                string.Equals(
                    mapping.SourceFieldName,
                    context.FieldName,
                    StringComparison.OrdinalIgnoreCase));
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
        XElement settings = field.EnsureElement(FormDefinitionPatcher.FieldElemSettings);

        string sourceOptions = settings
            .Element(K13OptionsElement)?
            .Value?
            .Trim() ?? string.Empty;

        string sourceMacro = settings
            .Element(K13MacroElement)?
            .Value?
            .Trim() ?? string.Empty;

        string sourceSelectedValuesSeparator = settings
            .Element(K13SelectedValuesSeparatorElement)?
            .Value?
            .Trim() ?? string.Empty;

        if (string.IsNullOrEmpty(sourceSelectedValuesSeparator))
        {
            sourceSelectedValuesSeparator = TargetSeparator;
        }

        columnTypeAttr?.SetValue(FieldDataType.Text);

        if (string.IsNullOrWhiteSpace(sourceOptions))
        {
            settings.RemoveNodes();

            settings.EnsureElement(
                FormDefinitionPatcher.SettingsElemControlname,
                element => element.Value = FormComponents.AdminTextInputComponent);

            logger.LogWarning(
                "Multiple choice field '{FieldName}' uses a dynamic K13 option source '{SourceType}' and cannot be converted automatically. Migrating it as Text input.",
                fieldDescriptor,
                string.IsNullOrWhiteSpace(sourceMacro) ? "unknown" : "Macro");

            return;
        }

        string targetOptions = ConvertK13Options(sourceOptions);

        settings.RemoveNodes();

        settings.EnsureElement(
            FormDefinitionPatcher.SettingsElemControlname,
            element => element.Value = TargetComponentIdentifier);

        settings.EnsureElement(
            TargetOptionsElement,
            element => element.Value = targetOptions);

        settings.EnsureElement(
            TargetDataSourceValueSeparatorElement,
            element => element.Value = TargetSeparator);

        logger.LogInformation(
            "Changed K13 Multiple choice field '{FieldName}' to custom MultiChoice Selector '{ComponentIdentifier}'. Source separator was '{SourceSeparator}' and target separator is ';'.",
            fieldDescriptor,
            TargetComponentIdentifier,
            sourceSelectedValuesSeparator);
    }

    public Task<FieldMigrationResult> MigrateValue(
        object? sourceValue,
        FieldMigrationContext context)
    {
        if (sourceValue is null || sourceValue == DBNull.Value)
        {
            return SuccessWithNull();
        }

        string? sourceText = Convert.ToString(sourceValue, CultureInfo.InvariantCulture);

        if (string.IsNullOrWhiteSpace(sourceText))
        {
            return SuccessWithNull();
        }

        string targetValue = NormalizeSelectedValues(sourceText);

        if (context.SourceObjectContext is not DocumentSourceObjectContext documentContext)
        {
            logger.LogWarning(
                "Multiple choice value for field '{FieldName}' is not in a page context. The value was normalized using ';'.",
                context.FieldName);

            return Task.FromResult(new FieldMigrationResult(true, targetValue));
        }

        logger.LogInformation(
            "Multiple choice value migrated: class '{ClassName}', field '{FieldName}', source value '{SourceValue}', target value '{TargetValue}'.",
            documentContext.NodeClass.ClassName,
            context.FieldName,
            sourceText,
            targetValue);

        return Task.FromResult(new FieldMigrationResult(true, targetValue));
    }

    private static string ConvertK13Options(string sourceOptions)
    {
        string normalized = sourceOptions
            .Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace('\r', '\n')
            .Trim();

        string[] existingLines = normalized.Split(
            '\n',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        List<(string Value, string Text)> options = existingLines.Length > 1
            ? existingLines.Select(ParseK13Option).ToList()
            : ParseSingleLineK13Options(normalized);

        return string.Join(
            Environment.NewLine,
            options.Select(option => $"{option.Value}{TargetSeparator}{option.Text}"));
    }

    private static List<(string Value, string Text)> ParseSingleLineK13Options(string sourceOptions)
    {
        MatchCollection valueAndTextMatches = Regex.Matches(
            sourceOptions,
            @"(?<value>\S+?);(?<text>.*?)(?=\s+\S+?;|$)",
            RegexOptions.CultureInvariant);

        if (valueAndTextMatches.Count > 0)
        {
            return valueAndTextMatches
                .Select(match =>
                {
                    string value = match.Groups["value"].Value.Trim();
                    string text = match.Groups["text"].Value.Trim();

                    return (
                        Value: value,
                        Text: string.IsNullOrEmpty(text) ? value : text
                    );
                })
                .ToList();
        }

        return sourceOptions
            .Split(
                (char[]?)null,
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(option => (Value: option, Text: option))
            .ToList();
    }

    private static (string Value, string Text) ParseK13Option(string option)
    {
        int separatorPosition = option.IndexOf(';');

        if (separatorPosition < 0)
        {
            string value = option.Trim();
            return (Value: value, Text: value);
        }

        string optionValue = option[..separatorPosition].Trim();
        string optionText = option[(separatorPosition + 1)..].Trim();

        return (
            Value: optionValue,
            Text: string.IsNullOrEmpty(optionText) ? optionValue : optionText
        );
    }

    private static string NormalizeSelectedValues(string sourceValue)
    {
        string normalized = sourceValue.Trim();

        normalized = normalized.Replace("|", TargetSeparator, StringComparison.Ordinal);

        string[] selectedValues = normalized.Split(
            TargetSeparator,
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return string.Join(TargetSeparator, selectedValues);
    }

    private static Task<FieldMigrationResult> SuccessWithNull() =>
        Task.FromResult(new FieldMigrationResult(true, null));
}

public static class MultipleChoiceMigrationServiceCollectionExtensions
{
    public static IServiceCollection AddK13MultipleChoiceMigration(
        this IServiceCollection services,
        params (string SourceClassName, string SourceFieldName)[] fields)
    {
        if (fields.Length == 0)
        {
            throw new ArgumentException(
                "At least one page type and field mapping must be provided.",
                nameof(fields));
        }

        MultipleChoiceMapping[] mappings = fields
            .Where(field =>
                !string.IsNullOrWhiteSpace(field.SourceClassName)
                && !string.IsNullOrWhiteSpace(field.SourceFieldName))
            .Select(field => new MultipleChoiceMapping(
                field.SourceClassName.Trim(),
                field.SourceFieldName.Trim()))
            .Distinct()
            .ToArray();

        if (mappings.Length == 0)
        {
            throw new ArgumentException(
                "At least one valid page type and field mapping must be provided.",
                nameof(fields));
        }

        services.AddTransient<IFieldMigration>(serviceProvider =>
            new MultipleChoiceToMultiChoiceMigration(
                mappings,
                serviceProvider.GetRequiredService<ILogger<MultipleChoiceToMultiChoiceMigration>>()));

        return services;
    }
}
