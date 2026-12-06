using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the shipped React inspector artifact. The tool is routed by its stable
/// manifest id and must expose scoped, accessible property cards and GameEvent
/// bindings in the generated bundle.
/// </summary>
public class InspectorBundleTests
{
    private static readonly string[] ScopedSelectors =
    {
        ".inspector-tool",
        ".inspector-cards",
        ".inspector-gameobject-card",
        ".inspector-card",
        ".inspector-card-header",
        ".inspector-card-remove",
        ".inspector-gameevent",
        ".inspector-gameevent .gameevent-field",
        ".inspector-gameevent .gameevent-value",
    };

    private static readonly string[] ClassTokens =
    {
        "inspector-tool",
        "inspector-card",
        "inspector-gameobject-card",
        "inspector-gameevent",
        "gameevent-field",
        "gameevent-value",
    };

    private static readonly string[] CommandIds =
    {
        "component.add",
        "component.remove",
        "component.types.list",
        "property.describe",
        "property.get",
        "property.set",
        "hierarchy.refresh",
    };

    private static readonly string[] ComponentActionTokens =
    {
        "inspector-actions",
        "inspector-add",
        "inspector-card-remove",
        "inspector-component-menu",
        "Add Component",
        "Already Attached",
    };

    private static readonly string[] GameEventLabels =
    {
        "Target Object",
        "Target Component",
        "Target Method",
    };

