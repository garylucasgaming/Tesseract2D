using Editor.Backend.Events;
using Editor.Backend.Settings;
using Engine.Core.Utilities;

namespace Editor.Backend.Tools;

/// <summary>
/// Tracks open tool windows and persists only built-in window state through
/// UserSettingsService. Command events are emitted by the dispatcher, not here.
/// A window generation distinguishes a native close for one window from a later
/// reopen of the same tool id.
/// </summary>
public sealed class ToolSession
{
    private readonly ToolRegistry _registry;
    private readonly UserSettingsService _settings;
    private readonly object _gate = new();
    private readonly Dictionary<string, ToolWindowDto> _windows = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _generationById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, long> _previousGenerationById = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _visibilityById = new(StringComparer.Ordinal);
    private UserSettingsDto _settingsDto = new();
    private long _generation;

    public ToolSession(ToolRegistry registry, UserSettingsService settings, EventBus eventBus)
    {
        ArgumentNullException.ThrowIfNull(registry);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(eventBus);

        _registry = registry;
        _settings = settings;
    }

    public async Task InitializeAsync()
    {
        var loaded = await _settings.LoadAsync().ConfigureAwait(false);

        lock (_gate)
        {
            _settingsDto = loaded;
            _windows.Clear();
            _generationById.Clear();
            _previousGenerationById.Clear();
            _visibilityById.Clear();

            foreach (var manifest in _registry.Manifests)
            {
                _visibilityById[manifest.Id] = _settingsDto.VisibilityById.TryGetValue(manifest.Id, out var visible)
                    ? visible
                    : manifest.DefaultVisible;
            }

            foreach (var id in BuiltInToolIds.All)
            {
                if (!_settingsDto.OpenBuiltInToolIds.Contains(id, StringComparer.Ordinal)
                    || !_registry.TryGet(id, out var manifest))
                {
                    continue;
                }

                _settingsDto.WindowGeometryById.TryGetValue(id, out var savedGeometry);
                var geometry = ResolveGeometry(manifest, savedGeometry ?? manifest.DefaultGeometry);
                var generation = ++_generation;
                _generationById[id] = generation;
                var hasDockState = TryReadDockState(id, out var docked, out var dockPlacement);
                var isDocked = manifest.Dockable && (!hasDockState || docked);
                var dock = isDocked ? NormalizeDock(dockPlacement ?? manifest.Dock) : manifest.Dock;
                _windows[id] = CreateWindow(manifest, geometry, generation, IsVisible(id), isDocked, dock);
            }
        }
    }

    private bool TryReadDockState(string id, out bool docked, out string? dockPlacement)
    {
        docked = false;
        dockPlacement = null;
        if (!_settingsDto.DockStateById.TryGetValue(id, out var state) ||
            string.IsNullOrWhiteSpace(state))
        {
            return false;
        }

        if (!state.StartsWith("docked", StringComparison.OrdinalIgnoreCase))
            return true;

        docked = true;
        var separator = state.IndexOf(':');
        if (separator >= 0 && separator + 1 < state.Length)
            dockPlacement = state[(separator + 1)..];
        return true;
    }

    private static string NormalizeDock(string? dock)
        => dock?.Trim().ToLowerInvariant() switch
        {
            "left" => "left",
            "bottom" => "bottom",
            _ => "right",
        };

    private static string EncodeDockState(bool docked, string? dock)
        => docked ? $"docked:{NormalizeDock(dock)}" : "native";

    public IReadOnlyList<ToolWindowDto> ListWindows()
    {
        lock (_gate)
        {
            return Array.AsReadOnly(_registry.Manifests
                .Where(manifest => _windows.ContainsKey(manifest.Id))
                .Select(manifest => _windows[manifest.Id])
                .ToArray());
        }
    }

    public bool IsOpen(string id)
        => ListWindows().Any(window => string.Equals(window.Id, id, StringComparison.Ordinal));

    public bool IsDocked(string id)
    {
        lock (_gate)
        {
            if (_windows.TryGetValue(id, out var window))
                return window.IsDocked;

            return TryReadDockState(id, out var docked, out _) && docked;
        }
    }

    public bool IsDockable(string id)
        => _registry.TryGet(id, out var manifest) && manifest.Dockable;

    public bool IsVisible(string id)
    {
        lock (_gate)
        {
            return _visibilityById.TryGetValue(id, out var visible)
                ? visible
                : _registry.TryGet(id, out var manifest) && manifest.DefaultVisible;
        }
    }

