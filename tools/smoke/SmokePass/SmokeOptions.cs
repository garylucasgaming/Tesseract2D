namespace SmokePass;

/// <summary>
/// Parsed command-line surface of the smoke pass runner:
///   --project &lt;path&gt;    (required) saved project root to smoke-test.
///   --scene &lt;name&gt;      (optional) scene name or project-relative path;
///                       defaults to the project's startup scene
///                       (ProjectLayout.GetStartupScenePath).
///   --frames &lt;N&gt;        (optional) fixed frames to run; default 60.
///   --roundtrip         (optional) also serialize + reload the scene.
///   --scratch &lt;dir&gt;     (optional) exact scratch directory to copy the
///                       project into; defaults to
///                       artifacts/smoke-scratch/&lt;project&gt;-&lt;timestamp&gt;
///                       under the current working directory.
/// </summary>
internal sealed record SmokeOptions(
    string ProjectRoot,
    string? Scene,
    int Frames,
    bool RoundTrip,
    string? ScratchDir)
{
    public const int DefaultFrames = 60;

    /// <summary>Parses args; returns null (with a message printed) on bad input.</summary>
    public static SmokeOptions? TryParse(string[] args, Action<string> writeError)
    {
        string? project = null;
        string? scene = null;
        string? framesValue = null;
        int frames = DefaultFrames;
        bool roundTrip = false;
        string? scratch = null;

        for(var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            switch(arg)
            {
                case "--project":
                    if(!TryValue(args, ref i, arg, writeError, ref project))
                        return null;
                    break;
                case "--scene":
                    if(!TryValue(args, ref i, arg, writeError, ref scene))
                        return null;
                    break;
                case "--frames":
                    if(!TryValue(args, ref i, arg, writeError, ref framesValue))
                        return null;
                    if(!int.TryParse(framesValue, out frames) || frames <= 0)
                    {
                        writeError($"--frames must be a positive integer, got '{framesValue}'.");
                        return null;
                    }
                    break;
                case "--roundtrip":
                    roundTrip = true;
                    break;
                case "--scratch":
                    if(!TryValue(args, ref i, arg, writeError, ref scratch))
                        return null;
                    break;
                case "--help":
                case "-h":
                    // Caller handles help printing; signal "not a run".
                    return null;
                default:
                    writeError($"Unknown argument '{arg}'.");
                    return null;
            }
        }

        if(string.IsNullOrWhiteSpace(project))
        {
            writeError("--project <path> is required (path to a saved project root).");
            return null;
        }

        return new SmokeOptions(project, scene, frames, roundTrip, scratch);
    }

    private static bool TryValue(
        string[] args,
        ref int index,
        string flag,
        Action<string> writeError,
        ref string? value)
    {
        if(index + 1 >= args.Length)
        {
            writeError($"{flag} expects a value.");
            return false;
        }

        value = args[++index];
        return true;
    }

    public static string Usage() =>
        """
        Smoke Pass — headless smoke-test runner for saved Tesseract2D projects.

        Usage:
          dotnet run --project tools/smoke/SmokePass -- --project <path> [options]

        Options:
          --project <path>   (required) Path to a saved project root. The project is
                             copied to a scratch directory before booting; the
                             original is never touched.
          --scene <name>     Scene name or project-relative path. Defaults to the
                             project's startup scene (manifest startup scene,
                             then registered scenes, then Main.scene).
          --frames <N>       Number of fixed frames to run. Default 60.
          --roundtrip        Also serialize the loaded scene and reload it from
                             disk, failing on load errors.
          --scratch <dir>    Exact scratch directory to copy the project into
                             (created/overwritten). Default:
                             artifacts/smoke-scratch/<project>-<timestamp>.

        Exit codes: 0 pass, 1 bad args, 2 boot failure, 3 error-severity log
        entries, 4 round-trip failure.
        """;
}
