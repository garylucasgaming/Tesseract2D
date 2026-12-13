using Engine.Core.Diagnostics;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;

namespace SmokePass;

/// <summary>
/// Boots a scratch copy of a saved project through the headless
/// <see cref="GameHost"/> (the same pattern as
/// Engine.Tests/ProfilerInstrumentationTests.cs), runs a fixed number of
/// frames, and asserts no Error-severity log entries were emitted.
/// </summary>
internal sealed class SmokeRunner
{
    public SmokeResult Run(SmokeOptions options)
    {
        // The saved project is never written to: boot from a scratch copy.
        var scratch = ScratchProject.Copy(options.ProjectRoot, options.ScratchDir);

        ProjectManifest? manifest;
        string scenePath;
        using var sink = new ErrorLogSink();
        try
        {
            manifest = ProjectManifestSerializer.Load(
                ProjectLayout.GetManifestPath(scratch));
            scenePath = ResolveScenePath(scratch, manifest, options.Scene);
        }
        catch(Exception exception)
        {
            return new SmokeResult(
                false,
                SmokeFailure.Boot,
                $"Project or scene could not be prepared: {exception}",
                sink.Errors,
                scratch,
                options.Scene ?? string.Empty,
                options.Frames);
        }

        // Runtime toggle for Tool 4 (works regardless of the one-time env
        // seed: SetEnabled is the documented runtime path). Nothing in the
        // engine gates on SmokePass today; enabling it keeps any future
        // smoke-pass-keyed instrumentation active during the run.
        DebugTools.SetEnabled(DebugTool.SmokePass, true);

        GameHost host;
        GameScene scene;
        try
        {
            var context = new EngineContext { CurrentProjectRoot = scratch };
            var session = new SessionGlobals(context, new NullInputSource());
            host = new GameHost(context, session, new NullFrameRenderer());

            scene = host.LoadScene(scenePath);
            host.RunFrames(options.Frames, 1f / 60f);
            host.Shutdown();
        }
        catch(Exception exception)
        {
            return new SmokeResult(
                false,
                SmokeFailure.Boot,
                $"Boot or frame run failed: {exception}",
                sink.Errors,
                scratch,
                scenePath,
                options.Frames);
        }

        var logErrors = sink.Errors;
        if(logErrors.Count > 0)
        {
            return new SmokeResult(
                false,
                SmokeFailure.LogErrors,
                $"{logErrors.Count} Error-severity log entr{(logErrors.Count == 1 ? "y" : "ies")} during the run.",
                logErrors,
                scratch,
                scenePath,
                options.Frames);
        }

        if(options.RoundTrip)
        {
            var roundTripError = RoundTrip(host, scene, scratch);
            if(roundTripError != null)
            {
                return new SmokeResult(
                    false,
                    SmokeFailure.RoundTrip,
                    roundTripError,
                    logErrors,
                    scratch,
                    scenePath,
                    options.Frames);
            }
        }

        return new SmokeResult(
            true,
            SmokeFailure.None,
            string.Empty,
            logErrors,
            scratch,
            scenePath,
            options.Frames);
    }

    /// <summary>
    /// Lightweight round-trip: serialize the loaded scene to a scratch-side
    /// file, reload it through SceneSerializer (lenient, host context), and
    /// report any failure. Mirrors the SaveScene/LoadScene usage in
    /// Engine.Tests (e.g. MapRoundTripTests) without asserting deep equality.
    /// </summary>
    private static string? RoundTrip(GameHost host, GameScene scene, string scratch)
    {
        try
        {
            var roundTripPath = Path.Combine(scratch, "smoke-roundtrip.scene");
            SceneSerializer.SaveScene(scene, roundTripPath);
            SceneSerializer.LoadScene(
                roundTripPath,
                strict: false,
                context: host.Context,
                database: null,
                session: host.Session);
            return null;
        }
        catch(Exception exception)
        {
            return exception.Message;
        }
    }

    private static string ResolveScenePath(
        string scratch,
        ProjectManifest? manifest,
        string? scene)
    {
        // Explicit scene: accept a rooted path as-is, otherwise resolve a
        // scene name or project-relative path through ProjectLayout.
        if(!string.IsNullOrWhiteSpace(scene))
        {
            if(Path.IsPathRooted(scene))
                return scene;

            var resolved = ProjectLayout.ResolveScenePath(scratch, manifest, scene);
            if(File.Exists(resolved))
                return resolved;

            throw new FileNotFoundException($"Scene '{scene}' not found in project (resolved to '{resolved}').");
        }

        // Default: the project's startup scene (manifest startup scene, then
        // registered scenes, then Main.scene — ProjectLayout's own fallbacks).
        var startup = ProjectLayout.GetStartupScenePath(scratch, manifest);
        if(string.IsNullOrWhiteSpace(startup) || !File.Exists(startup))
            throw new FileNotFoundException($"Project has no startup scene (resolved to '{startup}').");

        return startup;
    }
}
