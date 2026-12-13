using SmokePass;

if(args.Length == 0 || args.Contains("--help") || args.Contains("-h"))
{
    Console.WriteLine(SmokeOptions.Usage());
    return args.Length == 0 ? ExitCodes.BadArgs : ExitCodes.Success;
}

var options = SmokeOptions.TryParse(args, message => Console.Error.WriteLine(message));
if(options == null)
{
    Console.Error.WriteLine();
    Console.Error.WriteLine(SmokeOptions.Usage());
    return ExitCodes.BadArgs;
}

Console.WriteLine($"[smoke] project : {Path.GetFullPath(options.ProjectRoot)}");
Console.WriteLine($"[smoke] frames  : {options.Frames} (fixed 1/60s step)");
Console.WriteLine($"[smoke] roundtrip: {(options.RoundTrip ? "on" : "off")}");

SmokeResult result;
try
{
    result = new SmokeRunner().Run(options);
}
catch(Exception exception)
{
    Console.Error.WriteLine($"[smoke] FAIL — setup failed: {exception.Message}");
    return ExitCodes.BootFailure;
}

Console.WriteLine($"[smoke] scratch : {result.ScratchPath}");
Console.WriteLine($"[smoke] scene   : {result.ScenePath}");
Console.WriteLine($"[smoke] frames run: {result.Frames}");

if(!result.Passed)
{
    Console.Error.WriteLine($"[smoke] FAIL — {result.FailureReason}");
    foreach(var entry in result.LogErrors.Take(20))
        Console.Error.WriteLine($"[smoke]   [error] {entry.Source}/{entry.Category}: {entry.Message}");
    if(result.LogErrors.Count > 20)
        Console.Error.WriteLine($"[smoke]   ... and {result.LogErrors.Count - 20} more Error entries.");

    return result.Failure switch
    {
        SmokeFailure.LogErrors => ExitCodes.LogErrors,
        SmokeFailure.RoundTrip => ExitCodes.RoundTripFailure,
        _ => ExitCodes.BootFailure,
    };
}

Console.WriteLine("[smoke] PASS — no Error-severity log entries.");
return ExitCodes.Success;
