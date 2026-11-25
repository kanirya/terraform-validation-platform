using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.DesignDocuments;

namespace TerraformValidation.Tests.Property;

// Feature: figma-grade-canvas, Property 45: Design deletion leaves no orphans
//
// For any store with several designs and their associated pages, layers, styles, variable
// collections and variables, components, interactions, guides, and export settings, deleting one
// design removes every record transitively associated with it (directly, or via its pages, layers,
// or collections), while every record belonging to the other designs is left untouched.
//
// Component under test: TerraformValidation.Application.DesignDocuments.DesignDeletion (task 1.2/2.1).
//
// **Validates: Requirements 25.5**
public class DesignDeletionNoOrphansPropertyTests
{
    [Property(MaxTest = 100)]
    public FsCheck.Property DeleteDesign_RemovesAllAssociatedRecords_AndKeepsOthers()
    {
        return Prop.ForAll(Arb.From(ScenarioGen()), scenario =>
        {
            var (store, designIds) = scenario;
            var target = designIds[0];

            // Association maps computed from the ORIGINAL store, used to check for orphans.
            var targetPageIds = store.Pages.Where(p => p.DesignId == target).Select(p => p.Id).ToHashSet();
            var targetLayerIds = store.Layers.Where(l => targetPageIds.Contains(l.PageId)).Select(l => l.Id).ToHashSet();
            var targetCollectionIds = store.Collections.Where(c => c.DesignId == target).Select(c => c.Id).ToHashSet();

            var result = DesignDeletion.DeleteDesign(store, target);

            // (a) No record transitively associated with the deleted design remains.
            var noOrphans =
                result.Pages.All(p => p.DesignId != target) &&
                result.Layers.All(l => !targetPageIds.Contains(l.PageId)) &&
                result.Styles.All(s => s.DesignId != target) &&
                result.Collections.All(c => c.DesignId != target) &&
                result.Variables.All(v => !targetCollectionIds.Contains(v.CollectionId)) &&
                result.Components.All(c => c.DesignId != target) &&
                result.Interactions.All(i => i.DesignId != target) &&
                result.Guides.All(g => !targetPageIds.Contains(g.PageId)) &&
                result.ExportSettings.All(e => !targetLayerIds.Contains(e.LayerId));

            // (b) Every record belonging to other designs is preserved exactly.
            var othersIntact =
                result.Pages.Count == store.Pages.Count(p => p.DesignId != target) &&
                result.Layers.Count == store.Layers.Count(l => !targetPageIds.Contains(l.PageId)) &&
                result.Styles.Count == store.Styles.Count(s => s.DesignId != target) &&
                result.Collections.Count == store.Collections.Count(c => c.DesignId != target) &&
                result.Variables.Count == store.Variables.Count(v => !targetCollectionIds.Contains(v.CollectionId)) &&
                result.Components.Count == store.Components.Count(c => c.DesignId != target) &&
                result.Interactions.Count == store.Interactions.Count(i => i.DesignId != target) &&
                result.Guides.Count == store.Guides.Count(g => !targetPageIds.Contains(g.PageId)) &&
                result.ExportSettings.Count == store.ExportSettings.Count(e => !targetLayerIds.Contains(e.LayerId));

            return (noOrphans && othersIntact)
                .Label($"noOrphans={noOrphans} othersIntact={othersIntact} designs={designIds.Count}");
        });
    }

    // --- Generators ---

    // Build a store of 1..3 designs, each with pages (with layers/guides/exports) and
    // design-level styles/collections(+variables)/components/interactions.
    private static Gen<(DesignStore Store, List<Guid> DesignIds)> ScenarioGen() =>
        from designCount in Gen.Choose(1, 3)
        let designIds = Enumerable.Range(0, designCount).Select(_ => Guid.NewGuid()).ToList()
        from perDesign in Sequence(designIds.Select(DesignPartsGen).ToList())
        select (Combine(perDesign), designIds);

    /// <summary>Turn a list of generators into a generator of a list (FsCheck 3 has no Gen.Sequence).</summary>
    private static Gen<List<T>> Sequence<T>(IReadOnlyList<Gen<T>> gens)
    {
        Gen<List<T>> acc = Gen.Constant(new List<T>());
        foreach (var g in gens)
        {
            var current = g;
            acc = from list in acc
                  from x in current
                  select AppendTo(list, x);
        }
        return acc;
    }

    private static List<T> AppendTo<T>(List<T> list, T x)
    {
        var next = new List<T>(list) { x };
        return next;
    }

    private sealed record DesignParts(
        List<PageRow> Pages,
        List<LayerRow> Layers,
        List<StyleRow> Styles,
        List<CollectionRow> Collections,
        List<VariableRow> Variables,
        List<ComponentRow> Components,
        List<InteractionRow> Interactions,
        List<GuideRow> Guides,
        List<ExportRow> ExportSettings);

    private static Gen<DesignParts> DesignPartsGen(Guid designId) =>
        from pageCount in Gen.Choose(0, 3)
        let pages = Enumerable.Range(0, pageCount).Select(_ => new PageRow(Guid.NewGuid(), designId)).ToList()
        from layersPerPage in Gen.Choose(0, 3)
        let layers = pages.SelectMany(p => Enumerable.Range(0, layersPerPage).Select(_ => new LayerRow(Guid.NewGuid(), p.Id))).ToList()
        from guidesPerPage in Gen.Choose(0, 2)
        let guides = pages.SelectMany(p => Enumerable.Range(0, guidesPerPage).Select(_ => new GuideRow(Guid.NewGuid(), p.Id))).ToList()
        from exportsPerLayer in Gen.Choose(0, 2)
        let exports = layers.SelectMany(l => Enumerable.Range(0, exportsPerLayer).Select(_ => new ExportRow(Guid.NewGuid(), l.Id))).ToList()
        from styleCount in Gen.Choose(0, 3)
        let styles = Enumerable.Range(0, styleCount).Select(_ => new StyleRow(Guid.NewGuid(), designId)).ToList()
        from collectionCount in Gen.Choose(0, 2)
        let collections = Enumerable.Range(0, collectionCount).Select(_ => new CollectionRow(Guid.NewGuid(), designId)).ToList()
        from varsPerCollection in Gen.Choose(0, 3)
        let variables = collections.SelectMany(c => Enumerable.Range(0, varsPerCollection).Select(_ => new VariableRow(Guid.NewGuid(), c.Id))).ToList()
        from componentCount in Gen.Choose(0, 3)
        let components = Enumerable.Range(0, componentCount).Select(_ => new ComponentRow(Guid.NewGuid(), designId)).ToList()
        from interactionCount in Gen.Choose(0, 3)
        let interactions = Enumerable.Range(0, interactionCount).Select(_ => new InteractionRow(Guid.NewGuid(), designId)).ToList()
        select new DesignParts(pages, layers, styles, collections, variables, components, interactions, guides, exports);

    private static DesignStore Combine(IEnumerable<DesignParts> parts)
    {
        var store = new DesignStore();
        foreach (var p in parts)
        {
            store.Pages.AddRange(p.Pages);
            store.Layers.AddRange(p.Layers);
            store.Styles.AddRange(p.Styles);
            store.Collections.AddRange(p.Collections);
            store.Variables.AddRange(p.Variables);
            store.Components.AddRange(p.Components);
            store.Interactions.AddRange(p.Interactions);
            store.Guides.AddRange(p.Guides);
            store.ExportSettings.AddRange(p.ExportSettings);
        }
        return store;
    }
}
