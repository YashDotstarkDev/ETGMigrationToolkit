using CMS.ContentEngine;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Logging;
using Migration.Tool.Common.Enumerations;
using Migration.Tool.Common.Services;
using Migration.Tool.KXP.Api.Services.CmsClass;
using Migration.Tool.Source;
using Migration.Tool.Source.Model;
using Migration.Tool.Source.Services.Model;
using Newtonsoft.Json.Linq;
using System.Collections.Concurrent;

namespace Migration.Tool.Extensions.CustomMigrations;

public class WidgetPathSelectorToCombinedSelectorMigration(
    ILogger<WidgetPathSelectorToCombinedSelectorMigration> logger,
    ISpoiledGuidContext spoiledGuidContext,
    ModelFacade modelFacade) : IWidgetPropertyMigration
{
    private const string MigratedComponent = Kx13FormComponents.Kentico_PathSelector;

    // Cache the full node so we can pass NodeID to the 3-arg EnsureNodeGuid overload,
    // avoiding an extra DB round-trip when a GUID is spoiled.
    // The migration class is registered as AddTransient, so this cache lives for the
    // lifetime of one WidgetMigrationService resolution (one migration run).
    private readonly ConcurrentDictionary<(string Path, int SiteId), ICmsTree?> nodeCache = new();

    public int Rank => 100;

    public bool ShallMigrate(WidgetPropertyMigrationContext context, string propertyName) =>
        MigratedComponent.Equals(context.EditingFormControlModel?.FormComponentIdentifier, StringComparison.InvariantCultureIgnoreCase);

    public Task<WidgetPropertyMigrationResult> MigrateWidgetProperty(string key, JToken? value, WidgetPropertyMigrationContext context)
    {
        (int siteId, _) = context;

        if (value?.ToObject<List<PathSelectorItem>>() is { Count: > 0 } items)
        {
            var result = new List<ContentItemReference>();

            foreach (var pathItem in items)
            {
                if (string.IsNullOrWhiteSpace(pathItem.NodeAliasPath))
                {
                    logger.LogWarning(
                        "Path selector item with empty NodeAliasPath skipped for property '{Property}'.",
                        key);
                    continue;
                }

                var node = ResolveNode(pathItem.NodeAliasPath, siteId);
                if (node is null)
                {
                    logger.LogError(
                        "Could not resolve NodeAliasPath '{Path}' (site {SiteId}) to a tree node. " +
                        "The item will be skipped for property '{Property}'.",
                        pathItem.NodeAliasPath, siteId, key);
                    continue;
                }

                // Guard against data-corrupted nodes where NodeGUID is NULL in the source DB.
                // Unbox<Guid> returns Guid.Empty (00000000-...) for DBNull — never write that
                // as a Content Hub identifier, it produces broken references.
                if (node.NodeGUID == Guid.Empty)
                {
                    logger.LogError(
                        "Node at NodeAliasPath '{Path}' (NodeID {NodeId}, site {SiteId}) has an empty NodeGUID in the source database. " +
                        "The item will be skipped for property '{Property}'.",
                        pathItem.NodeAliasPath, node.NodeID, siteId, key);
                    continue;
                }

                // Use the 3-arg overload so the spoiled-GUID context has the NodeID
                // available without issuing an extra DB query.
                result.Add(new ContentItemReference
                {
                    Identifier = spoiledGuidContext.EnsureNodeGuid(node.NodeGUID, node.NodeSiteID, node.NodeID)
                });
            }

            if (result.Count == 0 && items.Count > 0)
            {
                // Every item failed resolution — log clearly and leave the original value
                // rather than silently writing an empty array to the target.
                logger.LogError(
                    "All {Count} path selector item(s) for property '{Property}' failed to resolve. " +
                    "Original value will be preserved.",
                    items.Count, key);
                return Task.FromResult(new WidgetPropertyMigrationResult(value));
            }

            return Task.FromResult(new WidgetPropertyMigrationResult(JToken.FromObject(result)));
        }

        logger.LogError(
            "Failed to parse '{ComponentName}' json {Json}",
            MigratedComponent, value?.ToString() ?? "<null>");

        return Task.FromResult(new WidgetPropertyMigrationResult(value));
    }

    /// <summary>
    /// Resolves a NodeAliasPath + SiteId to the full <see cref="ICmsTree"/> record.
    /// Results are cached to avoid repeated SQL queries for the same path across widgets on the same page.
    /// </summary>
    private ICmsTree? ResolveNode(string nodeAliasPath, int siteId) =>
        nodeCache.GetOrAdd((nodeAliasPath, siteId), key =>
            modelFacade
                .SelectWhere<ICmsTree>(
                    "NodeAliasPath = @nodeAliasPath AND NodeSiteID = @siteId",
                    new SqlParameter("nodeAliasPath", key.Path),
                    new SqlParameter("siteId", key.SiteId))
                .FirstOrDefault());

    /// <summary>
    /// Routes specific widget properties to <see cref="WidgetPathSelectorToCombinedSelectorMigration"/>
    /// without relying on the IPC form-component metadata.  One instance is registered per distinct
    /// widget type identifier via <c>AddWidgetPathSelectorToCombinedSelector</c>.
    /// </summary>
    internal class WidgetRouter(
        string widgetTypeIdentifier,
        IReadOnlyList<string> propertyNames) : IWidgetMigration
    {
        public int Rank => 100;

        public bool ShallMigrate(WidgetMigrationContext context, WidgetIdentifier identifier) =>
            string.Equals(widgetTypeIdentifier, identifier.TypeIdentifier, StringComparison.InvariantCultureIgnoreCase);

        public Task<WidgetMigrationResult> MigrateWidget(WidgetIdentifier identifier, JToken? value, WidgetMigrationContext context)
        {
            var propertyMigrations = propertyNames.ToDictionary(
                name => name,
                _ => typeof(WidgetPathSelectorToCombinedSelectorMigration));

            return Task.FromResult(new WidgetMigrationResult(value, propertyMigrations));
        }
    }
}

/// <summary>
/// Configuration holder for <see cref="WidgetPathSelectorToCombinedSelectorMigration"/> mappings.
/// Passed to <c>AddWidgetPathSelectorToCombinedSelector</c> as a typed alternative to the
/// params-tuple overload.
/// </summary>
public sealed class PathSelectorMigrationOptions(IEnumerable<(string WidgetTypeIdentifier, string PropertyName)> mappings)
{
    public IReadOnlyList<(string WidgetTypeIdentifier, string PropertyName)> Mappings { get; } =
        mappings.ToList().AsReadOnly();
}
