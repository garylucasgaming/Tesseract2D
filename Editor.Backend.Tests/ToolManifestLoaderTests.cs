using System.Text.Json;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Engine.Core.Utilities;
using Xunit;

namespace Editor.Backend.Tests;

public class ToolManifestLoaderTests
{
    [Fact]
    public void LoadFileMergesViewsJsonIntoDeclarativeManifest()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right",
              "permissions": ["database:read"],
              "commands": ["database.rows.query"],
              "events": ["DatabaseRowsChanged"]
            }
            """);
        temp.WriteViews("""
            {
              "views": [
                { "kind": "button", "label": "Add Item", "command": "database.row.add" },
                { "kind": "list", "source": "database.rows", "refreshOn": ["DatabaseRowsChanged"] }
              ]
            }
            """);

        var manifest = ToolManifestLoader.LoadFile(toolPath);

        Assert.Equal("sample.tool", manifest.Id);
        Assert.Equal("Sample Tool", manifest.Title);
        Assert.Equal(1, manifest.ApiVersion);
        Assert.Equal("declarative", manifest.Surface);
        Assert.Equal("right", manifest.Dock);
        Assert.Equal(new[] { "database:read" }, manifest.Permissions.ToArray());
        Assert.Equal(new[] { "database.rows.query" }, manifest.Commands.ToArray());
        Assert.Equal(new[] { "DatabaseRowsChanged" }, manifest.Events.ToArray());
        Assert.Equal(2, manifest.Views.Count);
        Assert.Equal("button", manifest.Views[0].Kind);
        Assert.Equal("Add Item", manifest.Views[0].Label);
        Assert.Equal("database.row.add", manifest.Views[0].Command);
        Assert.Equal("list", manifest.Views[1].Kind);
        Assert.Equal("database.rows", manifest.Views[1].Source);
        Assert.Equal(new[] { "DatabaseRowsChanged" }, manifest.Views[1].RefreshOn.ToArray());
    }

    [Fact]
    public void LoadFileParsesDefaultGeometry()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "react",
              "dock": "left",
              "defaultGeometry": { "x": 24, "y": 36, "width": 320, "height": 720 }
            }
            """);

        var manifest = ToolManifestLoader.LoadFile(toolPath);

        Assert.Equal(new WindowGeometryDto(24, 36, 320, 720), manifest.DefaultGeometry);
    }

    [Fact]
    public void LoadFileAcceptsPositiveMinimumSize()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "react",
              "dock": "center",
              "minWidth": 720,
              "minHeight": 420
            }
            """);

        var manifest = ToolManifestLoader.LoadFile(toolPath);

        Assert.Equal(720, manifest.MinWidth);
        Assert.Equal(420, manifest.MinHeight);
    }

    [Theory]
    [InlineData("minWidth", 0)]
    [InlineData("minWidth", -1)]
    [InlineData("minHeight", 0)]
    [InlineData("minHeight", -1)]
    public void LoadFileRejectsNonPositiveMinimumSize(string field, int value)
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool($$"""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "react",
              "dock": "center",
              "{{field}}": {{value}}
            }
            """);

        var exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));

        Assert.Contains(toolPath, exception.Message);
        Assert.Contains(field, exception.Message);
    }

    [Fact]
    public void LoadFileRejectsMissingApiVersionWithPathAndReason()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "surface": "declarative",
              "dock": "right"
            }
            """);

        var exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));

        Assert.Contains(toolPath, exception.Message);
        Assert.Contains("apiVersion", exception.Message);
    }

    [Fact]
    public void LoadFileRejectsUnsupportedApiVersionWithPathAndReason()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 2,
              "surface": "declarative",
              "dock": "right"
            }
            """);

        var exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));

        Assert.Contains(toolPath, exception.Message);
        Assert.Contains("apiVersion", exception.Message);
    }

    [Fact]
    public void LoadFileRejectsUnknownSurfaceWithPathAndReason()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "canvas",
              "dock": "right"
            }
            """);

        var exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));

        Assert.Contains(toolPath, exception.Message);
        Assert.Contains("surface", exception.Message);
    }

    [Fact]
    public void LoadFileRejectsUnknownDockWithPathAndReason()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "middle"
            }
            """);

        var exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));

        Assert.Contains(toolPath, exception.Message);
        Assert.Contains("dock", exception.Message);
    }

    [Fact]
    public void MalformedToolJsonThrowsReadableErrorAndStructuredWarning()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("{ this is not valid json !!!");
        LogEntry? received = null;
        void Handler(LogEntry entry)
        {
            if (entry.Source == "ToolManifest")
            {
                received = entry;
            }
        }

        Log.OnLogEntry += Handler;
        InvalidOperationException exception;
        try
        {
            exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));
        }
        finally
        {
            Log.OnLogEntry -= Handler;
        }

        Assert.Contains(toolPath, exception.Message);
        var entry = Assert.IsType<LogEntry>(received);
        Assert.Equal("ToolManifest", entry.Source);
        Assert.Equal("Tools", entry.Category);
        Assert.Equal(LogSeverity.Warning, entry.Severity);
        Assert.NotNull(entry.Data);
        Assert.Equal(toolPath, entry.Data["path"]);
        Assert.False(string.IsNullOrWhiteSpace(entry.Data["error"] as string));
    }

    [Fact]
    public void ReactManifestIgnoresViewsJson()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.react",
              "title": "Sample React Tool",
              "apiVersion": 1,
              "surface": "react",
              "dock": "center"
            }
            """);
        temp.WriteViews("""
            {
              "views": [
                { "kind": "not-a-supported-kind", "label": "documentation only" }
              ]
            }
            """);

        var manifest = ToolManifestLoader.LoadFile(toolPath);

        Assert.Equal("react", manifest.Surface);
        Assert.Empty(manifest.Views);
    }

    [Fact]
    public void ContributedCommandsAreShapeValidatedAndPreservedWithoutExecution()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right",
              "contributes": {
                "commands": [
                  {
                    "id": "sample.count-items",
                    "commandApiVersion": 1,
                    "handler": "./commands/count-items.dll",
                    "input": { "type": "object" },
                    "emits": ["SampleDataChanged"],
                    "permissions": ["database:read"]
                  }
                ]
              }
            }
            """);

        var manifest = ToolManifestLoader.LoadFile(toolPath);

        var contributed = Assert.Single(manifest.ContributedCommands);
        Assert.Equal("sample.count-items", contributed.Id);
        Assert.Equal(1, contributed.CommandApiVersion);
        Assert.Equal("./commands/count-items.dll", contributed.Handler);
        Assert.Equal(JsonValueKind.Object, contributed.Input.ValueKind);
        Assert.Equal(new[] { "SampleDataChanged" }, contributed.Emits.ToArray());
        Assert.Equal(new[] { "database:read" }, contributed.Permissions.ToArray());
    }

    [Fact]
    public void ContributedCommandWithWrongCommandApiVersionIsRejected()
    {
        using var temp = new TempToolDirectory();
        var toolPath = temp.WriteTool("""
            {
              "id": "sample.tool",
              "title": "Sample Tool",
              "apiVersion": 1,
              "surface": "declarative",
              "dock": "right",
              "contributes": {
                "commands": [
                  {
                    "id": "sample.count-items",
                    "commandApiVersion": 2,
                    "handler": "./commands/count-items.dll",
                    "input": { "type": "object" },
                    "emits": [],
                    "permissions": []
                  }
                ]
              }
            }
            """);

        var exception = Assert.Throws<InvalidOperationException>(() => ToolManifestLoader.LoadFile(toolPath));

        Assert.Contains(toolPath, exception.Message);
        Assert.Contains("commandApiVersion", exception.Message);
    }

    private sealed class TempToolDirectory : IDisposable
    {
        public TempToolDirectory()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-manifest-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Root);
        }

        public string Root { get; }

        public string WriteTool(string json)
        {
            var path = Path.Combine(Root, "tool.json");
            File.WriteAllText(path, json);
            return path;
        }

        public void WriteViews(string json)
            => File.WriteAllText(Path.Combine(Root, "views.json"), json);

        public void Dispose()
        {
            if (Directory.Exists(Root))
            {
                Directory.Delete(Root, recursive: true);
            }
        }
    }
}
