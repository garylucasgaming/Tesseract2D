using System.Text.Json;
using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the Particles tool (T1/T2): its ToolHost body registration, the
/// scene-facing commands it dispatches (shared property.* plus the dedicated
/// particles.bursts.* pair for the List collection), the manifest/README
/// contracts, and the camelCase burst DTO shape on the backend. Source
/// contracts only — React is never mounted.
/// </summary>
public class ParticleBundleTests
{
    [Fact]
    public void ToolHostRegistersTheParticlesBody()
    {
        var host = ReadComponent("ToolHost.jsx");

        Assert.Contains("particles: ParticleTool", host, StringComparison.Ordinal);
        Assert.Contains("import ParticleTool from './ParticleTool.jsx'", host, StringComparison.Ordinal);
    }

    [Fact]
    public void ParticleToolSourceDispatchesTheSceneCommands()
    {
        var source = ReadComponent("ParticleTool.jsx");

        // Selection and shared property editing.
        Assert.Contains("hierarchy.refresh", source, StringComparison.Ordinal);
        Assert.Contains("property.describe", source, StringComparison.Ordinal);
        Assert.Contains("property.get", source, StringComparison.Ordinal);
        Assert.Contains("property.set", source, StringComparison.Ordinal);
        Assert.Contains("'ParticleEmitterComponent'", source, StringComparison.Ordinal);

        // Bursts: collections are not editable via property.set, so the list
        // editor commits through the dedicated particles.bursts.* pair.
        Assert.Contains("particles.bursts.get", source, StringComparison.Ordinal);
        Assert.Contains("particles.bursts.set", source, StringComparison.Ordinal);

        // T3: playback/scrub controls and the read-only viewport capture loop.
        Assert.Contains("particles.playback", source, StringComparison.Ordinal);
        Assert.Contains("particles.scrub", source, StringComparison.Ordinal);
        Assert.Contains("viewport.screenshot", source, StringComparison.Ordinal);

        // T5: starter preset library (list + one-click apply).
        Assert.Contains("particles.preset.list", source, StringComparison.Ordinal);
        Assert.Contains("particles.applyPreset", source, StringComparison.Ordinal);
        Assert.Contains("PresetsSection", source, StringComparison.Ordinal);

        // T4: curve passthrough (summary readout + link-out) and the shader
        // section (effect picker via assets.keys, parameter list through the
        // Inspector's shared section, JuiceFX link-out).
        Assert.Contains("tools.open", source, StringComparison.Ordinal);
        Assert.Contains("'curve-editor'", source, StringComparison.Ordinal);
        Assert.Contains("curve.get", source, StringComparison.Ordinal);
        Assert.Contains("assets.keys", source, StringComparison.Ordinal);
        Assert.Contains("ShaderParametersSection", source, StringComparison.Ordinal);
        Assert.Contains("'ShaderComponent'", source, StringComparison.Ordinal);
        Assert.Contains("'juicefx'", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ParticleToolSourceRendersGroupedFormAndBurstEditor()
    {
        var source = ReadComponent("ParticleTool.jsx");

        Assert.Contains("className=\"panel particles-tool\"", source, StringComparison.Ordinal);
        Assert.Contains("inspector-card", source, StringComparison.Ordinal);
        Assert.Contains("BurstListEditor", source, StringComparison.Ordinal);
        Assert.Contains("aria-pressed", source, StringComparison.Ordinal);
        Assert.Contains("onBlur", source, StringComparison.Ordinal);
        Assert.Contains("has no ParticleEmitterComponent", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ParticleToolSourceRendersPreviewPanelShaderSectionAndCurveReadout()
    {
        var source = ReadComponent("ParticleTool.jsx");

        // T3 preview: throttled capture loop with a default-on toggle, the
        // thumbnail rendered into an <img>, and the playback control row.
        Assert.Contains("EmitterPreviewPanel", source, StringComparison.Ordinal);
        Assert.Contains("PlaybackControls", source, StringComparison.Ordinal);
        Assert.Contains("PREVIEW_INTERVAL_MS", source, StringComparison.Ordinal);
        Assert.Contains("data:image/png;base64,", source, StringComparison.Ordinal);
        Assert.Contains("particles-preview-image", source, StringComparison.Ordinal);

        // T4 shader section: no auto-add hint, effect picker datalist, and the
        // debounced curve summary readout.
        Assert.Contains("ShaderSection", source, StringComparison.Ordinal);
        Assert.Contains("particles-effect-keys", source, StringComparison.Ordinal);
        Assert.Contains("CurveSummary", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ParticlesManifestDeclaresCommandsAndReadmeListsThem()
    {
        var manifest = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "particles", "tool.json"));
        var readme = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "particles", "README.md"));

        foreach (var commandId in new[]
                 {
                     "hierarchy.refresh",
                     "property.describe",
                     "property.get",
                     "property.set",
                     "particles.bursts.get",
                     "particles.bursts.set",
                     "particles.playback",
                     "particles.scrub",
                     "particles.preset.list",
                     "particles.applyPreset",
                     "viewport.screenshot",
                     "assets.keys",
                     "shader.params.describe",
                     "shader.params.get",
                     "shader.params.set",
                     "curve.get",
                     "tools.open",
                     "tools.reload",
                     "command.describe",
                 })
        {
            Assert.Contains($"\"{commandId}\"", manifest, StringComparison.Ordinal);
            Assert.Contains($"`{commandId}`", readme, StringComparison.Ordinal);
        }

        foreach (var editorEvent in new[]
                 {
                     "SelectionChanged",
                     "SceneHierarchyChanged",
                     "PropertyChanged",
                     "CommandFailed",
                 })
        {
            Assert.Contains($"\"{editorEvent}\"", manifest, StringComparison.Ordinal);
            Assert.Contains($"`{editorEvent}`", readme, StringComparison.Ordinal);
        }

        Assert.Contains("\"id\": \"particles\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"category\": \"Content\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"surface\": \"react\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"dock\": \"center\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"menu\": \"Window/Particles\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"defaultVisible\": false", manifest, StringComparison.Ordinal);
        Assert.Contains("\"property:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"property:write\"", manifest, StringComparison.Ordinal);
        Assert.Contains("\"viewport:read\"", manifest, StringComparison.Ordinal);
        Assert.Contains("tool.json", readme, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("copy", readme, StringComparison.OrdinalIgnoreCase);

        // T3 contract phrases the README must carry: preview loop, playback
        // actions, scrub semantics, and the playing-rejection behavior.
        Assert.Contains("viewport.screenshot", readme, StringComparison.Ordinal);
        Assert.Contains("`play | pause | resume | stop | restart | status`", readme, StringComparison.Ordinal);
        Assert.Contains("not resimulated", readme, StringComparison.Ordinal);
        Assert.Contains("RequiresEditorMode", readme, StringComparison.Ordinal);
    }

    [Fact]
    public void BurstCommandsUseACamelCaseTypedListDto()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Particles", "ParticleCommands.cs"));

        // camelCase DTO records only — no engine types cross the bridge.
        Assert.Contains(
            "public sealed record ParticleBurstDto(double Time, int Count)",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "public sealed record ParticleBurstsDto(",
            source,
            StringComparison.Ordinal);
        Assert.Contains("JsonNamingPolicy.CamelCase", source, StringComparison.Ordinal);

        // set mutates the scene and emits PropertyChanged exactly like property.set.
        Assert.Contains("EditorEventTypes.PropertyChanged", source, StringComparison.Ordinal);
        Assert.Contains("mutatesScene: true", source, StringComparison.Ordinal);
        Assert.Contains("mutatesScene: false", source, StringComparison.Ordinal);

        // Validation contract: sane caps and ordering.
        Assert.Contains("public const int MaxBursts = 64", source, StringComparison.Ordinal);
        Assert.Contains("component.Bursts = validated", source, StringComparison.Ordinal);
        Assert.Contains("Sort(", source, StringComparison.Ordinal);
    }

    [Fact]
    public void HostRegistersTheParticleCommandsWithOneLine()
    {
        var host = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "Host", "EditorBackendHost.cs"));

        Assert.Contains("ParticleCommands.Register(Catalog, new ParticleBurstService(SceneSession))", host, StringComparison.Ordinal);
        Assert.Contains("ParticlePlaybackCommands.Register(Catalog, new ParticlePlaybackService(SceneSession))", host, StringComparison.Ordinal);
        Assert.Contains("ParticlePresetCommands.Register(Catalog, new ParticlePresetService(", host, StringComparison.Ordinal);
    }

