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
                _windows[id] = CreateWindow(manifest, geometry, generation, IsVisible(id));
            }
        }
    }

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

    public bool IsVisible(string id)
    {
        lock (_gate)
        {
            return _visibilityById.TryGetValue(id, out var visible)
                ? visible
                : _registry.TryGet(id, out var manifest) && manifest.DefaultVisible;
        }
    }

    public ToolWindowDto Open(string id, WindowGeometryDto? geometry = null)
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
            var opened = existing is null
                ? CreateWindow(manifest, resolvedGeometry, generation, isVisible: true)
                : existing with
                {
                    Generation = generation,
                    Geometry = resolvedGeometry,
                    IsVisible = true,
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
            SaveSettings();
            return opened;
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

            if (generation.HasValue && IsStaleGeneration(id, generation.Value))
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
                _visibilityById.Remove(id);
                _settingsDto.OpenBuiltInToolIds.RemoveAll(openId => string.Equals(openId, id, StringComparison.Ordinal));
                _settingsDto.WindowGeometryById.Remove(id);
                _settingsDto.VisibilityById.Remove(id);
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

    private long NextGeneration(string id)
    {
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
        bool isVisible)
        => new(
            manifest.Id,
            manifest.Title,
            manifest.Surface,
            manifest.Dock,
            manifest.Icon,
            isVisible,
            geometry,
            manifest.Views)
        {
            Generation = generation,
            MinWidth = manifest.MinWidth,
            MinHeight = manifest.MinHeight,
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
            _settingsDto = fresh;
        }

        _settings.SaveAsync(fresh).GetAwaiter().GetResult();
    }
}
