using Editor.Backend.Content;
using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

namespace Editor.Backend.Shaders;

/// <summary>Result of <c>shader.reloadEffects</c>: the project root, how many live ShaderComponents were queued for a fresh effect load, and the distinct asset keys they bind.</summary>
public sealed record ShaderReloadResultDto(
    string RootPath,
    int ReloadedComponents,
    IReadOnlyList<string> EffectKeys);

/// <summary>
/// Hot-reload step behind <c>shader.reloadEffects</c>: runs the coalesced
/// in-process content build (the same service the ProjectOpened hook uses) and
/// then queues a fresh effect load on every live ShaderComponent in the active
/// scene. The component keeps its authored <c>EffectPath</c> and parameter
/// values — <see cref="ShaderComponent.QueueHotReload"/> only drops the GPU
/// instance, which the next render pass reloads from the freshly built
/// <c>.mgfx</c> on the game thread. Mutating GPU instances never touches scene
/// data, so the command is <c>MutatesScene: false</c> and stays available in
/// play mode.
/// </summary>
public sealed class ShaderReloadService
{
    private readonly EditorSceneSession _session;
    private readonly IContentBuildService _contentBuildService;

    public ShaderReloadService(EditorSceneSession session, IContentBuildService contentBuildService)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _contentBuildService = contentBuildService ?? throw new ArgumentNullException(nameof(contentBuildService));
    }

    /// <summary>
    /// Rebuilds the open project's content, then queues a hot reload on the
    /// matching live ShaderComponents. With no key filter every bound component
    /// reloads: the watcher only knows which raw <c>.fx</c> file changed, not
    /// the include graph (a file others <c>#include</c> changes the compiled
    /// output of assets whose key was not touched), and the in-process rebuild
    /// of a small project is cheap.
    /// </summary>
    public ShaderReloadResultDto Reload(IReadOnlyList<string>? effectKeys = null)
    {
        var rootPath = _session.RequireProjectRootPath();

        // Coalesced per project root. The dispatcher thread blocks through the
        // build like the gameplay script reload path does for its dotnet build.
        _contentBuildService.BuildAsync(rootPath).GetAwaiter().GetResult();

        var keys = CollectAndQueue(effectKeys);
        return new ShaderReloadResultDto(rootPath, keys.Count, keys);
    }

    /// <summary>
    /// Walks the active scene's entities and queues a fresh effect load on each
    /// live ShaderComponent. Runtime-spawned entities are not enumerated here
    /// (v1 limitation: they vanish on scene reload anyway).
    /// </summary>
    private List<string> CollectAndQueue(IReadOnlyList<string>? effectKeys)
    {
        var touched = new List<string>();
        if (!_session.TryGetViewportFrame(out var frame) || frame.Scene is not GameScene scene)
        {
            return touched;
        }

        var filter = effectKeys is { Count: > 0 }
            ? effectKeys.Select(NormalizeKey).ToHashSet(StringComparer.OrdinalIgnoreCase)
            : null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var shader = entity.GetComponent<ShaderComponent>();
            if (shader is null || string.IsNullOrWhiteSpace(shader.EffectPath))
            {
                continue;
            }

            if (filter is not null && !filter.Contains(shader.EffectPath))
            {
                continue;
            }

            shader.QueueHotReload();
            if (!touched.Contains(shader.EffectPath))
            {
                touched.Add(shader.EffectPath);
            }
        }

        return touched;
    }

    /// <summary>Normalizes a watcher-supplied file path to the extensionless asset-key form EffectPath uses.</summary>
    private static string NormalizeKey(string key)
    {
        var clean = key.Replace('\\', '/').Trim();
        var marker = "/Effects/";
        var index = clean.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (index >= 0)
        {
            clean = clean[(index + marker.Length)..];
        }

        while (true)
        {
            var dot = clean.LastIndexOf('.');
            if (dot < 0)
            {
                break;
            }

            clean = clean[..dot];
        }

        return clean;
    }
}
