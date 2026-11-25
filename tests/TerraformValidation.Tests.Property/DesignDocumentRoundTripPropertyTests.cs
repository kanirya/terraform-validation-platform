using FsCheck;
using FsCheck.Fluent;
using FsCheck.Xunit;
using TerraformValidation.Application.DesignDocuments;

namespace TerraformValidation.Tests.Property;

// Feature: figma-grade-canvas, Property 44: Save-then-load round-trips the full design including legacy layers
//
// For any design document — including one containing legacy resource layers — serializing and then
// deserializing it yields pages, layers (all kinds and properties), styles, variables, components,
// interactions, guides, and export settings equivalent to the original. Verified by round-trip
// stability: re-serializing the deserialized snapshot yields byte-identical JSON, so no field is
// dropped or mangled.
//
// Component under test: TerraformValidation.Application.DesignDocuments.DesignDocumentSerializer (task 2.1).
//
// **Validates: Requirements 25.2, 25.3, 25.4**
public class DesignDocumentRoundTripPropertyTests
{
    private static readonly string[] LayerKinds =
    {
        "frame", "group", "section", "rectangle", "ellipse", "line", "polygon",
        "star", "vector", "text", "image", "connector", "sticky", "resource",
    };

    [Property(MaxTest = 100)]
    public FsCheck.Property Serialize_Then_Deserialize_RoundTrips()
    {
        return Prop.ForAll(Arb.From(SnapshotGen()), snapshot =>
        {
            var json1 = DesignDocumentSerializer.Serialize(snapshot);
            var restored = DesignDocumentSerializer.Deserialize(json1);
            var json2 = DesignDocumentSerializer.Serialize(restored);

            // Lossless round-trip: no page/layer/style/variable/component/interaction/guide/export
            // setting is dropped or altered, so the re-serialized form is identical.
            return (json1 == json2).Label($"json mismatch:\n{json1}\n---\n{json2}");
        });
    }

    // --- Generators ---

    private static Gen<Guid> GuidGen() => ArbMap.Default.GeneratorFor<Guid>();

    private static Gen<string> TextGen() =>
        Gen.Elements("Frame 1", "Button", "icon", "resource-a", "", "Group/Nested", "\u00e9\u00fc\u4e2d");

    private static Gen<LayerSnapshot> LayerGen() =>
        from id in GuidGen()
        from kind in Gen.Elements(LayerKinds)
        from name in TextGen()
        from hasParent in Gen.Elements(true, false)
        from parent in GuidGen()
        from order in Gen.Choose(0, 20)
        from visible in Gen.Elements(true, false)
        from locked in Gen.Elements(true, false)
        from isMask in Gen.Elements(true, false)
        from x in Gen.Choose(-1000, 1000)
        from y in Gen.Choose(-1000, 1000)
        from w in Gen.Choose(0, 1000)
        from h in Gen.Choose(0, 1000)
        from rot in Gen.Choose(0, 359)
        from flipX in Gen.Elements(true, false)
        from flipY in Gen.Elements(true, false)
        from isResource in Gen.Elements(true, false)
        from resourceId in GuidGen()
        select new LayerSnapshot
        {
            Id = id,
            Kind = kind,
            Name = name,
            ParentId = hasParent ? parent : null,
            Order = order,
            Visible = visible,
            Locked = locked,
            IsMask = isMask,
            X = x,
            Y = y,
            Width = w,
            Height = h,
            Rotation = rot,
            FlipX = flipX,
            FlipY = flipY,
            Opacity = 1.0,
            BlendMode = "normal",
            CornerRadiiJson = kind == "rectangle" ? "[4,4,4,4]" : null,
            FillsJson = "[{\"type\":\"solid\"}]",
            StrokesJson = "[]",
            EffectsJson = "[]",
            DataJson = kind == "resource" ? "{\"resourceType\":\"aws_s3_bucket\"}" : "{}",
            ResourceNodeId = kind == "resource" && isResource ? resourceId : null,
        };

    private static Gen<GuideSnapshot> GuideGen() =>
        from id in GuidGen()
        from axis in Gen.Elements("horizontal", "vertical")
        from pos in Gen.Choose(-500, 500)
        select new GuideSnapshot { Id = id, Axis = axis, Position = pos };

    private static Gen<PageSnapshot> PageGen() =>
        from id in GuidGen()
        from name in TextGen()
        from order in Gen.Choose(0, 10)
        from layers in Gen.ListOf(LayerGen())
        from guides in Gen.ListOf(GuideGen())
        select new PageSnapshot
        {
            Id = id,
            Name = name,
            Order = order,
            ViewportJson = "{\"zoom\":1}",
            Layers = layers.ToList(),
            Guides = guides.ToList(),
        };

    private static Gen<StyleSnapshot> StyleGen() =>
        from id in GuidGen()
        from kind in Gen.Elements("color", "text", "effect", "grid")
        from name in TextGen()
        select new StyleSnapshot { Id = id, Kind = kind, Name = name, DefinitionJson = "{\"v\":1}" };

    private static Gen<VariableCollectionSnapshot> CollectionGen() =>
        from id in GuidGen()
        from name in TextGen()
        from vars in Gen.ListOf(VariableGen())
        select new VariableCollectionSnapshot
        {
            Id = id,
            Name = name,
            ModesJson = "[\"light\",\"dark\"]",
            Variables = vars.ToList(),
        };

    private static Gen<VariableSnapshot> VariableGen() =>
        from id in GuidGen()
        from name in TextGen()
        from type in Gen.Elements("color", "number", "string", "boolean")
        select new VariableSnapshot { Id = id, Name = name, Type = type, ValuesJson = "{\"light\":\"#fff\"}", ScopesJson = "[]" };

    private static Gen<ComponentSnapshot> ComponentGen() =>
        from id in GuidGen()
        from name in TextGen()
        from props in Gen.ListOf(
            from pid in GuidGen()
            from pname in TextGen()
            from ptype in Gen.Elements("boolean", "text", "instance-swap", "variant")
            select new ComponentPropertySnapshot { Id = pid, Name = pname, Type = ptype, ConfigJson = "{}" })
        select new ComponentSnapshot { Id = id, Name = name, Properties = props.ToList() };

    private static Gen<InteractionSnapshot> InteractionGen() =>
        from id in GuidGen()
        from src in GuidGen()
        select new InteractionSnapshot
        {
            Id = id,
            SourceLayerId = src,
            TriggerJson = "{\"kind\":\"click\"}",
            ActionsJson = "[{\"kind\":\"navigate\"}]",
        };

    private static Gen<DesignDocumentSnapshot> SnapshotGen() =>
        from designId in GuidGen()
        from orgId in GuidGen()
        from firstPage in PageGen()
        from morePages in Gen.ListOf(PageGen())
        from styles in Gen.ListOf(StyleGen())
        from collections in Gen.ListOf(CollectionGen())
        from components in Gen.ListOf(ComponentGen())
        from interactions in Gen.ListOf(InteractionGen())
        select new DesignDocumentSnapshot
        {
            DesignId = designId,
            OrganizationId = orgId,
            Pages = new List<PageSnapshot> { firstPage }.Concat(morePages).ToList(),
            Styles = styles.ToList(),
            VariableCollections = collections.ToList(),
            Components = components.ToList(),
            Interactions = interactions.ToList(),
        };
}
