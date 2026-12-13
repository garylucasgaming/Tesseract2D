namespace SmokePass;

/// <summary>
/// Exit codes for the smoke pass runner. Kept distinct so a CI job can tell
/// "bad invocation" from "the game actually logged errors" later.
/// </summary>
internal static class ExitCodes
{
    /// <summary>Smoke pass succeeded.</summary>
    public const int Success = 0;

    /// <summary>Invalid or missing command-line arguments.</summary>
    public const int BadArgs = 1;

    /// <summary>Project or scene could not be prepared/booted (bad path, manifest, load).</summary>
    public const int BootFailure = 2;

    /// <summary>One or more Error-severity log entries were emitted during the run.</summary>
    public const int LogErrors = 3;

    /// <summary>The optional --roundtrip serialization check failed.</summary>
    public const int RoundTripFailure = 4;
}
