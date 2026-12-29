using System.Reflection;
using System.Runtime.Loader;
using Editor.Backend.Events;
using Editor.Backend.Processes;
using Editor.Backend.Scenes;
using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using Engine.Core.Utilities;

namespace Editor.Backend.Scripts;

/// <summary>
/// Result of one gameplay build (the Editor.Backend port of the frozen WinForms
/// <c>Editor/Utilities/ScriptCompiler.cs</c> BuildResult).
/// </summary>
public sealed record ScriptBuildResult(
    bool Success,
    string OutputLog,
    string AssemblyPath);

/// <summary>
/// Command-facing result of a reload: whether the gameplay project built, whether
/// a (new) gameplay assembly is loaded, whether the active scene was saved and
/// reloaded, and a short build-output tail for tool display.
/// </summary>
public sealed record ScriptTypesReloadedDto(
    bool Built,
    bool AssemblyLoaded,
    bool SceneReloaded,
    int TypeCount,
    string? Issue,
    string OutputTail);

/// <summary>
/// Owns the gameplay script compile/hot-reload lifecycle for the React editor —
/// the direct equivalent of the frozen WinForms pair
/// <c>Editor/Utilities/ScriptCompiler.cs</c> (dotnet build) and
/// <c>Editor/Utilities/ScriptAssenblyManager.cs</c> (collectible ALC, loaded from
/// memory streams so the on-disk DLL never stays locked). The assembly is loaded
/// into an unloadable <see cref="AssemblyLoadContext"/> and registered with
/// <see cref="TypeResolver.SetPreferredAssembly"/> so scene reconstruction,
/// component pickers, and the Managers &amp; Systems tool all resolve user script
/// types; a stale duplicate identity collapses to the preferred copy exactly as
/// covered by <c>Engine.Tests/TypeResolverTests.cs</c>.
///
/// Live scene instances created from a previous assembly keep running old code —
/// they are replaced when the scene is saved and reloaded, which the reload path
/// performs automatically (author decision, 2026-12-01) while the simulation is
/// not playing.
/// </summary>
public sealed class GameplayScriptService
{
    private readonly EditorSceneSession _session;
    private readonly EventBus _eventBus;
    private readonly Func<string, string, ScriptBuildResult> _buildRunner;
    private readonly object _gate = new();
    private AssemblyLoadContext? _currentContext;
    private Assembly? _currentAssembly;
    private string? _loadedProjectKey;
    private bool _isReloading;

    private static string ProjectKey(string rootPath) =>
        Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .ToUpperInvariant();

    public GameplayScriptService(
        EditorSceneSession session,
        EventBus eventBus,
        Func<string, string, ScriptBuildResult>? buildRunner = null)
    {
        _session = session ?? throw new ArgumentNullException(nameof(session));
        _eventBus = eventBus ?? throw new ArgumentNullException(nameof(eventBus));
        // The default runner detaches onto the threadpool: the caller (a sync
        // command handler) can block on the result without risking a
        // synchronization-context deadlock while the build's async steps resume.
        _buildRunner = buildRunner ?? DefaultBuild;
    }

    private static ScriptBuildResult DefaultBuild(string projectRoot, string projectName)
        => Task.Run(() => BuildGameplayProject(projectRoot, projectName))
            .GetAwaiter()
            .GetResult();

    public bool IsAssemblyLoaded
    {
        get { lock (_gate) return _currentAssembly is not null; }
    }

    /// <summary>
    /// Open-time repair for the "scripts were added or edited while the editor
    /// was closed" state (A34): when the built gameplay assembly is missing or
    /// older than the newest script, rebuilds it and loads the fresh DLL BEFORE
    /// scene reconstruction, so user script types resolve during the first
    /// import instead of being skipped. The previous flow rebuilt in the
    /// background AFTER the scene had loaded; the first import then skipped the
    /// unknown script components, and a save inside the recovery window
    /// permanently stripped them from the scene file. A build failure returns
    /// false and falls back to loading whatever assembly exists (stale types
    /// beat missing types); the existing recovery machinery
    /// (<c>ReloadSceneWithoutSave</c>) remains the backstop.
    /// </summary>
    public bool EnsureFreshAssembly(string rootPath, string projectName)
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(projectName);

