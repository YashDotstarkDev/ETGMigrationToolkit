using CMS.ContentEngine;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common.Enumerations;
using Migration.Tool.Common.Services;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source.Services.Model;
using Newtonsoft.Json.Linq;

namespace Migration.Tool.Extensions.CustomMigrations;

public class WidgetPageSelectorToCombinedSelectorMigration(
    ILogger<WidgetPageSelectorToCombinedSelectorMigration> logger,
    ISpoiledGuidContext spoiledGuidContext) : IWidgetPropertyMigration
{
    private const string MigratedComponent = Kx13FormComponents.Kentico_PageSelector;

    public int Rank => 100;

    public bool ShallMigrate(WidgetPropertyMigrationContext context, string propertyName)
        => MigratedComponent.Equals(context.EditingFormControlModel?.FormComponentIdentifier, StringComparison.InvariantCultureIgnoreCase);

    public Task<WidgetPropertyMigrationResult> MigrateWidgetProperty(string key, JToken? value, WidgetPropertyMigrationContext context)
    {
        (int siteId, _) = context;

        if (value?.ToObject<List<PageSelectorItem>>() is { Count: > 0 } items)
        {
            var result = items.Select(pageSelectorItem => new ContentItemReference
            {
                Identifier = spoiledGuidContext.EnsureNodeGuid(pageSelectorItem.NodeGuid, siteId)
            }).ToList();

            var resultAsJToken = JToken.FromObject(result);
            return Task.FromResult(new WidgetPropertyMigrationResult(resultAsJToken));
        }
        else
        {
            logger.LogError("Failed to parse ''{ComponentName}'' json {Json}", MigratedComponent, value?.ToString() ?? "<null>");

            // leave value as it is
            return Task.FromResult(new WidgetPropertyMigrationResult(value));
        }
    }

    internal class WidgetRouter(
        string widgetTypeIdentifier,
        IReadOnlyList<string> propertyNames) : IWidgetMigration
    {
        public int Rank => 100;

        public bool ShallMigrate(WidgetMigrationContext context, WidgetIdentifier identifier)
            => string.Equals(widgetTypeIdentifier, identifier.TypeIdentifier, StringComparison.InvariantCultureIgnoreCase);

        public Task<WidgetMigrationResult> MigrateWidget(WidgetIdentifier identifier, JToken? value, WidgetMigrationContext context)
        {
            var propertyMigrations = propertyNames.ToDictionary(
                name => name,
                _ => typeof(WidgetPageSelectorToCombinedSelectorMigration)
            );

            return Task.FromResult(new WidgetMigrationResult(value, propertyMigrations));
        }
    }
}

public sealed class PageSelectorMigrationOptions(IEnumerable<(string WidgetTypeIdentifier, string PropertyName)> mappings)
{
    public IReadOnlyList<(string WidgetTypeIdentifier, string PropertyName)> Mappings { get; } =
        mappings.ToList().AsReadOnly();
}