    public ToolWindowDto Open(
        string id,
        WindowGeometryDto? geometry = null,
        bool? docked = null,
        string? dock = null)
    {
        lock (_gate)
        {
            var manifest = FindOrThrow(id);
            var existing = _windows.TryGetValue(id, out var window) ? window : null;
            var generation = NextGeneration(id);
            // A reopen without an explicit rectangle restores the last placement
            // the tool reported (close keeps it in settings); the manifest default
            // is only the fallback for tools never placed in a previous run.
            _settingsDto.WindowGeometryById.TryGetValue(id, out var savedGeometry);
            var resolvedGeometry = ResolveGeometry(
                manifest,
                geometry ?? existing?.Geometry ?? savedGeometry ?? manifest.DefaultGeometry);
            var hasSavedDockState = TryReadDockState(id, out var savedDocked, out var savedDockPlacement);
            // Docked DOM is the primary host; a saved "native" choice is an
            // explicit pop-out preference and stays native when reopened.
            var isDocked = manifest.Dockable &&
                (docked ?? existing?.IsDocked ?? (!hasSavedDockState || savedDocked));
            var resolvedDock = NormalizeDock(
                isDocked
                    ? dock ?? existing?.Dock ?? savedDockPlacement ?? manifest.Dock
                    : manifest.Dock);
            var opened = existing is null
                ? CreateWindow(manifest, resolvedGeometry, generation, isVisible: true, isDocked, resolvedDock)
                : existing with
                {
                    Generation = generation,
                    Geometry = resolvedGeometry,
                    IsVisible = true,
                    IsDocked = isDocked,
                    Dock = resolvedDock,
                };

            _windows[id] = opened;
            _visibilityById[id] = true;
            if (!_settingsDto.OpenBuiltInToolIds.Contains(id, StringComparer.Ordinal))
            {
                _settingsDto.OpenBuiltInToolIds.Add(id);
            }

            if (geometry is not null)
            {
                _settingsDto.WindowGeometryById[id] = resolvedGeometry!;
            }

            _settingsDto.VisibilityById[id] = true;
            _settingsDto.DockStateById[id] = EncodeDockState(isDocked, resolvedDock);
            SaveSettings();
            return opened;
        }
    }

