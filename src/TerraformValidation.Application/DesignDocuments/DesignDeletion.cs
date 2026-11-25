namespace TerraformValidation.Application.DesignDocuments;

/// <summary>
/// An in-memory model of the design-related rows across designs, with their
/// association links. Pages, styles, variable collections, components, and
/// interactions belong directly to a design; layers and guides belong via a
/// page; variables via a collection; export settings via a layer.
/// </summary>
public sealed class DesignStore
{
    public List<PageRow> Pages { get; set; } = new();
    public List<LayerRow> Layers { get; set; } = new();
    public List<StyleRow> Styles { get; set; } = new();
    public List<CollectionRow> Collections { get; set; } = new();
    public List<VariableRow> Variables { get; set; } = new();
    public List<ComponentRow> Components { get; set; } = new();
    public List<InteractionRow> Interactions { get; set; } = new();
    public List<GuideRow> Guides { get; set; } = new();
    public List<ExportRow> ExportSettings { get; set; } = new();
}

public sealed record PageRow(Guid Id, Guid DesignId);
public sealed record LayerRow(Guid Id, Guid PageId);
public sealed record StyleRow(Guid Id, Guid DesignId);
public sealed record CollectionRow(Guid Id, Guid DesignId);
public sealed record VariableRow(Guid Id, Guid CollectionId);
public sealed record ComponentRow(Guid Id, Guid DesignId);
public sealed record InteractionRow(Guid Id, Guid DesignId);
public sealed record GuideRow(Guid Id, Guid PageId);
public sealed record ExportRow(Guid Id, Guid LayerId);

/// <summary>
/// Cascade deletion of a design and everything associated with it, leaving no
/// orphaned records. Mirrors the atomic delete the persistence layer performs.
/// (figma-grade-canvas Requirement 25.5)
/// </summary>
public static class DesignDeletion
{
    /// <summary>
    /// Remove the design and all records transitively associated with it (pages,
    /// layers, styles, variable collections and their variables, components,
    /// interactions, guides, and export settings), returning a new store.
    /// </summary>
    public static DesignStore DeleteDesign(DesignStore store, Guid designId)
    {
        var deletedPageIds = store.Pages.Where(p => p.DesignId == designId).Select(p => p.Id).ToHashSet();
        var deletedLayerIds = store.Layers.Where(l => deletedPageIds.Contains(l.PageId)).Select(l => l.Id).ToHashSet();
        var deletedCollectionIds = store.Collections.Where(c => c.DesignId == designId).Select(c => c.Id).ToHashSet();

        return new DesignStore
        {
            Pages = store.Pages.Where(p => p.DesignId != designId).ToList(),
            Layers = store.Layers.Where(l => !deletedPageIds.Contains(l.PageId)).ToList(),
            Styles = store.Styles.Where(s => s.DesignId != designId).ToList(),
            Collections = store.Collections.Where(c => c.DesignId != designId).ToList(),
            Variables = store.Variables.Where(v => !deletedCollectionIds.Contains(v.CollectionId)).ToList(),
            Components = store.Components.Where(c => c.DesignId != designId).ToList(),
            Interactions = store.Interactions.Where(i => i.DesignId != designId).ToList(),
            Guides = store.Guides.Where(g => !deletedPageIds.Contains(g.PageId)).ToList(),
            ExportSettings = store.ExportSettings.Where(e => !deletedLayerIds.Contains(e.LayerId)).ToList(),
        };
    }
}
