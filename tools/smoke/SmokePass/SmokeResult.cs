namespace SmokePass;

/// <summary>Why a smoke run failed (drives the exit code).</summary>
internal enum SmokeFailure
{
    None,

    /// <summary>The project copy, manifest, scene load or frame run failed.</summary>
    Boot,

    /// <summary>Error-severity log entries were emitted during the run.</summary>
    LogErrors,

    /// <summary>The optional --roundtrip serialization check failed.</summary>
    RoundTrip,
}

/// <summary>
/// Result of one smoke pass.
/// </summary>
internal sealed record SmokeResult(
    bool Passed,
    SmokeFailure Failure,
    string FailureReason,
    IReadOnlyList<Engine.Core.Utilities.LogEntry> LogErrors,
    string ScratchPath,
    string ScenePath,
    int Frames);
