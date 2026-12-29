using System.Net;
using Engine.Core.Utilities;
using Engine.Networking.Session;
using Engine.Networking.Transport;

// NAT punch introducer for ArenaShooter's internet-play path.
// Binds one UDP socket (default 27016), logs host registrations and client
// punch requests/introductions at INFO, and runs until Ctrl+C / process kill.
var (port, advertiseHost) = ParseOptions(args, out var parseError);
if (parseError != null)
{
    Console.Error.WriteLine($"[PunchServer] {parseError}");
    Console.Error.WriteLine("Usage: PunchServer [--port <udp-port>] [--advertise-host <public-ip:port>]");
    return 2;
}

Log.OnLogMessage += (_, formatted) => Console.WriteLine(formatted);
Console.WriteLine($"[PunchServer] Starting NAT punch introducer on UDP {port}");
if (advertiseHost != null)
{
    Console.WriteLine(
        $"[PunchServer] Advertising public host endpoint {advertiseHost} for host registrations from private addresses");
}
Console.WriteLine($"[PunchServer] Stop with Ctrl+C (or kill this process).");

var transport = new LiteNetLibTransport();
try
{
    transport.StartNatPunchServer(port, advertiseHost);
}
catch (Exception exception)
{
    Log.Error($"[PunchServer] Could not bind UDP {port}: {exception.Message}");
    return 1;
}

using var stop = new ManualResetEventSlim(false);
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    stop.Set();
};
AppDomain.CurrentDomain.ProcessExit += (_, _) => stop.Set();
AppDomain.CurrentDomain.UnhandledException += (_, eventArgs) =>
    Log.Error($"[PunchServer] Unhandled exception: {eventArgs.ExceptionObject}");

Log.Info($"[PunchServer] Ready — listening for host registrations and client punch requests on UDP {port}");
try
{
    while (!stop.IsSet)
    {
        transport.Poll();
        stop.Wait(10);
    }
}
catch (Exception exception)
{
    Log.Error($"[PunchServer] Poll loop failed: {exception}");
    return 1;
}
finally
{
    try
    {
        transport.Shutdown();
    }
    catch (Exception exception)
    {
        Log.Warning($"[PunchServer] Shutdown warning: {exception.Message}");
    }
    Log.Info("[PunchServer] Stopped.");
}
return 0;

static (int Port, IPEndPoint? AdvertiseHost) ParseOptions(string[] args, out string? error)
{
    error = null;
    var port = MultiplayerLauncher.DefaultPunchServerPort;
    var portSet = false;
    IPEndPoint? advertiseHost = null;

    for (var i = 0; i < args.Length; i++)
    {
        var arg = args[i];
        string? portRaw = null;
        string? advertiseRaw = null;
        if (arg is "--port" or "-p")
        {
            if (i + 1 >= args.Length)
            {
                error = $"{arg} needs a port number.";
                return (0, null);
            }
            portRaw = args[++i];
        }
        else if (arg.StartsWith("--port=", StringComparison.OrdinalIgnoreCase))
        {
            portRaw = arg["--port=".Length..];
        }
        else if (arg.Equals("--advertise-host", StringComparison.OrdinalIgnoreCase))
        {
            if (i + 1 >= args.Length)
            {
                error = $"{arg} needs an ip:port value.";
                return (0, null);
            }
            advertiseRaw = args[++i];
        }
        else if (arg.StartsWith("--advertise-host=", StringComparison.OrdinalIgnoreCase))
        {
            advertiseRaw = arg["--advertise-host=".Length..];
        }
        else if (!arg.StartsWith("-", StringComparison.Ordinal) && !portSet)
        {
            // Legacy positional port form.
            portRaw = arg;
        }
        else
        {
            error = $"Unknown argument '{arg}'.";
            return (0, null);
        }

        if (portRaw is not null)
        {
            if (portSet)
            {
                error = "The port was specified more than once.";
                return (0, null);
            }
            if (!int.TryParse(portRaw, out port) || port is < 1 or > 65535)
            {
                error = $"Invalid UDP port '{portRaw}' (expected 1-65535).";
                return (0, null);
            }
            portSet = true;
        }

        if (advertiseRaw is not null)
        {
            if (advertiseHost is not null)
            {
                error = "--advertise-host was specified more than once.";
                return (0, null);
            }
            if (!IPEndPoint.TryParse(advertiseRaw, out var parsed)
                || parsed.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork
                || parsed.Port is < 1 or > 65535)
            {
                error = $"Invalid --advertise-host value '{advertiseRaw}' (expected IPv4 ip:port, e.g. 203.0.113.7:27015).";
                return (0, null);
            }
            advertiseHost = parsed;
        }
    }

    return (port, advertiseHost);
}
