using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Editor.Backend.Commands;
using Editor.Backend.Processes;
using Engine.Core.Utilities;

namespace Editor.Backend.Ai;

/// <summary>Doctor verification sub-result of <see cref="AiSetupService.RunSetup"/>.</summary>
public sealed record AiSetupDoctor(bool Ran, bool Ok, string Message);

/// <summary>Output DTO of <c>ai.setup</c> (serialized camelCase by the command layer).</summary>
public sealed record AiSetupResult(
    bool Success,
    string CliSource,
    string CliInstalledPath,
    bool CliOnPath,
    IReadOnlyList<string> FilesWritten,
    AiSetupDoctor Doctor,
    string NextSteps);

/// <summary>
/// One-click AI setup: installs the shipped T2D.Cli into the project, merges the
/// MCP server entries into <c>opencode.json</c> and <c>.mcp.json</c>, writes the
/// delimited AI guide section into <c>AGENTS.md</c>, and stamps a command
/// manifest, then optionally verifies the install with the CLI's own doctor.
/// All writes land at fixed project-root-relative locations; the shipped-folder
/// and PATH probes are injectable seams so tests never depend on machine state.
/// </summary>
public class AiSetupService
{
    public const string StartMarker = "<!-- t2d-ai-setup:start -->";
    public const string EndMarker = "<!-- t2d-ai-setup:end -->";

    private const string ManifestSchema = "t2d-command-manifest/1";

    private const string NextSteps =
        "Open/reload your AI client (OpenCode: /reload or restart session). "
        + "Start the editor before the MCP server so curated tools load.";

    private const string ResolutionNextSteps =
        "No shipped T2D.Cli was found next to the editor and no 't2d' tool resolves on PATH. "
        + "Build the CLI (dotnet pack T2D.Cli) or install it globally "
        + "(dotnet tool install --global T2D.Cli), then re-run ai.setup.";

    private static readonly JsonSerializerOptions IndentedOptions = new() { WriteIndented = true };

    private static readonly StringComparison PathComparison = OperatingSystem.IsWindows()
        ? StringComparison.OrdinalIgnoreCase
        : StringComparison.Ordinal;

    private readonly Func<string?> _shippedCliPath;
    private readonly Func<string?> _pathCliProbe;
    private readonly Func<string, AiSetupDoctor> _doctor;
    private readonly Func<IReadOnlyList<CommandMetadata>> _catalogSnapshot;

    /// <summary>
    /// All arguments are test seams; the defaults are the production behavior:
    /// the shipped CLI sits in a <c>T2D.Cli/</c> subfolder next to the editor
    /// binaries, the PATH probe runs a quick <c>t2d version</c>, the doctor runs
    /// <c>&lt;cli&gt; doctor</c> with a short timeout, and the catalog snapshot
    /// comes from the live command catalog.
    /// </summary>
    public AiSetupService(
        Func<string?>? shippedCliPath = null,
        Func<string?>? pathCliProbe = null,
        Func<string, AiSetupDoctor>? doctor = null,
        Func<IReadOnlyList<CommandMetadata>>? catalogSnapshot = null)
    {
        _shippedCliPath = shippedCliPath ?? DefaultShippedCliPath;
        _pathCliProbe = pathCliProbe ?? ProbePathCliDefault;
        _doctor = doctor ?? RunDoctorDefault;
        _catalogSnapshot = catalogSnapshot ?? (() => Array.Empty<CommandMetadata>());
    }

