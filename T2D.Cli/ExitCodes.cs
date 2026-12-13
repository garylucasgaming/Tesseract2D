namespace T2D.Cli;

/// <summary>
/// Exit codes for <c>t2d</c>, mirroring the SmokePass tool's scheme so a CI
/// job can tell "bad invocation" from "the editor is not reachable".
/// </summary>
internal static class ExitCodes
{
    /// <summary>Command succeeded (or, for doctor, every check passed).</summary>
    public const int Success = 0;

    /// <summary>Invalid or missing command-line arguments.</summary>
    public const int BadArgs = 1;

    /// <summary>The editor AI bridge is not reachable (editor not running or bridge disabled).</summary>
    public const int BridgeUnavailable = 2;

    /// <summary>The bridge is reachable but a command failed or a check did not pass.</summary>
    public const int CommandFailed = 3;
}
