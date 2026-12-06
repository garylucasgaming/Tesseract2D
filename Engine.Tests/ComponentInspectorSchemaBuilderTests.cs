using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;
using System;
using System.Linq;
using System.Text.Json;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

public class ComponentInspectorSchemaBuilderTests
{
    [RequireComponent(typeof(SchemaDependencyComponent))]
    private sealed class SchemaSampleComponent : GameComponent
    {
        [Header("Movement")]
        [Range(0f, 10f, 0.5f)]
        [Unit("m/s")]
        [Precision(2)]
        public float Speed;

        [FoldoutGroup("Advanced", false)]
        [Min(0d)]
        [Step(0.1d)]
        public double Threshold;

        [TextArea(4, 12)]
        public string Description = "";

        [ToggleButton]
        public bool IsPinned;

        [ShowIf(nameof(IsPinned))]
        [ShowIf(nameof(Tag), "boss")]
        public int ConditionalCount;

        [HideIf(nameof(IsPinned), false)]
        public string HiddenHint = "";

        [HideInInspector]
        public int Secret;

        [ReadOnly]
        public long Stamp;

        [ReadOnly(true)]
        public double PlayValue;

        [Space(12f)]
        [HelpBox("Legacy value", HelpSeverity.Warning)]
        [HelpBox("Broken", HelpSeverity.Error, Order = 1)]
        public float Legacy;

        [FilePath(".png,.jpg")]
        public string TexturePath = "";

        [VectorLabels("Min", "Max")]
        [MinMaxSlider(0f, 100f)]
        public Vector2 Band;

        [ColorPicker(true, false)]
        public Color Tint = Color.White;

        [EntityRef(typeof(TransformComponent))]
        public GameObject? Target;

        [TagPicker]
        public string Tag = "";

        public int PlainCount;

        public bool PlainFlag;
    }

    private sealed class SchemaDependencyComponent : GameComponent
    {
    }

    private static FieldSchema Field(Type componentType, string name)
    {
        var schema = ComponentInspectorSchemaBuilder.Build(componentType);
        return schema.Fields.Single(field => field.Name == name);
    }

    [Fact]
    public void BuildRejectsNonComponentTypes()
    {
        Assert.Throws<ArgumentException>(() => ComponentInspectorSchemaBuilder.Build(typeof(string)));
        Assert.Throws<ArgumentException>(() => ComponentInspectorSchemaBuilder.Build(typeof(DataComponent)));
    }

