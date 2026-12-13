using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace T2D.Cli.Mcp;

/// <summary>
/// <c>t2d serve-mcp</c>: the MCP stdio server. Runs indefinitely on
/// stdin/stdout; all diagnostics go to stderr because stdout is reserved for
/// MCP protocol frames. Built on the official ModelContextProtocol SDK's
/// hosting pattern (Microsoft.Extensions.Hosting + stdio transport).
/// </summary>
internal static class T2dMcpServer
{
    public static async Task<int> RunAsync(string[] args, CancellationToken cancellation)
    {
        var builder = Host.CreateApplicationBuilder(args);

        // Route ALL logging to stderr: the MCP transport owns stdout.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(consoleLogOptions =>
        {
            consoleLogOptions.LogToStandardErrorThreshold = LogLevel.Trace;
        });

        var bridge = ToolBridge.Connect();
        builder.Services.AddSingleton(bridge);
        builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new Implementation
                {
                    Name = "t2d",
                    Title = "Tesseract2D Editor Bridge",
                    Version = typeof(T2dMcpServer).Assembly.GetName().Version?.ToString() ?? "0.0.0",
                };
            })
            .WithStdioServerTransport()
            .WithTools(ToolCatalog.Build(bridge));

        await builder.Build().RunAsync(cancellation).ConfigureAwait(false);
        return ExitCodes.Success;
    }
}