    [Fact]
    public void ShippedBundleContainsScopedInspectorSelectors()
    {
        var bundle = ReadGeneratedBundle();

        foreach (var selector in ScopedSelectors)
        {
            Assert.Contains(selector, bundle, StringComparison.Ordinal);
        }

        foreach (var token in ClassTokens)
        {
            Assert.Contains(token, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersScopedGameObjectEntityCard()
    {
        var bundle = ReadGeneratedBundle();
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "InspectorTool.jsx"));

        Assert.Contains(".inspector-gameobject-card", bundle, StringComparison.Ordinal);
        Assert.Contains("GameObject properties for", bundle, StringComparison.Ordinal);
        Assert.Contains("GAMEOBJECT", bundle, StringComparison.Ordinal);

        Assert.Contains("inspector-gameobject-card", source, StringComparison.Ordinal);
        Assert.Contains("selectedEntity", source, StringComparison.Ordinal);
        Assert.Contains("isActive", source, StringComparison.Ordinal);
        Assert.Contains("entity.id", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsAttributeDrivenInspectorWidgets()
    {
        var bundle = ReadGeneratedBundle();
        var source = ReadInspectorSource();
        var tokens = new[]
        {
            "inspector-slider",
            "inspector-foldout",
            "inspector-helpbox",
            "inspector-enumbuttons",
            "inspector-flags",
            "inspector-toggle-button",
            "inspector-angle",
            "inspector-vector-labels",
            "inspector-unit",
            "inspector-entityref",
            "inspector-divider",
        };

        foreach (var token in tokens)
        {
            Assert.Contains(token, bundle, StringComparison.Ordinal);
            Assert.Contains(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InspectorSourceLoadsSchemaDrivenGameObjectEntityCard()
    {
        var source = ReadInspectorSource();

        Assert.Contains("Engine.Core.ECS.GameObject", source, StringComparison.Ordinal);
        Assert.Contains("entityCard", source, StringComparison.Ordinal);
        Assert.Contains("componentTypeName: GAMEOBJECT_TYPE_NAME", source, StringComparison.Ordinal);
        Assert.Contains("renderFieldBlocks", source, StringComparison.Ordinal);
        Assert.Contains("field.name !== 'Name'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleRoutesInspectorManifestIdAndUsesPublicCommands()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        Assert.Contains("inspector:", bundle, StringComparison.Ordinal);
        Assert.Contains("SelectionChanged", bundle, StringComparison.Ordinal);
        foreach (var commandId in CommandIds)
        {
            Assert.Contains($"\"{commandId}\"", bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ShippedBundleRendersAccessibleNestedGameEventFields()
    {
        var bundle = ReadGeneratedBundle();

        Assert.Contains("aria-label", bundle, StringComparison.Ordinal);
        Assert.Contains("role", bundle, StringComparison.Ordinal);
        foreach (var label in GameEventLabels)
        {
            Assert.Contains(label, bundle, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ToolHostRoutesStableInspectorIdToInspectorBody()
    {
        var source = File.ReadAllText(Path.Combine(RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "ToolHost.jsx"));

        Assert.Contains("import InspectorTool from './InspectorTool.jsx'", source, StringComparison.Ordinal);
        Assert.Contains("inspector: InspectorTool", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorBundleDeclaresReactViewConfig()
    {
        var viewsPath = Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "tools",
            "builtins",
            "inspector",
            "views.json");

        Assert.True(File.Exists(viewsPath), $"Missing inspector view config: {viewsPath}");
        var views = File.ReadAllText(viewsPath);
        Assert.Contains("\"kind\"", views, StringComparison.Ordinal);
        Assert.Contains("\"source\"", views, StringComparison.Ordinal);
        Assert.Contains("\"refreshOn\"", views, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleScrollsInspectorCardsIndependently()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "styles.css"));
        var bundle = ReadGeneratedBundle();

        var cardsRule = FindCssRule(source, ".inspector-cards");
        var toolRule = FindCssRule(source, ".inspector-tool");
        Assert.Contains("overflow-y: auto", cardsRule, StringComparison.Ordinal);
        Assert.Contains("min-height: 0", cardsRule, StringComparison.Ordinal);
        Assert.Contains("min-height: 0", toolRule, StringComparison.Ordinal);
        // Vite's CSS minifier may collapse the paired axis declarations into the
        // equivalent shorthand `overflow: hidden auto`.
        Assert.True(
            bundle.Contains("overflow-y:auto", StringComparison.Ordinal) ||
            bundle.Contains("overflow:hidden auto", StringComparison.Ordinal),
            "Generated bundle did not preserve inspector card vertical scrolling.");
        Assert.Contains("min-height:0", bundle, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorSourceUsesPerCardRemoveCommand()
    {
        var source = ReadInspectorSource();
        var normalized = NormalizeQuotes(source);

        Assert.DoesNotContain("inspector-remove", source, StringComparison.Ordinal);
        Assert.DoesNotContain("aria-label=\"Remove Component\"", normalized, StringComparison.Ordinal);
        Assert.Contains("inspector-card-remove", source, StringComparison.Ordinal);
        Assert.Contains("Remove ${shortTypeName(card.typeName)}", source, StringComparison.Ordinal);
        Assert.Contains("component.remove", source, StringComparison.Ordinal);
        Assert.Contains("TransformComponent", source, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorSourceDraftsTextAndNumberFieldsUntilEnterOrBlur()
    {
        var source = InspectorFieldSource();
        var textInput = FindTextInputBlock(source);

        Assert.Contains("const [draft, setDraft] = useState(rawValue)", source, StringComparison.Ordinal);
        Assert.Contains("const commitDraft =", source, StringComparison.Ordinal);
        Assert.Contains("value={draft}", textInput, StringComparison.Ordinal);
        Assert.Contains("onChange={(event) => setDraft(event.target.value)}", textInput, StringComparison.Ordinal);
        Assert.Contains("onBlur={commitDraft}", textInput, StringComparison.Ordinal);
        Assert.Contains("event.key !== 'Enter'", textInput, StringComparison.Ordinal);
        Assert.DoesNotContain("onChange={(event) => commit(event.target.value)}", textInput, StringComparison.Ordinal);
    }

    [Fact]
    public void InspectorSourceEditsGameObjectNameThroughEntityRename()
    {
        var source = ReadInspectorSource();
        var nameInput = FindGameObjectNameBlock(source);

        Assert.Contains("entity.rename", source, StringComparison.Ordinal);
        Assert.Contains("aria-label=\"GameObject Name\"", NormalizeQuotes(nameInput), StringComparison.Ordinal);
        Assert.DoesNotContain("readOnly", nameInput, StringComparison.Ordinal);
        Assert.DoesNotContain("disabled", nameInput, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleRendersInspectorComponentActions()
    {
        var bundle = ReadGeneratedBundle();
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "InspectorTool.jsx"));

        foreach (var token in ComponentActionTokens)
        {
            Assert.Contains(token, bundle, StringComparison.Ordinal);
            Assert.Contains(token, source, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void InspectorSourceUsesComponentCommandsForAddRemoveAndTypeList()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "InspectorTool.jsx"));

        Assert.Contains("component.types.list", source, StringComparison.Ordinal);
        Assert.Contains("component.add", source, StringComparison.Ordinal);
        Assert.Contains("component.remove", source, StringComparison.Ordinal);
        Assert.Contains("componentTypeNames", source, StringComparison.Ordinal);
        Assert.Contains("TransformComponent", source, StringComparison.Ordinal);
    }

    private static string ReadInspectorSource()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot,
            "Engine.Frontend",
            "frontend",
            "src",
            "components",
            "InspectorTool.jsx"));

    private static string InspectorFieldSource()
    {
        var source = ReadInspectorSource();
        var start = source.IndexOf("function InspectorField(", StringComparison.Ordinal);
        var end = source.IndexOf("export default function InspectorTool(", StringComparison.Ordinal);
        Assert.True(start >= 0 && end > start, "InspectorField source block not found.");
        return source.Substring(start, end - start);
    }

    private static string FindTextInputBlock(string fieldSource)
    {
        const string Marker = "type={field.kind === 'number' ? 'number' : 'text'}";
        var start = fieldSource.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "Inspector text input block not found.");
        var end = fieldSource.IndexOf("\n  );", start, StringComparison.Ordinal);
        Assert.True(end > start, "Inspector text input block is not closed.");
        return fieldSource.Substring(start, end - start);
    }

    private static string FindGameObjectNameBlock(string source)
    {
        const string Marker = "aria-label=\"GameObject Name\"";
        var start = source.IndexOf(Marker, StringComparison.Ordinal);
        Assert.True(start >= 0, "GameObject name input not found.");
        var end = source.IndexOf("<div className=\"inspector-gameobject-id-row\">", start + Marker.Length, StringComparison.Ordinal);
        Assert.True(end > start, "GameObject name block is not closed.");
        return source.Substring(start, end - start);
    }

    private static string FindCssRule(string css, string selector)
    {
        var index = css.IndexOf(selector + " {", StringComparison.Ordinal);
        Assert.True(index >= 0, $"Missing CSS rule for {selector}.");
        var end = css.IndexOf('}', index);
        Assert.True(end > index, $"Unclosed CSS rule for {selector}.");
        return css.Substring(index, end - index);
    }

    private static string ReadGeneratedBundle()
        => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "wwwroot", "index.html"));

    private static string NormalizeQuotes(string value)
        => value.Replace('`', '"').Replace('\'', '"');

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