    [Fact]
    public void PresetCommandsUseAMutatingCamelCaseApplyContract()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Particles", "ParticlePresetCommands.cs"));

        // camelCase DTO records only — no engine types cross the bridge.
        Assert.Contains(
            "public sealed record ParticlePresetSummaryDto(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "public sealed record ParticlePresetApplyResultDto(",
            source,
            StringComparison.Ordinal);
        Assert.Contains("JsonNamingPolicy.CamelCase", source, StringComparison.Ordinal);

        // list is read-only; apply mutates the scene (dirty marking + rejection
        // while playing) and fans out PropertyChanged (edited emitter values)
        // plus SceneHierarchyChanged (the component may have just been created).
        Assert.Contains("EditorEventTypes.PropertyChanged", source, StringComparison.Ordinal);
        Assert.Contains("EditorEventTypes.SceneHierarchyChanged", source, StringComparison.Ordinal);
        Assert.Contains("\"property:read\"", source, StringComparison.Ordinal);
        Assert.Contains("\"property:write\"", source, StringComparison.Ordinal);

        // Apply semantics: create-when-absent through the Inspector's add path,
        // else overwrite the editable fields on the live component.
        Assert.Contains("_session.AddComponent(entityId, EmitterComponentType)", source, StringComparison.Ordinal);
        Assert.Contains("component.Bursts = ValidateBursts", source, StringComparison.Ordinal);
        Assert.Contains("ApplyValues(component, preset)", source, StringComparison.Ordinal);

        // Storage decision (doc 37 §3.2): raw JSON in the bundle folder, no
        // database coupling — same resolution as the theme preset bundle.
        Assert.Contains("ThemePresetService", source, StringComparison.Ordinal);
        Assert.Contains("presets must not reference project-specific assets", source, StringComparison.Ordinal);
    }

