using System;
using System.Collections.Generic;

namespace Engine.Core.Diagnostics;

/// <summary>Identifies one of the independently toggleable engine debug tools.</summary>
public enum DebugTool
{
    /// <summary>Scope profiler + host-loop instrumentation (Tool 1, serves BF24).</summary>
    Profiler = 0,

    /// <summary>In-engine F3 debug overlay (Tool 2).</summary>
    DebugOverlay = 1,

    /// <summary>Per-project test runner driven from the editor (Tool 3).</summary>
    TestRunner = 2,

    /// <summary>Console-first headless smoke pass runner (Tool 4).</summary>
    SmokePass = 3,

    /// <summary>Runtime console bridged through the editor tool bundle (Tool 5).</summary>
    RuntimeConsole = 4,
}

/// <summary>
/// Registry of on/off toggles for the engine's debug tools. Each tool reads
/// its own entry at the point of use, so a disabled tool costs nothing
/// beyond the lookup, and every tool can be enabled or disabled
/// independently — including at runtime via <see cref="SetEnabled"/>.
///
/// Toggle sources, in order:
/// 1. Environment variable at first access (see <see cref="ToggleVariableFor"/>),
///    opt-in style: unset/empty means OFF, an affirmative value turns the
///    tool on (matching <c>DiagnosticSwitches.IsEnabled</c> semantics).
/// 2. <see cref="SetEnabled"/> afterwards (the editor bridge and tests use
///    this; the env seed happens once and is then ignored).
///
/// Holds no state beyond the toggle array and never references anything
/// outside Engine.Core: this is a pure engine-side mechanism, and data the
/// tools collect leaves the engine only via their host readouts.
/// </summary>
public static class DebugTools
{
    private static readonly int _toolCount = Enum.GetValues(typeof(DebugTool)).Length;

    // Plain bool array: bool writes are atomic and per-tool, so readers
    // never see torn state; freshness (not fencing) is what matters here.
    private static readonly bool[] _enabled = new bool[_toolCount];

    private static volatile bool _seeded;

    /// <summary>Whether the tool is currently enabled (lookup at the point of use).</summary>
    public static bool IsEnabled(DebugTool tool)
    {
        EnsureSeeded();
        var index = (int)tool;
        return index >= 0 && index < _toolCount && _enabled[index];
    }

    /// <summary>
    /// Enables or disables a tool at runtime. Takes effect at the tool's
    /// next point-of-use check; already-collected data is not discarded
    /// (each tool resets its own state if it wants to).
    /// </summary>
    public static void SetEnabled(DebugTool tool, bool enabled)
    {
        EnsureSeeded();
        var index = (int)tool;
        if(index >= 0 && index < _toolCount)
            _enabled[index] = enabled;
    }

    /// <summary>Snapshot of every tool's current toggle state (editor readout path).</summary>
    public static IReadOnlyList<(DebugTool Tool, bool Enabled)> Snapshot()
    {
        EnsureSeeded();
        var tools = Enum.GetValues(typeof(DebugTool));
        var list = new List<(DebugTool, bool)>(tools.Length);
        foreach(DebugTool tool in tools)
            list.Add((tool, _enabled[(int)tool]));

        return list;
    }

    /// <summary>Human-readable tool name ("Profiler", "DebugOverlay", ...).</summary>
    public static string NameOf(DebugTool tool) => tool.ToString();

    /// <summary>
    /// The environment variable that seeds a tool's toggle at first access
    /// (<c>TESSERACT2D_TOOL_PROFILER</c>, <c>TESSERACT2D_TOOL_OVERLAY</c>,
    /// <c>TESSERACT2D_TOOL_TEST_RUNNER</c>, <c>TESSERACT2D_TOOL_SMOKE_PASS</c>,
    /// <c>TESSERACT2D_TOOL_RUNTIME_CONSOLE</c>). Exposed for documentation
    /// and diagnostics; toggles are normally read via <see cref="IsEnabled"/>.
    /// </summary>
    public static string ToggleVariableFor(DebugTool tool) => tool switch
    {
        DebugTool.Profiler => "TESSERACT2D_TOOL_PROFILER",
        DebugTool.DebugOverlay => "TESSERACT2D_TOOL_OVERLAY",
        DebugTool.TestRunner => "TESSERACT2D_TOOL_TEST_RUNNER",
        DebugTool.SmokePass => "TESSERACT2D_TOOL_SMOKE_PASS",
        DebugTool.RuntimeConsole => "TESSERACT2D_TOOL_RUNTIME_CONSOLE",
        _ => string.Empty,
    };

    /// <summary>
    /// Reads every toggle's environment variable once, on first use. Later
    /// changes go through <see cref="SetEnabled"/>; the environment is not
    /// re-read afterwards (tests flip toggles via <see cref="SetEnabled"/>
    /// rather than by mutating process environment state).
    /// </summary>
    private static void EnsureSeeded()
    {
        if(_seeded)
            return;

        foreach(DebugTool tool in Enum.GetValues(typeof(DebugTool)))
            _enabled[(int)tool] = IsVariableOn(ToggleVariableFor(tool));

        _seeded = true;
    }

    private static bool IsVariableOn(string variable)
    {
        var raw = Environment.GetEnvironmentVariable(variable);
        return raw is "1" or "true" or "True" or "TRUE";
    }
}