    /// <summary>
    /// Runs the setup into <paramref name="projectRoot"/>. Resolution failure
    /// returns <c>success=false</c> with nothing written; any write failure
    /// (for example an unparseable config) throws and leaves the offending
    /// file untouched.
    /// </summary>
    public virtual AiSetupResult RunSetup(string projectRoot, bool skipDoctor = false)
    {
        var root = CanonicalizeRoot(projectRoot);

        string cliSource;
        string cliInstalledPath;
        bool cliOnPath;
        var filesWritten = new List<string>();

        var shippedPath = _shippedCliPath();
        if (!string.IsNullOrWhiteSpace(shippedPath) && File.Exists(shippedPath))
        {
            cliInstalledPath = CopyShippedCli(shippedPath, root, filesWritten);
            cliSource = "shipped";
            cliOnPath = false;
        }
        else
        {
            var pathCli = _pathCliProbe();
            if (string.IsNullOrWhiteSpace(pathCli))
            {
                // Honest failure: nothing has been written at this point.
                return new AiSetupResult(
                    false, string.Empty, string.Empty, false,
                    Array.Empty<string>(),
                    new AiSetupDoctor(false, false, string.Empty),
                    ResolutionNextSteps);
            }

            cliInstalledPath = "t2d";
            cliSource = "path";
            cliOnPath = true;
        }

        WriteOpencodeConfig(root, cliInstalledPath, filesWritten);
        WriteMcpJson(root, cliInstalledPath, filesWritten);
        WriteAgentsMarkdown(root, filesWritten);
        WriteManifest(root, filesWritten);
        WriteToolsGuide(root, filesWritten);

        var doctor = skipDoctor
            ? new AiSetupDoctor(false, false, "Skipped (skipDoctor).")
            : _doctor(cliInstalledPath);

        return new AiSetupResult(
            true, cliSource, cliInstalledPath, cliOnPath, filesWritten, doctor, NextSteps);
    }

    private static string DefaultShippedCliPath()
        => Path.Combine(AppContext.BaseDirectory, "T2D.Cli", "T2D.Cli.exe");

    /// <summary>
    /// Copies the shipped CLI build output (exe + sibling runtime files, kept
    /// recursively so <c>runtimes/</c> layouts survive) into
    /// <c>&lt;root&gt;/Tools/t2d/</c>. Returns the absolute installed exe path.
    /// </summary>
    private static string CopyShippedCli(string shippedExePath, string root, List<string> filesWritten)
    {
        var sourceFolder = Path.GetDirectoryName(Path.GetFullPath(shippedExePath));
        if (string.IsNullOrEmpty(sourceFolder))
        {
            throw new InvalidOperationException(
                $"Cannot determine the shipped T2D.Cli folder from '{shippedExePath}'.");
        }

        var targetFolder = Path.Combine(root, "Tools", "t2d");
        AssertWithin(root, targetFolder, "Tools/t2d");
        Directory.CreateDirectory(targetFolder);

        foreach (var sourceFile in Directory.EnumerateFiles(sourceFolder, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(sourceFolder, sourceFile);
            var segments = relative.Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries);
            // Defensive: a hostile or corrupted shipped folder must never be
            // able to write outside the project root via ".." segments.
            if (segments.Length == 0 || segments.Any(segment => segment is "." or ".."))
            {
                throw new InvalidOperationException(
                    $"Shipped T2D.Cli contains an unsafe relative path '{relative}'; refusing to copy.");
            }

            var target = Path.Combine(targetFolder, relative);
            AssertWithin(root, target, $"Tools/t2d/{relative.Replace('\\', '/')}");
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                File.Copy(sourceFile, target, overwrite: true);
            }
            catch (IOException) when (File.Exists(target))
            {
                // Idempotent re-run: an installed CLI file can be locked by a
                // live process started from it (an MCP server running
                // `Tools/t2d/T2D.Cli.exe serve-mcp`, or a doctor invocation).
                // Leave the already-present file as-is instead of failing the
                // whole setup; the doctor step below verifies the install.
                continue;
            }

            filesWritten.Add($"Tools/t2d/{relative.Replace('\\', '/')}");
        }