    [Fact]
    public void BuildProducesEntityCardSchemaForGameObject()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(GameObject));

        Assert.Equal(typeof(GameObject).FullName, schema.TypeName);
        Assert.Contains(schema.Fields, field => field.Name == nameof(GameObject.Name));
        Assert.Contains(schema.Fields, field => field.Name == nameof(GameObject.isActive));
        Assert.Contains(schema.Fields, field => field.Name == nameof(GameObject.tags));
        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(GameObject.Id));
        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(GameObject.ParentId));
        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(GameObject.Parent));
        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(GameObject.Components));
        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(GameObject.ContextScene));
        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(GameObject.Children));
    }

    [Fact]
    public void BuildMapsGameObjectWidgetsAndLayout()
    {
        Assert.Equal("Entity", Field(typeof(GameObject), nameof(GameObject.Name)).Layout?.Header);
        Assert.Equal(
            InspectorWidgets.ToggleButton,
            Field(typeof(GameObject), nameof(GameObject.isActive)).Widget);
        Assert.True(Field(typeof(GameObject), nameof(GameObject.IsRuntimeCreated)).Layout?.ReadOnly);
    }

    [Fact]
    public void BuildMapsRangeToSliderWithConstraints()
    {
        var speed = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Speed));

        Assert.Equal(InspectorWidgets.Slider, speed.Widget);
        Assert.Equal("System.Single", speed.TypeName);
        Assert.Equal("Speed", speed.DisplayName);
        Assert.NotNull(speed.Constraints);
        Assert.Equal(0d, speed.Constraints!.Min);
        Assert.Equal(10d, speed.Constraints!.Max);
        Assert.Equal(0.5d, speed.Constraints!.Step);
        Assert.Equal("m/s", speed.Constraints!.Unit);
        Assert.Equal(2, speed.Constraints!.Precision);
        Assert.Equal("Movement", speed.Layout?.Header);
    }

    [Fact]
    public void BuildMergesValidationAttributesWithoutForcingSlider()
    {
        var threshold = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Threshold));

        Assert.Equal(InspectorWidgets.Number, threshold.Widget);
        Assert.NotNull(threshold.Constraints);
        Assert.Equal(0d, threshold.Constraints!.Min);
        Assert.Null(threshold.Constraints!.Max);
        Assert.Equal(0.1d, threshold.Constraints!.Step);
        Assert.Equal("Advanced", threshold.Layout?.Group);
        Assert.False(threshold.Layout?.GroupExpanded);
    }

    [Fact]
    public void BuildDefaultsWidgetFromMemberType()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(SchemaSampleComponent));

        Assert.Equal(
            InspectorWidgets.Checkbox,
            schema.Fields.Single(field => field.Name == nameof(SchemaSampleComponent.PlainFlag)).Widget);
        Assert.Equal(
            InspectorWidgets.Number,
            schema.Fields.Single(field => field.Name == nameof(SchemaSampleComponent.PlainCount)).Widget);
        Assert.Equal(
            InspectorWidgets.TextArea,
            Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Description)).Widget);
        Assert.Equal(
            InspectorWidgets.ToggleButton,
            Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.IsPinned)).Widget);
    }

    [Fact]
    public void BuildCollectsStackedDecoratorsInOrder()
    {
        var legacy = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Legacy));

        Assert.Equal(12f, legacy.Layout?.Space);
        Assert.NotNull(legacy.Layout?.HelpBoxes);
        Assert.Equal(2, legacy.Layout!.HelpBoxes!.Count);
        Assert.Equal("Legacy value", legacy.Layout.HelpBoxes[0].Message);
        Assert.Equal("warning", legacy.Layout.HelpBoxes[0].Severity);
        Assert.Equal("Broken", legacy.Layout.HelpBoxes[1].Message);
        Assert.Equal("error", legacy.Layout.HelpBoxes[1].Severity);
    }

    [Fact]
    public void BuildCapturesVisibilityConditions()
    {
        var conditional = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.ConditionalCount));
        var hidden = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.HiddenHint));

        Assert.NotNull(conditional.ShowIf);
        Assert.Equal(2, conditional.ShowIf!.Count);
        Assert.Equal(nameof(SchemaSampleComponent.IsPinned), conditional.ShowIf[0].MemberName);
        Assert.Null(conditional.ShowIf[0].ExpectedValue);
        Assert.Equal(nameof(SchemaSampleComponent.Tag), conditional.ShowIf[1].MemberName);
        Assert.Equal("boss", conditional.ShowIf[1].ExpectedValue);

        Assert.NotNull(hidden.HideIf);
        Assert.Equal(nameof(SchemaSampleComponent.IsPinned), hidden.HideIf![0].MemberName);
        Assert.Equal("false", hidden.HideIf![0].ExpectedValue);
    }

    [Fact]
    public void BuildExcludesHiddenMembers()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(SchemaSampleComponent));

        Assert.DoesNotContain(schema.Fields, field => field.Name == nameof(SchemaSampleComponent.Secret));
        Assert.DoesNotContain(schema.Fields, field => field.Name == "gameObject");
        Assert.DoesNotContain(schema.Fields, field => field.Name == "isEnabled");
    }

    [Fact]
    public void BuildSeparatesAlwaysAndPlayModeReadOnly()
    {
        var stamp = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Stamp));
        var playValue = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.PlayValue));

        Assert.True(stamp.Layout?.ReadOnly);
        Assert.Null(stamp.Layout?.ReadOnlyInPlayMode);
        Assert.True(playValue.Layout?.ReadOnlyInPlayMode);
        Assert.Null(playValue.Layout?.ReadOnly);
    }

    [Fact]
    public void BuildSerializesWidgetOptions()
    {
        var band = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Band));
        var tint = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.Tint));
        var path = Field(typeof(SchemaSampleComponent), nameof(SchemaSampleComponent.TexturePath));

        Assert.Equal(InspectorWidgets.MinMaxSlider, band.Widget);
        Assert.Equal(0d, band.WidgetOptions!["min"].GetDouble());
        Assert.Equal(100d, band.WidgetOptions!["max"].GetDouble());
        Assert.Equal("Min", band.WidgetOptions!["labels"].EnumerateArray().First().GetString());

        Assert.Equal(InspectorWidgets.ColorPicker, tint.Widget);
        Assert.True(tint.WidgetOptions!["hdr"].GetBoolean());
        Assert.False(tint.WidgetOptions!["alpha"].GetBoolean());

        Assert.Equal(InspectorWidgets.FilePath, path.Widget);
        Assert.Equal(".png,.jpg", path.WidgetOptions!["filter"].GetString());
        Assert.True(path.WidgetOptions!["relativeToProject"].GetBoolean());
    }

    [Fact]
    public void BuildCapturesReferenceFiltersAndRequiredComponents()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(SchemaSampleComponent));
        var target = schema.Fields.Single(field => field.Name == nameof(SchemaSampleComponent.Target));

        Assert.Equal(InspectorWidgets.EntityRef, target.Widget);
        Assert.NotNull(target.References);
        Assert.Equal(typeof(TransformComponent).FullName, target.References!.EntityComponentType);

        Assert.Contains(
            typeof(SchemaDependencyComponent).FullName!,
            schema.RequiredComponents);
    }

    [Fact]
    public void GetSchemaCachesByType()
    {
        ComponentInspectorSchemaBuilder.ClearCache();

        var first = ComponentInspectorSchemaBuilder.GetSchema(typeof(SchemaSampleComponent));
        var second = ComponentInspectorSchemaBuilder.GetSchema(typeof(SchemaSampleComponent));

        Assert.Same(first, second);

        var built = ComponentInspectorSchemaBuilder.Build(typeof(SchemaSampleComponent));
        Assert.NotSame(first, built);
        Assert.Equal(first.TypeName, built.TypeName);
        Assert.Equal(first.Fields.Count, built.Fields.Count);
    }

    [Fact]
    public void SchemaRoundTripsThroughJson()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(SchemaSampleComponent));

        var json = JsonSerializer.Serialize(schema);
        var restored = JsonSerializer.Deserialize<ComponentSchema>(json);

        Assert.NotNull(restored);
        Assert.Equal(schema.TypeName, restored!.TypeName);
        Assert.Equal(schema.Namespace, restored.Namespace);
        Assert.Equal(schema.Fields.Count, restored.Fields.Count);

        var speed = restored.Fields.Single(field => field.Name == nameof(SchemaSampleComponent.Speed));
        Assert.Equal(InspectorWidgets.Slider, speed.Widget);
        Assert.Equal(0.5d, speed.Constraints!.Step);
        Assert.Equal(2, speed.Constraints!.Precision);
        Assert.Equal("Movement", speed.Layout?.Header);

        var conditional = restored.Fields.Single(field => field.Name == nameof(SchemaSampleComponent.ConditionalCount));
        Assert.Equal("boss", conditional.ShowIf![1].ExpectedValue);
    }
}
