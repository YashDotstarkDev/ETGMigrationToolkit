using Microsoft.Extensions.Logging;
using Migration.Tool.Source;
using Migration.Tool.Source.Model;
using Migration.Tool.Source.Mappers.ContentItemMapperDirectives;

namespace Migration.Tool.Extensions.CustomMigrations;

public class GenericChildLinkDirector : ContentItemDirectorBase
{
    private readonly IReadOnlyList<ChildLinkMapping> mappings;
    private readonly ModelFacade modelFacade;
    private readonly ILogger<GenericChildLinkDirector> logger;

    public GenericChildLinkDirector(
        IReadOnlyList<ChildLinkMapping> mappings,
        ModelFacade modelFacade,
        ILogger<GenericChildLinkDirector> logger)
    {
        this.mappings = mappings;
        this.modelFacade = modelFacade;
        this.logger = logger;
    }

    public override void Direct(ContentItemSource source, IContentItemActionProvider options)
    {
        // Get all mappings that apply to this source class (case-insensitive comparison)
        var applicableMappings = mappings
            .Where(m => string.Equals(m.SourceClassName, source.SourceClassName, StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (applicableMappings.Count == 0)
        {
            return;
        }

        // Ensure source has child nodes to link
        if (source.ChildNodes is null || !source.ChildNodes.Any())
        {
            return;
        }

        // Apply each mapping only to children of its configured page type.
        foreach (var mapping in applicableMappings)
        {
            var matchingChildren = source.ChildNodes
                .Where(child => string.Equals(
                    modelFacade.SelectById<ICmsClass>(child.NodeClassID)?.ClassName,
                    mapping.ChildClassName,
                    StringComparison.OrdinalIgnoreCase))
                .ToList();

            logger.LogInformation(
                "GenericChildLinkDirector: source '{SourceClassName}', child type " +
                "'{ChildClassName}' -> field '{TargetFieldName}' matched {Count} child node(s)",
                source.SourceClassName,
                mapping.ChildClassName,
                mapping.TargetFieldName,
                matchingChildren.Count);

            if (matchingChildren.Count > 0)
            {
                options.LinkChildren(mapping.TargetFieldName, matchingChildren);
            }
        }
    }

    public record ChildLinkMapping(string SourceClassName, string TargetFieldName, string ChildClassName);
}
