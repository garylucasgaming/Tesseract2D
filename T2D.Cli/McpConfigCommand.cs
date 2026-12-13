namespace T2D.Cli;

/// <summary>
/// <c>t2d mcp-config</c>: prints ready-to-paste MCP client configuration
/// snippets for the <c>t2d serve-mcp</c> stdio server.
/// </summary>
internal static class McpConfigCommand
{
    public static int Run()
    {
        Console.WriteLine(
            """
            # Claude Code / Claude Desktop — .mcp.json (project) or claude_desktop_config.json
            {
              "mcpServers": {
                "t2d": {
                  "command": "t2d",
                  "args": [ "serve-mcp" ]
                }
              }
            }

            # opencode (one-liner)
            opencode mcp add t2d -- t2d serve-mcp

            # Claude Code CLI (one-liner)
            claude mcp add t2d -- t2d serve-mcp

            # Notes:
            #   - `t2d` must resolve on PATH (dotnet tool install --global T2D.Cli, or a shim next to your PATH).
            #   - The MCP server is a thin pipe client: the Tesseract2D editor must be running,
            #     otherwise only t2d_dispatch is served (curated tools are filtered until the
            #     editor answers command.describe).
            #   - All server diagnostics go to stderr; stdout is reserved for MCP protocol frames.
            """);
        return ExitCodes.Success;
    }
}