        var projectKey = ProjectKey(rootPath);
        lock (_gate)
        {
            if (_currentAssembly is not null && _loadedProjectKey == projectKey)
            {
                return true;
            }
        }

        if (!NeedsRebuild(rootPath, projectName))
        {
            return EnsureAssemblyLoaded(rootPath, projectName);
        }

        // Unload anything loaded (stale or foreign) first: the fresh load below
        // must not compete with a stale preferred assembly during scene import.
        UnloadCurrentAssembly();

        Engine.Core.Utilities.Log.Info(
            $"[ScriptService] Gameplay scripts newer than the built assembly; rebuilding '{projectName}.Gameplay' before scene reconstruction.",
            source: "ScriptService",
            category: "Scripts");

        var build = _buildRunner(rootPath, projectName);
        if (!build.Success)
        {
            Engine.Core.Utilities.Log.Error(
                $"[ScriptService] Gameplay build failed at project open; scenes will open without (or with stale) user script types. {build.OutputLog}",
                source: "ScriptService",
                category: "Scripts");
            // Degraded-open backstop: previous types beat missing types, exactly
            // like Reload's "build failures keep the previous assembly" rule.
            EnsureAssemblyLoaded(rootPath, projectName);
            return false;
        }

        _ = LoadAssembly(build.AssemblyPath);
        lock (_gate)
        {
            _loadedProjectKey = projectKey;
        }
        return true;
    }

    /// <summary>
    /// Loads the project's already-built gameplay DLL (no build) if present, so
    /// scene reconstruction at project open can resolve user script types from
    /// the collectible context. Returns false when no built assembly exists —
    /// an honest no-op for projects that have not compiled scripts yet. A
    /// previously loaded assembly belonging to a DIFFERENT project is unloaded
    /// first: its types must never satisfy this project's scene reconstruction
    /// through the preferred-assembly preference.
    /// </summary>
    public bool EnsureAssemblyLoaded(string rootPath, string projectName)
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(projectName);

        var projectKey = ProjectKey(rootPath);
        bool staleLoaded;
        lock (_gate)
        {
            if (_currentAssembly is not null && _loadedProjectKey == projectKey)
            {
                return true;
            }

            staleLoaded = _currentAssembly is not null;
        }

        if (staleLoaded)
        {
            UnloadCurrentAssembly();
        }

        lock (_gate)
        {
            if (_currentAssembly is not null && _loadedProjectKey == projectKey)
            {
                return true;
            }

            var dllPath = ProjectPaths.GetGameplayAssemblyPath(rootPath, projectName);
            if (!File.Exists(dllPath))
            {
                return false;
            }

            _currentAssembly = LoadAssembly(dllPath);
            _loadedProjectKey = projectKey;
            return true;
        }
    }

    /// <summary>
    /// Builds the gameplay project (WinForms parity: <c>dotnet build</c> with
    /// <c>--no-incremental</c>), loads the fresh DLL into a new collectible
    /// context, auto-saves and reloads the active scene so instances come from the
    /// new types, then unloads the previous context. Build failures keep the
    /// previous assembly loaded and report the compiler output.
    /// </summary>
    public ScriptTypesReloadedDto Reload(string source)
    {
        ArgumentNullException.ThrowIfNull(source);
        lock (_gate)
        {
            if (_isReloading)
            {
                return new ScriptTypesReloadedDto(
                    false,
                    IsAssemblyLoaded,
                    false,
                    0,
                    "A script reload is already in progress.",
                    string.Empty);
            }

            _isReloading = true;
        }

        try
        {
            var rootPath = _session.RequireProjectRootPath();
            var projectName = _session.RequireProjectName();

            var build = _buildRunner(rootPath, projectName);
            if (!build.Success)
            {
                return new ScriptTypesReloadedDto(
                    false,
                    IsAssemblyLoaded,
                    false,
                    0,
                    $"Gameplay build failed; the previously loaded script assembly stays active. {build.OutputLog}",
                    Tail(build.OutputLog));
            }

            var previousContext = _currentContext;
            var assembly = LoadAssembly(build.AssemblyPath);
            var loadedKey = ProjectKey(rootPath);
            lock (_gate)
            {
                _loadedProjectKey = loadedKey;
            }

            var sceneReloaded = false;
            if (_session.HasActiveScene && _session.SimulationMode != SimulationModes.Playing)
            {
                // If the live scene was reconstructed with skipped components
                // (degraded open: the gameplay DLL was missing or stale at project
                // open, so user script components were dropped at import), a save
                // here would permanently strip them from the scene file. The
                // fresh assembly is loaded at this point, so reloading the
                // UNTOUCHED file restores every component; nothing is lost.
                if (_session.HasUnresolvedComponentRecoveries)
                {
                    Log.Warning(
                        "[ScriptService] Live scene has unresolved script components; reloading WITHOUT saving so the scene file keeps them.",
                        source: "ScriptService",
                        category: "Scripts");
                    _session.ReloadSceneWithoutSave();
                }
                else
                {
                    _session.SaveAndReloadScene(source);
                }

                sceneReloaded = true;
            }

            try
            {
                previousContext?.Unload();
            }
            catch (Exception ex)
            {
                // A busy previous context unloads lazily once its instances are
                // released; this never blocks the new assembly from serving types.
                Engine.Core.Utilities.Log.Warning(
                    $"[ScriptService] Previous gameplay context unload deferred: {ex.Message}",
                    source: "ScriptService",
                    category: "Scripts");
            }

            var typeCount = SafeTypeCount(assembly);
            var payload = System.Text.Json.JsonSerializer.SerializeToElement(new
            {
                built = true,
                sceneReloaded,
                typeCount,
            });
            _eventBus.Publish(new EditorEvent(EditorEventTypes.ScriptTypesReloaded, payload, source));
            // The scene content itself changed with the host swap; the Hierarchy
            // tool refreshes on SceneHierarchyChanged. Both carries are published
            // here so the command can keep its emitted-events list empty (the
            // dispatcher's automatic emission would carry the DTO as payload).
            _eventBus.Publish(new EditorEvent(
                EditorEventTypes.SceneHierarchyChanged,
                payload,
                source));

            return new ScriptTypesReloadedDto(
                true,
                true,
                sceneReloaded,
                typeCount,
                null,
                Tail(build.OutputLog));
        }
        finally
        {
            lock (_gate)
            {
                _isReloading = false;
            }
        }
    }

    /// <summary>
    /// Port of <c>ScriptAssemblyManager.UnloadCurrentAssembly</c>: drops the
    /// preferred-assembly registration and unloads the collectible context
    /// (lazy once live instances are released). The project's compiled DLL on
    /// disk is untouched.
    /// </summary>
    public void UnloadCurrentAssembly()
    {
        lock (_gate)
        {
            _currentAssembly = null;
            _loadedProjectKey = null;
            TypeResolver.SetPreferredAssembly(null);
            // Attribute schemas cache per type; drop them with the assembly so a
            // reload re-reflects the new gameplay types.
            ComponentInspectorSchemaBuilder.ClearCache();
        }

        AssemblyLoadContext? context;
        lock (_gate)
        {
            context = _currentContext;
            _currentContext = null;
        }

        if (context is null)
        {
            return;
        }

        try
        {
            context.Unload();
        }
        catch (Exception ex)
        {
            Engine.Core.Utilities.Log.Warning(
                $"[ScriptService] Gameplay context unload deferred: {ex.Message}",
                source: "ScriptService",
                category: "Scripts");
        }
    }

    /// <summary>
    /// True when the gameplay project exists but its built assembly is missing
    /// or older than the newest script under the project's script source root —
    /// the "added scripts before, reopened the editor" state the watcher cannot
    /// see (it only observes changes made while the editor is open).
    /// </summary>
    public bool NeedsRebuild(string rootPath, string projectName)
    {
        ArgumentNullException.ThrowIfNull(rootPath);
        ArgumentNullException.ThrowIfNull(projectName);

        var csprojPath = ProjectPaths.GetGameplayProjectPath(rootPath, projectName);
        if (!File.Exists(csprojPath))
        {
            return false;
        }

        var dllPath = ProjectPaths.GetGameplayAssemblyPath(rootPath, projectName);
        if (!File.Exists(dllPath))
        {
            return true;
        }

        var dllTime = File.GetLastWriteTimeUtc(dllPath);
        var sourceRoot = ProjectPaths.GetScriptSourceRoot(rootPath);
        if (!Directory.Exists(sourceRoot))
        {
            return false;
        }

        return Directory.EnumerateFiles(sourceRoot, "*.cs", SearchOption.AllDirectories)
            .Any(file => File.GetLastWriteTimeUtc(file) > dllTime);
    }

    /// <summary>
    /// The WinForms compile step, ported from <c>ScriptCompiler</c> with one
    /// robustness fix: stdout and stderr are drained concurrently (the sequential
    /// ReadToEnd pair can deadlock when a full stderr pipe blocks the child), and
    /// a ten-minute watchdog kills a hung build so the reload gate can recover.
    /// </summary>
    /// <summary>
    /// Builds the gameplay project only (WinForms parity: <c>dotnet build</c>
    /// with <c>--no-incremental</c>) without touching the loaded assembly or the
    /// active scene. This is the build-job facing entry point
    /// (<c>build.jobs.start</c> kind <c>scripts</c>); the hot-reload swap itself
    /// stays on the synchronous <c>scripts.reloadTypes</c> path.
    /// <paramref name="cancellationToken"/> is linked into the 10-minute
    /// watchdog so a cancelled job kills the child build process.
    /// </summary>
    public static async Task<ScriptBuildResult> BuildGameplayProject(
        string projectRoot,
        string projectName,
        CancellationToken cancellationToken = default)
    {
        var csprojPath = ProjectPaths.GetGameplayProjectPath(projectRoot, projectName);
        if (!File.Exists(csprojPath))
        {
            return new ScriptBuildResult(
                false,
                $"Could not find project file at: {csprojPath}",
                string.Empty);
        }

        try
        {
            using var process = new System.Diagnostics.Process
            {
                StartInfo = new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "dotnet",
                    Arguments = $"build \"{csprojPath}\" -c Debug --no-incremental",
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WorkingDirectory = Path.GetDirectoryName(csprojPath),
                },
            };
            // Same node-reuse hygiene as the packaging runner: msbuild worker
            // nodes from this build must not outlive the editor.
            process.StartInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            EditorProcessRegistry.Register(process, $"script build: {csprojPath}");
            process.Start();
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            using var watchdog = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            watchdog.CancelAfter(TimeSpan.FromMinutes(10));
            try
            {
                await process.WaitForExitAsync(watchdog.Token).ConfigureAwait(false);
                var stdout = await stdoutTask.ConfigureAwait(false);
                var stderr = await stderrTask.ConfigureAwait(false);

                var success = process.ExitCode == 0;
                var output = string.IsNullOrWhiteSpace(stderr) ? stdout : $"{stdout}\nERRORS:\n{stderr}";
                var dllPath = ProjectPaths.GetGameplayAssemblyPath(projectRoot, projectName);

                return new ScriptBuildResult(
                    success && File.Exists(dllPath),
                    output,
                    dllPath);
            }
            catch (OperationCanceledException)
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // The child is already gone; the watchdog result stands.
                }

                var reason = cancellationToken.IsCancellationRequested
                    ? "The gameplay build was cancelled."
                    : "The gameplay build exceeded the 10-minute watchdog and was killed.";
                return new ScriptBuildResult(false, reason, string.Empty);
            }
            finally
            {
                EditorProcessRegistry.Unregister(process);
            }
        }
        catch (Exception ex)
        {
            return new ScriptBuildResult(false, $"Build launch failed: {ex.Message}", string.Empty);
        }
    }

    /// <summary>
    /// Port of <c>ScriptAssemblyManager.LoadGameplayAssembly</c>: the DLL and PDB
    /// are read into memory streams first (so the on-disk file never stays locked
    /// by the editor) and loaded into a fresh collectible context.
    /// </summary>
    /// <remarks>
    /// The collectible context has no default probing, so gameplay projects that
    /// reference additional project/NuGet assemblies would throw
    /// <c>ReflectionTypeLoadException</c> during type scans; the <c>Resolving</c>
    /// handler below binds those dependencies from the gameplay output directory
    /// (then the editor's own base directory) instead.
    /// </remarks>
    private Assembly LoadAssembly(string dllPath)
    {
        if (!File.Exists(dllPath))
        {
            throw new FileNotFoundException($"Gameplay assembly not found at '{dllPath}'.", dllPath);
        }

        var pdbPath = Path.ChangeExtension(dllPath, ".pdb");
        var dllBytes = File.ReadAllBytes(dllPath);
        var pdbBytes = File.Exists(pdbPath) ? File.ReadAllBytes(pdbPath) : null;

        var context = new AssemblyLoadContext($"GameplayContext_{Guid.NewGuid():N}", isCollectible: true);

        // Per-context miss cache: a failed probe is not retried for this context,
        // so repeated type scans stay off the filesystem. A hit is loaded from
        // memory to match the unlocked-DLL discipline above.
        var probedMisses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        context.Resolving += (loadContext, assemblyName) =>
        {
            var name = assemblyName.Name;
            if (string.IsNullOrEmpty(name) || !probedMisses.Add(name))
            {
                return null;
            }

            var probeDirs = new[]
            {
                Path.GetDirectoryName(Path.GetFullPath(dllPath)),
                AppContext.BaseDirectory,
            };
            foreach (var probeDir in probeDirs)
            {
                if (string.IsNullOrEmpty(probeDir))
                {
                    continue;
                }

                var candidate = Path.Combine(probeDir, $"{name}.dll");
                if (!File.Exists(candidate))
                {
                    continue;
                }

                return loadContext.LoadFromStream(new MemoryStream(File.ReadAllBytes(candidate)));
            }

            return null;
        };

        Assembly assembly;
        using (var dllStream = new MemoryStream(dllBytes))
        using (var pdbStream = pdbBytes is null ? null : new MemoryStream(pdbBytes))
        {
            assembly = pdbStream is null
                ? context.LoadFromStream(dllStream)
                : context.LoadFromStream(dllStream, pdbStream);
        }

        lock (_gate)
        {
            _currentContext = context;
            _currentAssembly = assembly;
            _loadedProjectKey = null; // Reload re-stamps below; Ensure stamps too.
            // Inside the gate so a concurrent Ensure/Reload pair can never leave
            // _currentAssembly and TypeResolver._preferredAssembly pointing at
            // different assemblies; TypeResolver._cacheLock is a leaf lock that
            // never calls back into _gate, so the ordering stays one-directional.
            TypeResolver.SetPreferredAssembly(assembly);
            ComponentInspectorSchemaBuilder.ClearCache();
        }
        return assembly;
    }

    private static int SafeTypeCount(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes().Length;
        }
        catch
        {
            return 0;
        }
    }

    private static string Tail(string output)
    {
        var text = output ?? string.Empty;
        if (text.Length <= 2000)
        {
            return text;
        }

        return text[^2000..];
    }
}