    /// <summary>
    /// Switches an open tool between its native window host and the editor's
    /// DOM dock, optionally updating its dock placement. Bumps the generation
    /// so the retired native close is ignored by close bookkeeping while still
    /// allowed to persist its floating geometry.
    /// </summary>
    public ToolWindowDto? UpdateHost(string id, bool docked, string? dock = null)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A tool id is required.", nameof(id));
        }

        lock (_gate)
        {
            if (!_windows.TryGetValue(id, out var window))
                return null;

            if (docked && _registry.TryGet(id, out var manifest) && !manifest.Dockable)
                throw new InvalidOperationException($"Tool '{id}' is float-only and cannot be docked.");

            var resolvedDock = docked ? NormalizeDock(dock ?? window.Dock) : NormalizeDock(window.Dock);
            if (window.IsDocked != docked || window.Dock != resolvedDock)
            {
                var generation = NextGeneration(id);
                window = window with { Generation = generation, IsDocked = docked, Dock = resolvedDock };
                _windows[id] = window;
            }

            _settingsDto.DockStateById[id] = EncodeDockState(docked, resolvedDock);
            SaveSettings();
            return window;
        }
    }

    public bool UpdateGeometry(string id, WindowGeometryDto geometry)
        => UpdateGeometry(id, geometry, generation: null);

    public bool UpdateGeometry(string id, WindowGeometryDto geometry, long? generation)
    {
        ArgumentNullException.ThrowIfNull(geometry);
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A tool id is required.", nameof(id));
        }

        lock (_gate)
        {
            if (!_registry.TryGet(id, out var manifest))
            {
                return false;
            }

            var resolvedGeometry = geometry.WithMinimumSize(manifest.MinWidth, manifest.MinHeight);

            if (generation.HasValue &&
                IsStaleGeneration(id, generation.Value) &&
                !IsPreviousGeneration(id, generation.Value))
            {
                return false;
            }

            if (_windows.TryGetValue(id, out var window))
            {
                _windows[id] = window with { Geometry = resolvedGeometry };
            }

            _settingsDto.WindowGeometryById[id] = resolvedGeometry;
            SaveSettings();
            return true;
        }
    }

    public bool Close(string id)
        => TryClose(id, generation: null);

    public bool TryClose(string id, long? generation)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A tool id is required.", nameof(id));
        }

        lock (_gate)
        {
            if (!_windows.TryGetValue(id, out var window))
            {
                if (DiagnosticSwitches.ToolDiag)
                {
                    Engine.Core.Utilities.Log.Warning(
                        $"[Diag] tools.close rejected (no window record): id={id} requestedGeneration={(generation.HasValue ? generation.Value.ToString() : "null")}",
                        "tools",
                        "diag");
                }

                return false;
            }

            if (generation.HasValue && window.Generation != generation.Value)
            {
                if (DiagnosticSwitches.ToolDiag)
                {
                    Engine.Core.Utilities.Log.Warning(
                        $"[Diag] tools.close rejected (generation mismatch): id={id} requestedGeneration={generation.Value} recordGeneration={window.Generation}",
                        "tools",
                        "diag");
                }

                return false;
            }

            _windows.Remove(id);
            _generationById.Remove(id);
            _previousGenerationById.Remove(id);
            _visibilityById[id] = false;
            _settingsDto.OpenBuiltInToolIds.RemoveAll(openId => string.Equals(openId, id, StringComparison.Ordinal));
            _settingsDto.VisibilityById[id] = false;
            SaveSettings();
            return true;
        }
    }

    public void ApplyReload()
    {
        lock (_gate)
        {
            var survivingIds = _registry.Manifests
                .Select(manifest => manifest.Id)
                .ToHashSet(StringComparer.Ordinal);

            foreach (var id in _windows.Keys.Where(id => !survivingIds.Contains(id)).ToList())
            {
                _windows.Remove(id);
                _generationById.Remove(id);
                _previousGenerationById.Remove(id);
                _visibilityById.Remove(id);
                _settingsDto.OpenBuiltInToolIds.RemoveAll(openId => string.Equals(openId, id, StringComparison.Ordinal));
                _settingsDto.WindowGeometryById.Remove(id);
                _settingsDto.VisibilityById.Remove(id);
                _settingsDto.DockStateById.Remove(id);
            }

            foreach (var manifest in _registry.Manifests)
            {
                _visibilityById.TryAdd(manifest.Id, manifest.DefaultVisible);
            }

            SaveSettings();
        }
    }

    private bool IsStaleGeneration(string id, long generation)
        => _generationById.TryGetValue(id, out var current) && current != generation;

    private bool IsPreviousGeneration(string id, long generation)
        => _previousGenerationById.TryGetValue(id, out var previous) && previous == generation;

    private long NextGeneration(string id)
    {
        if (_generationById.TryGetValue(id, out var previous))
            _previousGenerationById[id] = previous;

        var generation = ++_generation;
        _generationById[id] = generation;
        return generation;
    }

    private ToolManifestDto FindOrThrow(string id)
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            throw new ArgumentException("A tool id is required.", nameof(id));
        }

        if (_registry.TryGet(id, out var manifest))
        {
            return manifest;
        }

        throw new InvalidOperationException($"Unknown tool id '{id}'.");
    }

    private static WindowGeometryDto? ResolveGeometry(
        ToolManifestDto manifest,
        WindowGeometryDto? geometry)
        => geometry?.WithMinimumSize(manifest.MinWidth, manifest.MinHeight);

    private static ToolWindowDto CreateWindow(
        ToolManifestDto manifest,
        WindowGeometryDto? geometry,
        long generation,
        bool isVisible,
        bool isDocked,
        string dock)
        => new(
            manifest.Id,
            manifest.Title,
            manifest.Surface,
            dock,
            manifest.Icon,
            isVisible,
            geometry,
            manifest.Views)
        {
            Generation = generation,
            MinWidth = manifest.MinWidth,
            MinHeight = manifest.MinHeight,
            IsDocked = isDocked,
            IsDockable = manifest.Dockable,
        };

    private void SaveSettings()
    {
        // Tool-window state is merged into a freshly loaded DTO on every write so
        // a geometry/visibility save can never wipe preferences other writers
        // persisted since InitializeAsync captured the cache (theme colors,
        // entity icons, hierarchy order). The cache is refreshed to the merged
        // snapshot so subsequent tool mutations keep applying to current data.
        var fresh = _settings.LoadAsync().GetAwaiter().GetResult();
        lock (_gate)
        {
            fresh.OpenBuiltInToolIds = new List<string>(_settingsDto.OpenBuiltInToolIds);
            fresh.WindowGeometryById = new Dictionary<string, WindowGeometryDto>(
                _settingsDto.WindowGeometryById, StringComparer.Ordinal);
            fresh.VisibilityById = new Dictionary<string, bool>(
                _settingsDto.VisibilityById, StringComparer.Ordinal);
            fresh.DockStateById = new Dictionary<string, string>(
                _settingsDto.DockStateById, StringComparer.Ordinal);
            fresh.DockLayoutJson = _settingsDto.DockLayoutJson;
            _settingsDto = fresh;
        }

        _settings.SaveAsync(fresh).GetAwaiter().GetResult();
    }
}