    [Fact]
    public void BundleShipsTheFourStarterPresetFiles()
    {
        var presetsDirectory = Path.Combine(
            RepositoryRoot, "Engine.Frontend", "tools", "builtins", "particles", "presets");
        var expectedIds = new[] { "fire", "smoke", "sparks", "rain" };

        foreach (var id in expectedIds)
        {
            var path = Path.Combine(presetsDirectory, $"{id}.json");
            Assert.True(File.Exists(path), $"The starter preset '{id}.json' must ship in the bundle.");

            using var document = JsonDocument.Parse(File.ReadAllText(path));
            var root = document.RootElement;

            // camelCase preset shape: id/title/description plus the grouped
            // emitter values that map 1:1 onto the editable component surface.
            Assert.Equal(id, root.GetProperty("id").GetString());
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("title").GetString()));
            Assert.False(string.IsNullOrWhiteSpace(root.GetProperty("description").GetString()));
            foreach (var section in new[] { "emission", "start", "randomness", "overLifetime", "behavior", "renderer" })
            {
                Assert.True(root.TryGetProperty(section, out _), $"Preset '{id}' must carry a '{section}' section.");
            }

            // Curves and textures stay empty by design: presets never reference
            // project-specific assets.
            var overLifetime = root.GetProperty("overLifetime");
            foreach (var curvePath in new[] { "sizeCurvePath", "speedCurvePath", "rotationCurvePath", "colorCurvePath", "gravityCurvePath" })
            {
                Assert.Equal(string.Empty, overLifetime.GetProperty(curvePath).GetString());
            }

