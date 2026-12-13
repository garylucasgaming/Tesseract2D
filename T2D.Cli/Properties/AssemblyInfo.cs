using System.Runtime.CompilerServices;

// The protocol is covered by an in-proc fake bridge server in T2D.Cli.Tests,
// which needs the internal pipe helpers (Json, BridgeConnect).

[assembly: InternalsVisibleTo("T2D.Cli.Tests")]
