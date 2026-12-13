# T2D.Cli — `t2d`

Standalone CLI + MCP bridge for driving the [Tesseract2D](../README.md) editor
through its local AI command pipe (`t2d-editor-ai-bridge`, a JSON-lines named
pipe served by `Editor.Backend/Ai/AiCommandHost.cs`).

**Pure pipe client** — zero references into this repo. The only contract with
the editor is the wire protocol, so the tool can be packaged and installed on
its own. Scope is the editor's 2D command surface; nothing engine-side.

## Install

The tool packs as a dotnet global tool (`PackAsTool`, command name `t2d`):

```sh
dotnet pack T2D.Cli/T2D.Cli.csproj -c Release
dotnet tool install --global --add-source T2D.Cli/bin/Release T2D.Cli
# reinstalling a new build:
dotnet tool update --global --add-source T2D.Cli/bin/Release T2D.Cli
```

Without packaging, every verb also works via `dotnet run --project T2D.Cli -- <verb> …`.

## Trust note

The bridge pipe is **local-machine only and unauthenticated**: any process on
the machine may connect and mutate the open project. Treat `t2d` the way you
treat the editor itself — run it only when you trust the local user account.
The editor can opt out entirely by setting `T2D_DISABLE_AI_BRIDGE=1` (the
editor then never listens, and `t2d doctor` reports that as a connect failure).
Scene-mutating commands additionally respect the editor's editor-mode guard.

## Verbs

The editor must be running for every verb (`t2d doctor` tells you when it
is not). Diagnostics go to stderr, data to stdout.

| Verb | What it does |
| --- | --- |
| `t2d doctor` | Checks pipe connectable, `command.describe` reachable, project open; prints a summary. |
| `t2d describe [prefix]` | Prints the command list (`id\ttitle\tflags`) filtered by id prefix, from `command.describe`. |
| `t2d dispatch <commandId> [jsonInput]` | One-shot dispatch; prints the raw output JSON (or failure envelope) to stdout; nonzero exit on failure. |
| `t2d manifest [--out path]` | Writes a JSON manifest of the full command surface (id, title, mutability, input schema) for offline agent discovery. Default: `./t2d-command-manifest.json`. |
| `t2d mcp-config` | Prints ready-to-paste MCP client config snippets. |
| `t2d serve-mcp` | Runs the MCP stdio server (below). Runs indefinitely; stdout carries only MCP frames. |

Exit codes (mirroring `tools/smoke/SmokePass`): `0` ok · `1` bad arguments ·
`2` editor bridge unreachable · `3` command/check failed.

## MCP setup

`t2d serve-mcp` speaks the Model Context Protocol over stdio using the official
[`ModelContextProtocol`](https://github.com/modelcontextprotocol/csharp-sdk)
C# SDK. Point any MCP client at it:

```json
{
  "mcpServers": {
    "t2d": { "command": "t2d", "args": ["serve-mcp"] }
  }
}
```

or `opencode mcp add t2d -- t2d serve-mcp` / `claude mcp add t2d -- t2d serve-mcp`.

The server is a thin layer over the pipe:

- At startup it calls `command.describe` once and caches the catalog.
- **Curated tools** (scene_list, entity_add, property_set, map_create,
  build_jobs_start, …) map typed arguments onto the exact input shapes the
  editor commands expect. A curated tool is served only when its backing
  command id is present in the catalog, so the surface degrades gracefully on
  older editor builds.
- **Generic passthrough** `t2d_dispatch(commandId, input)` dispatches any
  command (unknown ids get close-match suggestions), `t2d_batch(requests)`
  runs several commands in one call, and `command_describe` lists the catalog.
- If the editor is offline at startup, only the generic tools are served and
  their descriptions say so; restart the server after starting the editor.

All server diagnostics go to stderr; stdout is protocol-only.

## Tests

`T2D.Cli.Tests` (xunit) covers the protocol framing with an in-proc fake pipe
server: id correlation, ok/error parsing, the 2 MB line cap in both
directions, and the "editor not running" / "bridge disabled" cases.

```sh
dotnet test T2D.Cli.Tests/T2D.Cli.Tests.csproj
```