        return Path.Combine(targetFolder, Path.GetFileName(shippedExePath));
    }

    private static void WriteOpencodeConfig(string root, string commandExe, List<string> filesWritten)
    {
        var path = Path.Combine(root, "opencode.json");
        var (node, created) = LoadOrCreateJson(path, "opencode.json");
        if (created)
        {
            node["$schema"] = "https://opencode.ai/config.json";
        }

        var mcp = GetOrCreateObject(node, "mcp", "opencode.json");
        var servers = GetOrCreateObject(mcp, "servers", "opencode.json");
        servers["t2d"] = new JsonObject
        {
            ["type"] = "local",
            ["command"] = new JsonArray(commandExe, "serve-mcp"),
        };

        SaveJson(path, node);
        filesWritten.Add("opencode.json");
    }

    private static void WriteMcpJson(string root, string commandExe, List<string> filesWritten)
    {
        var path = Path.Combine(root, ".mcp.json");
        var (node, created) = LoadOrCreateJson(path, ".mcp.json");
        if (created)
        {
            node["$schema"] = "https://json.schemastore.org/claude-code-config.json";
        }

        var servers = GetOrCreateObject(node, "mcpServers", ".mcp.json");
        servers["t2d"] = new JsonObject
        {
            ["command"] = commandExe,
            ["args"] = new JsonArray("serve-mcp"),
        };

        SaveJson(path, node);
        filesWritten.Add(".mcp.json");
    }

    /// <summary>Parses an existing JSON config (rejecting unparseable files untouched) or returns an empty node.</summary>
    private static (JsonObject Node, bool Created) LoadOrCreateJson(string path, string displayName)
    {
        if (!File.Exists(path))
        {
            return (new JsonObject(), true);
        }

        try
        {
            return (JsonNode.Parse(File.ReadAllText(path)) as JsonObject
                ?? throw new InvalidOperationException($"{displayName} does not contain a JSON object."), false);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                $"{displayName} is not valid JSON; refusing to overwrite it ({exception.Message}). "
                + "Fix or remove the file and re-run ai.setup.", exception);
        }
    }

    private static JsonObject GetOrCreateObject(JsonObject parent, string key, string displayName)
    {
        if (parent[key] is not JsonObject existing)
        {
            if (parent[key] is not null && parent[key] is not JsonObject)
            {
                throw new InvalidOperationException(
                    $"{displayName} key '{key}' is not a JSON object; refusing to overwrite it. "
                    + "Fix or remove the file and re-run ai.setup.");
            }

            existing = new JsonObject();
            parent[key] = existing;
        }

        return existing;
    }

    private static void SaveJson(string path, JsonObject node)
        => File.WriteAllText(path, node.ToJsonString(IndentedOptions));

    private static void WriteAgentsMarkdown(string root, List<string> filesWritten)
    {
        var path = Path.Combine(root, "AGENTS.md");
        var section = $"{StartMarker}\n{Guide}\n{EndMarker}";
        string content;
        if (!File.Exists(path))
        {
            content = "# AGENTS.md\n\n" + section + "\n";
        }
        else
        {
            var text = File.ReadAllText(path);
            var start = text.IndexOf(StartMarker, StringComparison.Ordinal);
            var end = text.IndexOf(EndMarker, StringComparison.Ordinal);
            if (start >= 0 && end > start)
            {
                // Refresh: preserve everything outside the delimited section.
                content = text[..start] + section + text[(end + EndMarker.Length)..];
            }
            else
            {
                // Missing markers: append the section at the end, untouched file preserved.
                content = text.TrimEnd('\r', '\n') + "\n\n" + section + "\n";
            }
        }

        File.WriteAllText(path, content);
        filesWritten.Add("AGENTS.md");
    }

    private void WriteManifest(string root, List<string> filesWritten)
    {
        var commands = _catalogSnapshot()
            .Select(metadata => new
            {
                id = metadata.Id,
                title = metadata.Title,
                mutatesScene = metadata.MutatesScene,
                mutatesFiles = metadata.MutatesFiles,
                undoable = metadata.Undoable,
                requiresEditorMode = metadata.RequiresEditorMode,
                inputSchema = metadata.InputSchema.Clone(),
            })
            .ToList();

        var manifest = new
        {
            schema = ManifestSchema,
            generatedAt = DateTime.UtcNow.ToString("u"),
            pipeName = AiCommandHost.ResolvePipeName(),
            commandCount = commands.Count,
            commands,
        };

        File.WriteAllText(
            Path.Combine(root, "t2d-command-manifest.json"),
            JsonSerializer.Serialize(manifest, IndentedOptions));
        filesWritten.Add("t2d-command-manifest.json");
    }

    private static void WriteToolsGuide(string root, List<string> filesWritten)
    {
        File.WriteAllText(
            Path.Combine(root, "t2d-tools-guide.md"),
            ToolsGuide);
        filesWritten.Add("t2d-tools-guide.md");
    }

    private static AiSetupDoctor RunDoctorDefault(string cli)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = cli,
            Arguments = "doctor",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception exception)
        {
            return new AiSetupDoctor(true, false, $"Could not start '{cli} doctor': {exception.Message}");
        }

        if (process is null)
        {
            return new AiSetupDoctor(true, false, $"Could not start '{cli} doctor'.");
        }

        using (process)
        {
            EditorProcessRegistry.Register(process, $"ai doctor: {cli} doctor");
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(DoctorTimeoutMs))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                        // Best effort; the process is being abandoned anyway.
                    }

                    return new AiSetupDoctor(true, false, $"'{cli} doctor' timed out after 10 seconds and was killed.");
                }

                var ok = process.ExitCode == 0;
                var combined = string.Join(
                    "\n",
                    new[] { stdout.Result.Trim(), stderr.Result.Trim() }.Where(part => part.Length > 0));
                if (combined.Length == 0)
                {
                    combined = ok ? "doctor passed" : $"doctor failed with exit code {process.ExitCode}";
                }

                return new AiSetupDoctor(true, ok, combined);
            }
            finally
            {
                EditorProcessRegistry.Unregister(process);
            }
        }
    }

    private const int DoctorTimeoutMs = 10_000;

    private static string? ProbePathCliDefault()
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = "t2d",
            Arguments = "version",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };

        Process? process;
        try
        {
            process = Process.Start(startInfo);
        }
        catch (Exception)
        {
            // Not installed / not on PATH.
            return null;
        }

        if (process is null)
        {
            return null;
        }

        using (process)
        {
            EditorProcessRegistry.Register(process, "ai probe: t2d version");
            try
            {
                var stdout = process.StandardOutput.ReadToEndAsync();
                var stderr = process.StandardError.ReadToEndAsync();
                if (!process.WaitForExit(PathProbeTimeoutMs))
                {
                    try
                    {
                        process.Kill();
                    }
                    catch
                    {
                        // Best effort.
                    }

                    return null;
                }

                _ = stdout.Result;
                _ = stderr.Result;
                return process.ExitCode == 0 ? "t2d" : null;
            }
            finally
            {
                EditorProcessRegistry.Unregister(process);
            }
        }
    }

    private const int PathProbeTimeoutMs = 5_000;

    // Path safety: mirrors the canonicalization and containment rules used by
    // the project file commands (no link escape, no writes outside the root).

    private static string CanonicalizeRoot(string projectRoot)
    {
        var current = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectRoot));
        for (var hop = 0; hop < MaxLinkHops; hop++)
        {
            var target = ResolveLinkTargetDefault(current);
            if (target is null) return current;

            var next = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target));
            if (string.Equals(next, current, PathComparison)) return current;
            current = next;
        }

        throw new InvalidOperationException(
            $"Project root link chain is too deep or cyclic: '{projectRoot}'.");
    }

    private const int MaxLinkHops = 40;

    private static string? ResolveLinkTargetDefault(string path)
    {
        FileAttributes attributes;
        try
        {
            attributes = File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if ((attributes & FileAttributes.ReparsePoint) == 0) return null;

        FileSystemInfo info = (attributes & FileAttributes.Directory) != 0
            ? new DirectoryInfo(path)
            : new FileInfo(path);
        var target = info.ResolveLinkTarget(returnFinalTarget: true);
        return target?.FullName;
    }

    private static void AssertWithin(string root, string candidate, string label)
    {
        var rootFull = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var candidateFull = Path.GetFullPath(candidate);
        var prefix = Path.EndsInDirectorySeparator(rootFull)
            ? rootFull
            : rootFull + Path.DirectorySeparatorChar;
        if (!string.Equals(candidateFull, rootFull, PathComparison)
            && !candidateFull.StartsWith(prefix, PathComparison))
        {
            throw new InvalidOperationException(
                $"Path '{label}' resolves outside the project root '{rootFull}'.");
        }
    }

    private const string Guide = """
        ## Tesseract2D AI quick guide

        Drive the editor through its MCP server (`Tools/t2d/T2D.Cli.exe serve-mcp`, or `t2d serve-mcp`
        when the CLI resolves on PATH) or with `t2d dispatch <commandId> '<json>'`. Run `t2d describe`
        for the live catalog; `t2d-command-manifest.json` at the project root lists every command id
        with its input schema. The editor must be running — the MCP server is a thin local pipe client.

        Per-format authoring details (curves, graphs, noise, dialogue, shaderfx, timelines, databases, rulesets, songs) live in `t2d-tools-guide.md` at the project root.

        ### Animate a sprite
        `spritesheet_save` → `component_add` AnimationComponent → `property_set` to point it at the
        spritesheet asset → `animtree_save` → `animtree_validate` → add `AnimTreeComponent`.

        ### Wire a game event / input
        `gameevent_set` takes a triple `targetId|targetComponentType|methodName` (case-sensitive).
        Add actions and bindings with `input_action_add` / `input_binding_add`, then handle
        `InputActionComponent.OnPressed`. `scripts_reload_types` is REQUIRED after
        `files.createScript` (or `files_create_script`) so the runtime sees new types.

        ### Tilemaps & their database
        Create the database and rows first with the curated tools: `database_create`, then
        `database_row_add` / `database_row_set` per row (create and row mutations auto-save
        to the backing file). Wire it to the map with `t2d_dispatch`
        commands `map.database.set` and `map.tileset.set` — use bare filenames, the runtime
        strips folder/extension and rebuilds `Textures/<name>` asset keys. Bind tile indexes
        with `map_tile_type_set`, then paint with `map_tile_value_set`: an empty painted cell
        receives a clone of the bound row's data, so the database row is the tile's component
        payload. Verify painted cells with `map_tile_data_get`. The database resolves by name
        when the map loads; texture fields on tile rows use the same bare asset-key convention.

        ### Verify loop
        `simulation_play` / `simulation_pause` / `simulation_stop` to run the scene,
        `viewport_screenshot` to see it, `testrunner_run` for the test suite,
        `input_monitor_poll` for input state.

        ### Sharp edges
        - The `targetId|targetComponentType|methodName` triple is case-sensitive.
        - The editor-mode guard blocks scene mutation while the simulation is playing.
        - `ScriptComponent._isActive` defaults to false: activate the script or `Update` never runs.
        - `TransformComponent` scale defaults to 4, not 1 — set scale explicitly when it matters.
        - Start the editor before the MCP server so curated tools load at connect time.
        - Re-run `ai.setup` to repair these configs and refresh the manifest.
        """;

    private const string ToolsGuide = """
        # Tesseract2D per-format tool guide

        Companion to the AI quick guide in `AGENTS.md`. Curated MCP tool ids are snake_case
        (`scene_save`); every other command is dots-form (`scene.create`) and runs through
        `t2d_dispatch` (MCP) or `t2d dispatch <id> '<json>'` (CLI). Discover exact input
        shapes with `t2d describe` or `t2d-command-manifest.json`. `.nodetype.yaml`
        descriptors and legacy raw data extensions are read-only — no authoring commands.

        ## Scenes & entities
        `.scene` is YAML. `scene.create` / `scene.save`; curated `scene_list`,
        `scene_activate`, `scene_save`, `scene_create`. `hierarchy_get` backs
        `hierarchy.refresh` — re-discover entity ids after `scene_activate`. Prefabs:
        `prefab.create` / `prefab_instantiate`; instantiate consumes the prefab, there is
        no in-place prefab editor.

        ## Tilemaps
        Maps live in a sidecar `<Scene>_<Map>.yaml` written by scene save. `map.create`,
        `map.resize`, `map.tileset.set` / `map.database.set` — use bare filenames, the
        runtime rebuilds `Textures/<name>` asset keys. Paint `map.tile.value.set`, bind
        `map.tile.type.set`, verify `map.tile.data.get`. Curated: `map_tile_value_set`,
        `map_tile_type_set`, `map_tile_data_get`, `map_tile_data_set`, `map_create`,
        `map_resize`, `map_list`, `map_set_active`.

        ## Tile databases
        Curated: `database_list` / `database_get` (reads), `database_create`,
        `database_row_add` / `database_row_set` / `database_row_remove` — create and every
        row mutation auto-save the bound `.database` asset, so there is no `database_save`
        tool. Bind to a map with `t2d_dispatch` `map.database.set`; row fields must exist
        on the row's data-component type.

        ## Tile rulesets
        `.tilerules.yaml` via `map.ruleset.create` / `map.ruleset.save` plus family /
        variant / override / animation subcommands. 10 curated `map_ruleset_*` tools. The
        ruleset auto-saves its bound asset.

        ## Graphs
        `.graph` is a versioned typed-node graph. `graph.save` requires `name`, `nodes`,
        `edges`; node `type` ids come from `.nodetype.yaml` descriptors and ports are
        stamped server-side — never supply ports. `relativePath` must exist (mustExist) —
        omit it to create a new graph. Reads: `graph.list`, `graph.get`, `graph.open`,
        `graph.validate`, `graph.nodeTypes`. Dispatch-only.

        ## Noise
        `.noise` uses the same graph DTO; the extension marks it a sampler. Save refuses
        unless there is exactly one root output node. Consumed by `NoiseComponent` via
        asset key; `noise.preview` runs on a worker thread. Dispatch-only.

        ## Dialogue
        There is no `.dialogue` extension — dialogue is a `.graph` whose node ids start
        `dialogue.`, usually bound to a `.database` for text rows. `dialogue.save`
        (name-only creates a new graph); `dialogue.row.set` writes the bound database, not
        the graph, and requires fields exposed on the database's data-component type;
        `dialogue.open` runs a one-time idempotent legacy migration that can append rows to
        the bound database. Reads: `dialogue.list`, `dialogue.open`, `dialogue.validate`,
        `dialogue.nodeTypes`, `dialogue.databases`, `dialogue.rows`, `dialogue.rowSchema`.
        Dispatch-only.

        ## Shader FX
        `.shaderfx` is a shader graph that compiles to a generated `.fx`. `juicefx.save`
        requires only `nodes` / `edges` (name and path are resolved server-side) and is
        gated on validation diagnostics. Not live until `shader.reloadEffects` (emits
        ShaderEffectsReloaded). `juicefx.delete` cleans the orphaned generated effect.
        Per-component values via `shader.params.set`. Reads: `juicefx.list`, `juicefx.get`,
        `juicefx.open`, `juicefx.validate`, `shader.params.describe`, `shader.params.get`.
        Dispatch-only.

        ## Curves
        `.curve` — f(time) curves for any `[Curve]` widget property, referenced by asset
        path. `curve.save` requires `name`, `defaultMode`, `keys` (the field is `keys`,
        not "keyframes"); per-key mode overrides are optional; no `path` creates a new
        file under `Curves/`. Reads: `curve.list`, `curve.get`. Dispatch-only.

        ## Timelines
        `.timeline` via `timeline.save`; reads `timeline.list`, `timeline.get`.
        Dispatch-only.

        ## Animtrees
        `.animtree` via `animtree.save`; curated `animtree_save`, `animtree_get`,
        `animtree_list`, `animtree_validate`. Wire with `component_add` AnimationComponent
        + AnimTreeComponent.

        ## Spritesheets
        `.sprsheet` via `spritesheet.save`; curated `spritesheet_save`, `spritesheet_get`,
        `spritesheet_list`, `spritesheet_textures`; check keys with `spritesheet.keys`.

        ## Songs & mixer
        `.song` via `song.create` / `song.save`, preview, and `song.export` (WAV);
        `.mixer` via `mixer.save` / `mixer.load`. Curated `song_*`, `mixer_save`,
        `mixer_load`.

        ## Input
        `GameplayInput.inputactions` via `input.action.add` + `input.binding.add` (the
        nested `binding` object is the correct shape); curated `input_*` tools plus
        `input_monitor_poll`; `input.overrides.clear` resets overrides.

        ## Scripts
        `.cs` via `files.create_script` (curated `files_create_script`).
        `scripts_reload_types` is REQUIRED after creating scripts; list types with
        `component.types.list`.

        ## Files & pipeline
        Generic `files_create_file` covers any file, including `.shaderfx` templates;
        `files_import`, `files_preview`. A newly imported PNG/audio asset becomes an XNB
        after a content build.
        """;
}
