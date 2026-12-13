using System.Drawing;
using System.Text.Json;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Engine.Core.ECS;
using Engine.Core.Utilities;

namespace Engine.Frontend.Shell;

/// <summary>
/// Tracks the launcher window's transition into editor mode. The launcher webview
/// stays alive and navigates to the editor bundle; this controller starts the native
/// viewport on the first slot report and keeps that slot aligned with the window.
/// </summary>
public sealed class EditorShellController
{
    private static readonly JsonSerializerOptions SimulationPayloadOptions = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly object _gate = new();
    private readonly Func<Point> _clientOrigin;
    private readonly Action _startViewport;
    private readonly Action<ViewportPlacement> _applyPlacement;
    private readonly Action _onClosing;
    private readonly Action<bool>? _setViewportOccluded;
    private readonly Action? _onReturnToLauncher;
    private readonly Action? _restoreViewport;
    private readonly ViewportSimulationState _simulationState;
    private bool _active;
    private bool _viewportStarted;
    private bool _minimized;
    private bool _closingHandled;
    private ViewportSlotMessage? _lastSlot;

    public EditorShellController(
        Func<Point> clientOrigin,
        Action startViewport,
        Action<ViewportPlacement> applyPlacement,
        Action onClosing,
        ViewportSimulationState? simulationState = null,
        Action<bool>? setViewportOccluded = null,
        Action? onReturnToLauncher = null,
        Action? restoreViewport = null)
    {
        _clientOrigin = clientOrigin ?? throw new ArgumentNullException(nameof(clientOrigin));
        _startViewport = startViewport ?? throw new ArgumentNullException(nameof(startViewport));
        _applyPlacement = applyPlacement ?? throw new ArgumentNullException(nameof(applyPlacement));
        _onClosing = onClosing ?? throw new ArgumentNullException(nameof(onClosing));
        _setViewportOccluded = setViewportOccluded;
        _onReturnToLauncher = onReturnToLauncher;
        _restoreViewport = restoreViewport;
        _simulationState = simulationState ?? ViewportSimulationState.Shared;
    }

    /// <summary>
    /// The native viewport reads this state for editor-only rendering. Production
    /// mode changes arrive through <see cref="SimulationStateBridge"/>; this
    /// controller only exposes the state and parses optional message envelopes.
    /// </summary>
    public ViewportSimulationState SimulationState => _simulationState;

    public bool IsActive
    {
        get
        {
            lock (_gate)
                return _active;
        }
    }

    public void Activate()
    {
        lock (_gate)
            _active = true;
    }

    /// <summary>
    /// Leaves editor mode: the shell navigated back to the launcher page. Slot
    /// startup state resets so the next activation re-runs the first-slot path
    /// (viewport restore) against the fresh editor page.
    /// </summary>
    public void Deactivate()
    {
        lock (_gate)
        {
            _active = false;
            _viewportStarted = false;
            _lastSlot = null;
            _minimized = false;
        }
    }

    public bool TryHandleViewportSlot(string message)
    {
        if (TryHandleSimulationState(message))
            return true;

        if (!ViewportSlotMessage.TryParse(message, out var slot))
            return false;

        // A38 resize diagnostics: the author-reported "viewport stays 1280x720
        // when the main window shrinks below it" needs the slot side observed.
        // Log only on change so a continuous resize does not spam.
        lock (_gate)
        {
            if (_lastSlot is not { } last ||
                last.Width != slot.Width ||
                last.Height != slot.Height)
            {
                Log.Info(
                    $"[ViewportResize] shell reported slot {slot.Width}x{slot.Height} at {slot.X},{slot.Y}",
                    source: "ViewportResize",
                    category: "Viewport",
                    data: new Dictionary<string, object?>
                    {
                        ["width"] = slot.Width,
                        ["height"] = slot.Height,
                    });
            }
        }

        bool startViewport;
        ViewportPlacement? placement = null;
        lock (_gate)
        {
            if (!_active)
                return false;

            _lastSlot = slot;
            startViewport = !_viewportStarted;
            _viewportStarted = true;
            if (!_minimized)
                placement = ViewportPlacement.From(_clientOrigin(), slot);
        }

        if (startViewport)
        {
            _startViewport();
            // A return to the launcher left the native viewport hidden; the
            // first slot of this activation un-hides it (no-op on first start,
            // where no viewport handle exists yet).
            _restoreViewport?.Invoke();
        }

        if (placement is { } target)
            _applyPlacement(target);

        return true;
    }

    /// <summary>
    /// Consumes a webview/native message envelope carrying
    /// <c>SimulationStateChanged</c>. This is a compatibility receiver for callers
    /// that forward bus events through the message pump; it is not the production
    /// event path. In production the native <see cref="EventBus"/> is observed by
    /// <see cref="SimulationStateBridge"/>, which updates the viewport state directly.
    /// </summary>
    public bool TryHandleSimulationState(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetString(root, "type", out var type) ||
                !string.Equals(type, "event", StringComparison.OrdinalIgnoreCase) ||
                !TryGetString(root, "name", out var name) ||
                !string.Equals(name, EditorEventTypes.SimulationStateChanged, StringComparison.OrdinalIgnoreCase) ||
                !TryGetProperty(root, "payload", out var payload) ||
                payload.ValueKind != JsonValueKind.Object ||
                !TryGetString(payload, "mode", out var mode))
            {
                return false;
            }