            Assert.Equal(string.Empty, root.GetProperty("renderer").GetProperty("texturePath").GetString());
        }

        Assert.Equal(4, Directory.EnumerateFiles(presetsDirectory, "*.json").Count());
    }

    [Fact]
    public void PlaybackCommandsUseAnEditorModeOnlyRuntimeContract()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Editor.Backend", "Particles", "ParticlePlaybackCommands.cs"));

        // camelCase DTO records only — no engine types cross the bridge.
        Assert.Contains(
            "public sealed record ParticlePlaybackDto(",
            source,
            StringComparison.Ordinal);
        Assert.Contains("JsonNamingPolicy.CamelCase", source, StringComparison.Ordinal);

        // Playback mutates runtime-only flags (never serialized scene state),
        // so it is MutatesScene: false — but editor-mode-only: while the
        // simulation is playing the dispatcher rejects it (mirrors
        // viewport.mode.set), and the tool surfaces that error.
        Assert.Contains("MutatesScene: false", source, StringComparison.Ordinal);
        Assert.Contains("RequiresEditorMode: true", source, StringComparison.Ordinal);

        // Action dispatch contract and the scrub clamp.
        Assert.Contains("ActionStatus = \"status\"", source, StringComparison.Ordinal);
        Assert.Contains("ActionRestart = \"restart\"", source, StringComparison.Ordinal);
        Assert.Contains("(float)Math.Max(0d, time)", source, StringComparison.Ordinal);
        Assert.Contains("component.Scrub(", source, StringComparison.Ordinal);
        Assert.Contains("component.Pause()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ComponentExposesThePauseAndScrubSeam()
    {
        var source = File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine", "ECS", "Components", "ParticleEmitterComponent.cs"));

        // Runtime-only, never serialized (same rule as isPlaying/playbackTime).
        Assert.Contains("public bool isPaused { get; internal set; }", source, StringComparison.Ordinal);
        Assert.Contains("public bool scrubRequested { get; internal set; }", source, StringComparison.Ordinal);
        Assert.Contains("public float scrubTargetTime { get; internal set; }", source, StringComparison.Ordinal);
        Assert.Contains("public void Pause() => isPaused = true;", source, StringComparison.Ordinal);
        Assert.Contains("public void Scrub(float time)", source, StringComparison.Ordinal);
    }

    [Fact]
    public void ShippedBundleContainsParticlesCommandsAndClasses()
    {
        var bundle = NormalizeQuotes(ReadGeneratedBundle());

        foreach (var commandId in new[]
                 {
                     "property.describe",
                     "property.get",
                     "property.set",
                     "particles.bursts.get",
                     "particles.bursts.set",
                     "particles.playback",
                     "particles.scrub",
                     "particles.preset.list",
                     "particles.applyPreset",
                     "viewport.screenshot",
                 })
        {
            Assert.Contains($"\"{commandId}\"", bundle, StringComparison.Ordinal);
        }

        Assert.Contains(".particles-tool", bundle, StringComparison.Ordinal);
        Assert.Contains(".particles-burst-row", bundle, StringComparison.Ordinal);
        Assert.Contains(".particles-vector-axis", bundle, StringComparison.Ordinal);
        Assert.Contains(".particles-preview-image", bundle, StringComparison.Ordinal);
        Assert.Contains(".particles-playback-row", bundle, StringComparison.Ordinal);
        Assert.Contains(".particles-preset-row", bundle, StringComparison.Ordinal);
    }

    private static string ReadComponent(string fileName)
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", fileName));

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
