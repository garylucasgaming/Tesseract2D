using Xunit;

namespace Engine.Frontend.Tests;

/// <summary>
/// Guards the React shell against a late tools.list response overwriting a newer
/// tool-chip state after a native tool close or reopen.
/// </summary>
public class EditorShellCloseRaceTests
{
    [Fact]
    public void RefreshToolsIgnoresStaleToolsListResponses()
    {
        var source = ReadEditorShell();

        Assert.Contains("const refreshRequestRef = useRef(0);", source, StringComparison.Ordinal);
        Assert.Contains("const request = ++refreshRequestRef.current;", source, StringComparison.Ordinal);
        Assert.Contains("if (request !== refreshRequestRef.current) return;", source, StringComparison.Ordinal);
        Assert.Matches(
            @"const refreshTools = useCallback\(async \(\) => \{[\s\S]*?const request = \+\+refreshRequestRef\.current;[\s\S]*?await sendCommand\('tools\.list'\);[\s\S]*?if \(request !== refreshRequestRef\.current\) return;[\s\S]*?setTools",
            source);
    }

    [Fact]
    public void InitialLoadUsesTheSameSequenceAndToolClosedStillRefreshes()
    {
        var source = ReadEditorShell();

        Assert.Matches(
            @"useEffect\(\(\) => \{[\s\S]*?const request = \+\+refreshRequestRef\.current;[\s\S]*?if \(!active \|\| request !== refreshRequestRef\.current\) return;[\s\S]*?setTools",
            source);
        Assert.Contains(
            "if (envelope.name === 'ToolsReloaded' || envelope.name === 'ToolClosed')",
            source,
            StringComparison.Ordinal);
        Assert.Contains("refreshTools().catch((failure) => setError(failure.message));", source, StringComparison.Ordinal);
    }

    private static string ReadEditorShell()
        => File.ReadAllText(Path.Combine(
            RepositoryRoot, "Engine.Frontend", "frontend", "src", "components", "EditorShell.jsx"));

    private static string RepositoryRoot
    {
        get
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
            {
                root = root.Parent;
            }

            Assert.NotNull(root);
            return root!.FullName;
        }
    }
}