            var state = new SimulationStateDto(
                mode,
                GetOptionalString(payload, "activeScenePath"),
                GetOptionalString(payload, "snapshotPath"));
            _simulationState.Update(state);
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Consumes a webview message carrying
    /// <c>{"type":"viewport-occlusion","occluded":bool}</c>. The editor shell sends
    /// it while a webview overlay (the ALL TOOLS palette) covers the viewport slot:
    /// the native viewport is an owned top-level window, so CSS z-index can never
    /// raise webview content above it, and the shell must hide the HWND instead.
    /// The bool is forwarded to <see cref="ViewportWindowCoordinator.SetOccluded"/>.
    /// </summary>
    public bool TryHandleViewportOcclusion(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetString(root, "type", out var type) ||
                !string.Equals(type, "viewport-occlusion", StringComparison.OrdinalIgnoreCase) ||
                !root.TryGetProperty("occluded", out var occluded) ||
                occluded.ValueKind != JsonValueKind.True && occluded.ValueKind != JsonValueKind.False)
            {
                return false;
            }

            _setViewportOccluded?.Invoke(occluded.GetBoolean());
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    /// <summary>
    /// Consumes a webview message carrying <c>{"type":"return-to-launcher"}</c>
    /// from the editor shell: the frontend has already dispatched
    /// <c>project.close</c> (session torn down) and asks the host window to
    /// navigate the shared webview back to the launcher page.
    /// </summary>
    public bool TryHandleReturnToLauncher(string message)
    {
        if (string.IsNullOrWhiteSpace(message))
            return false;

        try
        {
            using var document = JsonDocument.Parse(message);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !TryGetString(root, "type", out var type) ||
                !string.Equals(type, "return-to-launcher", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            _onReturnToLauncher?.Invoke();
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    public void RefreshPlacement()
    {
        ViewportPlacement? placement;
        lock (_gate)
        {
            if (!_active || _minimized || _lastSlot is not { } slot)
                return;

            placement = ViewportPlacement.From(_clientOrigin(), slot);
        }

        _applyPlacement(placement.Value);
    }

    public void SetMinimized(bool minimized)
    {
        ViewportPlacement? placement = null;
        lock (_gate)
        {
            if (!_active)
                return;

            _minimized = minimized;
            if (!minimized && _lastSlot is { } slot)
                placement = ViewportPlacement.From(_clientOrigin(), slot);
        }

        if (placement is { } target)
            _applyPlacement(target);
    }

    public void HandleClosing()
    {
        lock (_gate)
        {
            if (!_active || _closingHandled)
                return;

            _closingHandled = true;
            _active = false;
        }

        _onClosing();
    }

    private static bool TryGetString(JsonElement element, string propertyName, out string value)
    {
        value = string.Empty;
        if (!TryGetProperty(element, propertyName, out var property) ||
            property.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        value = property.GetString() ?? string.Empty;
        return value.Length > 0;
    }

    private static string? GetOptionalString(JsonElement element, string propertyName)
        => TryGetProperty(element, propertyName, out var property) &&
           property.ValueKind == JsonValueKind.String
            ? property.GetString()
            : null;

    private static bool TryGetProperty(JsonElement element, string propertyName, out JsonElement value)
    {
        if (element.TryGetProperty(propertyName, out value))
            return true;

        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }
}

/// <summary>
/// Frontend-only view of simulation mode. It snapshots the active game camera so
/// enabling play mode cannot overwrite it; editor panning lives on
/// <see cref="Engine.Core.Runtime.SessionGlobals.EditorCamera"/> instead.
/// </summary>
public sealed class ViewportSimulationState
{
    private readonly object _gate = new();
    private string _mode = SimulationModes.Editor;
    private string? _activeScenePath;
    private string? _snapshotPath;

    /// <summary>
    /// Default instance used by the shell controller and native viewport. Tests can
    /// inject an isolated instance instead.
    /// </summary>
    public static ViewportSimulationState Shared { get; } = new();

    public Camera2D ActiveGameCamera { get; } = new();

    public string Mode
    {
        get
        {
            lock (_gate)
                return _mode;
        }
    }

    public string? ActiveScenePath
    {
        get
        {
            lock (_gate)
                return _activeScenePath;
        }
    }

    public string? SnapshotPath
    {
        get
        {
            lock (_gate)
                return _snapshotPath;
        }
    }

    /// <summary>
    /// Pause is not play: fixed ticks and play-only systems stop while the scene
    /// remains live, matching the frozen WinForms behavior.
    /// </summary>
    public bool PlayModeActive
        => string.Equals(Mode, SimulationModes.Playing, StringComparison.Ordinal);

    public SimulationStateDto Snapshot
    {
        get
        {
            lock (_gate)
                return new SimulationStateDto(_mode, _activeScenePath, _snapshotPath);
        }
    }

    public void Update(SimulationStateDto state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_gate)
        {
            _mode = string.IsNullOrWhiteSpace(state.Mode) ? SimulationModes.Editor : state.Mode;
            _activeScenePath = state.ActiveScenePath;
            _snapshotPath = state.SnapshotPath;
        }
    }

    /// <summary>
    /// Play mode allows every enabled system; editor and paused modes allow only
    /// systems explicitly marked <see cref="GameSystem.UsedInEditor"/>.
    /// </summary>
    /// <remarks>
    /// Staged gate API: no frontend ECS system host calls it yet, so this is the
    /// intended policy, not live system suppression.
    /// </remarks>
    public bool ShouldRunSystem(GameSystem system)
        => system is not null && system.IsEnabled && (PlayModeActive || system.UsedInEditor);
}
