# 16 — Inspector Attributes

**Status:** `Working` (attribute set, `ComponentSchema` DTOs, `ComponentInspectorSchemaBuilder` with per-type cache, unit-tested).

## 1. Overview

- **Location:** `Engine/ECS/Attributes/` (namespace `Engine.Core.ECS.Attributes`) — data-only, immutable markers; no editor dependency from `Engine.Core`.
- **Usage:** Annotate public fields/properties on any `GameComponent` with `[Slider]`-style attributes; the inspector schema generator reads them via reflection.
- **Generator:** `ComponentInspectorSchemaBuilder` (`Engine/ECS/Attributes/ComponentInspectorSchemaBuilder.cs`) reflects a component type into a serializable `ComponentSchema` (System.Text.Json). `GetSchema(Type)` caches one schema per type; `Build(Type)` bypasses the cache; `ClearCache()` exists for hot reload.
- **Fallback:** Members without widget attributes get a type-derived widget (`number`, `text`, `checkbox`, `dropdown`, `vector2`, `collection`, …). Widget ids are constants in `InspectorWidgets` (`ComponentSchema.cs`).
- **Tests:** `Engine.Tests/ComponentInspectorSchemaBuilderTests.cs` — sample component with ~15 attributes across all categories.

## 2. Field & Value Widgets

| Attribute | Purpose |
|---|---|
| `[Range(min, max, step = 0)]` | Horizontal slider + numeric input. |
| `[MinMaxSlider(min, max)]` | Dual-thumb range slider for 2-component vectors/range structs. |
| `[Radial(min = 0, max = 360, step = 1)]` | Rotary dial widget. |
| `[Angle(radians = false)]` | Directional/angle wheel widget. |
| `[ColorPicker(hdr = false, alpha = true)]` | Color swatch and picker. |
| `[Curve]` | Evaluable animation curve editor. |
| `[Gradient]` | Color ramp editor. |
| `[ToggleButton]` | Renders a `bool` as a toggle pill/button instead of a checkbox. |
| `[EnumButtons]` | Renders an `enum` as a segmented button group instead of a dropdown. |
| `[FlagsMask]` | Multi-select bitmask checklist for `[Flags]` enums. |
| `[TextArea(minLines = 3, maxLines = 10)]` | Multi-line text input. |
| `[FilePath(filter = "", relativeToProject = true)]` | File browser picker with extension filtering. |
| `[VectorLabels("Min", "Max")]` | Custom axis labels for vectors (merges into whichever widget wins). |
| `[InlineStruct]` | Expands nested structs inline instead of a collapsed sub-object. |

## 3. Validation, Clamping & Formatting

| Attribute | Purpose |
|---|---|
| `[Min(value)]` | Enforces a numeric lower bound without forcing a slider. |
| `[Max(value)]` | Enforces a numeric upper bound without forcing a slider. |
| `[Clamp(min, max)]` | Enforces an inclusive numeric range (clamped, not a slider). |
| `[Step(increment)]` | Snap increment for numeric drag/nudge inputs. |
| `[Unit("m/s")]` | Trailing unit badge on the value display. |
| `[Precision(places)]` | Display decimal formatting in the inspector. |

## 4. Layout, Grouping & Visibility

| Attribute | Purpose |
|---|---|
| `[Header("Title")]` | Section header above the member (`AllowMultiple`, `Order`). |
| `[Space(pixels = 8)]` | Vertical spacing gap; stacked gaps are summed (`AllowMultiple`, `Order`). |
| `[HelpBox("msg", HelpSeverity.Info)]` | Inline info/warning/error callout; stacks in `Order` (`AllowMultiple`). |
| `[FoldoutGroup("Name", defaultExpanded = true)]` | Collapsible section grouping members by name. |
| `[TabGroup("Name")]` | Tabbed container grouping members by tab name. |
| `[ReadOnly(runtimeOnly = false)]` | Disables editing always, or only during play mode. |
| `[HideInInspector]` | Excludes the member from the inspector UI entirely. |
| `[ShowIf(member, expectedValue = null)]` | Shows the member only while a sibling member/method matches; stacks as AND (`AllowMultiple`). |
| `[HideIf(member, expectedValue = null)]` | Hides the member while a sibling member/method matches; stacks as OR (`AllowMultiple`). |
| `[OnValueChanged("Callback")]` | Invokes a parameterless editor callback when the value changes. |

## 5. ECS & Asset References

| Attribute | Purpose |
|---|---|
| `[EntityRef(requiredComponent = null)]` | Entity picker/drop target, optionally filtered by a required component type. |
| `[AssetRef(typeof(AssetType))]` | Asset browser/picker constrained to one asset type. |
| `[TagPicker]` | Dropdown selector for engine tags. |
| `[LayerPicker]` | Dropdown selector for collision/render layers. |
| `[DisableMultiEdit]` | Locks the member when multiple entities are selected. |
| `[RequireComponent(typeof(Dep))]` | Component-level (class) dependency declaration, surfaced by the entity inspector. |

## 6. Schema Output

`ComponentSchema` → `TypeName`, `DisplayName`, `Namespace`, `RequiredComponents`, `Fields`. Each `FieldSchema` carries `Name`, `DisplayName`, `TypeName`, `Widget`, `Constraints` (`min`/`max`/`step`/`precision`/`unit`), `Layout` (`header`/`group`/`tab`/`space`/`helpBoxes`/`readOnly`/`readOnlyInPlayMode`/`disableMultiEdit`), `ShowIf`/`HideIf` conditions, `WidgetOptions` (e.g. slider bounds, color `hdr`/`alpha`, file `filter`, vector `labels`), `OnValueChanged`, and `References` (`entityRef`/`assetRef` filters). Skipped members: `gameObject`/`Parent`, `[Browsable(false)]`, `[HideInInspector]`, `[Ignore]`, `[DatabaseIgnore]`.

## See also

[00-status-and-scope.md](00-status-and-scope.md) · [02-ecs.md](02-ecs.md) · [archive/07-editor-internals.md](archive/07-editor-internals.md)
