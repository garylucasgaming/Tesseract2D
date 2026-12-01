using Engine.Content.Builder;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Content.Pipeline;
using MonoGame.Framework.Content.Pipeline.Builder;
using System.Collections.Concurrent;

namespace Editor.Backend.Content;

/// <summary>
/// Background content build trigger for the Photino host. Implementations never
/// throw to the caller; a failed build is logged and the editor keeps running.
/// </summary>
public interface IContentBuildService
{
    Task BuildAsync(string projectRoot, CancellationToken cancellationToken = default);
}

/// <summary>
/// Canonical project-root key used by host and service to coalesce in-flight builds.
/// </summary>
public static class ContentBuildRoot
{
    public static string Canonicalize(string projectRoot)
    {
        if (string.IsNullOrWhiteSpace(projectRoot))
            return string.Empty;

        try
        {
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return string.Empty;
        }
    }
}

/// <summary>
/// Runs the same DynamicBuilder invocation as WinForms Form1.RunContentBuilder(),
/// using ProjectLayout instead of the WinForms static context bridge.
/// </summary>
public sealed class EditorContentBuildService : IContentBuildService
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> _inFlight =
        new(StringComparer.OrdinalIgnoreCase);

    public static ContentBuilderParams BuildArguments(string projectRoot, ProjectManifest? manifest)
    {
        var assetsPath = ProjectLayout.GetAssetsPath(projectRoot, manifest);
        return new ContentBuilderParams
        {
            Mode = ContentBuilderMode.Builder,
            WorkingDirectory = assetsPath,
            SourceDirectory = assetsPath,
            OutputDirectory = Path.Combine(ProjectLayout.GetContentPath(projectRoot, manifest), "Bin"),
            Platform = TargetPlatform.DesktopGL,
        };
    }

    public Task BuildAsync(string projectRoot, CancellationToken cancellationToken = default)
    {
        var key = ContentBuildRoot.Canonicalize(projectRoot);
        if (key.Length == 0)
            return Task.CompletedTask;

        Lazy<Task>? lazy = null;
        lazy = new Lazy<Task>(
            () => RunBuildAsync(projectRoot, key, lazy!, cancellationToken),
            LazyThreadSafetyMode.ExecutionAndPublication);
        return _inFlight.GetOrAdd(key, lazy).Value;
    }

    private async Task RunBuildAsync(
        string projectRoot,
        string key,
        Lazy<Task> lazy,
        CancellationToken cancellationToken)
    {
        try
        {
            await Task.Run(() => BuildCore(projectRoot, cancellationToken)).ConfigureAwait(false);
        }
        finally
        {
            // Remove only this build's entry; a replacement must not be evicted.
            if (_inFlight.TryGetValue(key, out var current) && ReferenceEquals(current, lazy))
                _inFlight.TryRemove(key, out _);
        }
    }

    private static void BuildCore(string projectRoot, CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
                return;

            Log.Info(
                $"[Content Builder] Running content builder for '{projectRoot}'",
                source: "EditorContentBuildService",
                category: "Content");

            var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(projectRoot));
            var builder = new DynamicBuilder { Logger = new EngineContentLogger() };
            builder.Run(BuildArguments(projectRoot, manifest));

            Log.Info(
                "[Content Builder] Content build complete.",
                source: "EditorContentBuildService",
                category: "Content");
        }
        catch (Exception ex)
        {
            Log.Error(
                $"[Content Build Error] {ex.Message}",
                source: "EditorContentBuildService",
                category: "Content",
                data: new Dictionary<string, object?>
                {
                    ["projectRoot"] = projectRoot,
                    ["error"] = ex.Message,
                });
        }
    }
}
