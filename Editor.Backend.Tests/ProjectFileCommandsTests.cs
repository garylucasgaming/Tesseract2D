using System.Diagnostics;
using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Files;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the Task 8 project folder browser bridge. Every path in a
/// DTO must be project-relative, every write must stay inside the session-owned
/// project root, deletion must go through the recycle-bin abstraction, and no
/// test command may create or edit an .mgcb file.
/// </summary>
public sealed class ProjectFileCommandsTests
{
    private static readonly string[] ApprovedCommandIds =
    {
        "files.list",
        "files.createFolder",
        "files.createFile",
        "files.delete",
        "files.import",
        "files.rename",
        "files.open",
        "files.reveal",
    };

    private static readonly string[] ForbiddenCommandIds =
    {
        "files.move",
        "files.createTemplate",
    };

    private static readonly string[] MgcbCommandFragments =
    {
        "/mgcb", "MGCB", "BuildContent.targets", "MockGame",
    };

    [Fact]
    public async Task FilesListReturnsProjectRelativePathsAndContentRootClassification()
    {
        using var fixture = new FileFixture();
        fixture.Write("notes.txt", "root note");
        fixture.Write("Content/Assets/Scenes/Level.scene", "scene");
        fixture.Write("Content/Assets/Databases/Tiles.data", "tiles");
        fixture.Write("Source/FilesFixture.Gameplay/Game.cs", "class Game {}");
        fixture.Write("Content/Bin/Content/Assets/Textures/logo.xnb", "xnb");

        var rootResult = await fixture.DispatchAsync("files.list", new { relativePath = "" });
        var assetsResult = await fixture.DispatchAsync("files.list", new { relativePath = "Content/Assets" });
        var binResult = await fixture.DispatchAsync("files.list", new { relativePath = "Content/Bin/Content/Assets/Textures" });
        var sourceResult = await fixture.DispatchAsync("files.list", new { relativePath = "Source/FilesFixture.Gameplay" });

        Assert.True(rootResult.Success, FailureMessage(rootResult));
        Assert.True(assetsResult.Success, FailureMessage(assetsResult));
        Assert.True(binResult.Success, FailureMessage(binResult));
        Assert.True(sourceResult.Success, FailureMessage(sourceResult));
        Assert.Empty(rootResult.Events);
        Assert.Empty(assetsResult.Events);
        var rootDto = Deserialize<ProjectFileListDto>(rootResult.Output);
        var assetsDto = Deserialize<ProjectFileListDto>(assetsResult.Output);
        var binDto = Deserialize<ProjectFileListDto>(binResult.Output);
        var sourceDto = Deserialize<ProjectFileListDto>(sourceResult.Output);
        Assert.Equal(string.Empty, rootDto.RelativePath);
        Assert.Equal("Content/Assets", assetsDto.RelativePath);
        var rootEntries = rootDto.Entries.ToList();
        var assetsEntries = assetsDto.Entries.ToList();
        Assert.Contains(binDto.Entries, item =>
            item.Path == "Content/Bin/Content/Assets/Textures/logo.xnb" && item.ContentRoot == "Bin");
        Assert.Contains(sourceDto.Entries, item =>
            item.Path == "Source/FilesFixture.Gameplay/Game.cs" && item.ContentRoot == "Source");
        Assert.Contains(rootEntries, item =>
            item.Path == "notes.txt" && item.Name == "notes.txt" &&
            item.Kind == "file" && item.ContentRoot == "Project");
        Assert.Contains(rootEntries, item =>
            item.Path == "Source" && item.Kind == "folder" && item.ContentRoot == "Source");
        Assert.Contains(assetsEntries, item =>
            item.Path == "Content/Assets/Scenes" && item.Kind == "folder" && item.ContentRoot == "Scenes");
        Assert.Contains(assetsEntries, item =>
            item.Path == "Content/Assets/Databases" && item.Kind == "folder" && item.ContentRoot == "Databases");
        Assert.All(rootEntries.Concat(assetsEntries), item =>
        {
            Assert.False(Path.IsPathRooted(item.Path));
            Assert.DoesNotContain('\\', item.Path);
            Assert.DoesNotContain(fixture.Root, item.Path, StringComparison.OrdinalIgnoreCase);
            Assert.False(string.IsNullOrWhiteSpace(item.ContentRoot));
        });
        Assert.DoesNotContain(fixture.Root, rootResult.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(fixture.Root, assetsResult.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FilesListScopesToARequestedProjectRelativeDirectory()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Textures/logo.png", "png");
        fixture.Write("Content/Assets/Scenes/Main.scene", "scene");

        var result = await fixture.DispatchAsync("files.list", new { relativePath = "Content/Assets" });

        Assert.True(result.Success, FailureMessage(result));
        var dto = Deserialize<ProjectFileListDto>(result.Output);
        Assert.Equal("Content/Assets", dto.RelativePath);
        Assert.All(dto.Entries, item => Assert.Equal(2, item.Path.Count(character => character == '/')));
        Assert.Contains(dto.Entries, item => item.Path == "Content/Assets/Textures" && item.Kind == "folder");
        Assert.Contains(dto.Entries, item => item.Path == "Content/Assets/Scenes" && item.Kind == "folder");
        Assert.DoesNotContain(dto.Entries, item => item.Path.EndsWith(".png", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task CreateFolderCreatesCanonicalDirectoryAndEmitsProjectFilesChanged()
    {
        using var fixture = new FileFixture();
        var relativePath = "Content/Assets/Levels";

        var result = await fixture.DispatchAsync("files.createFolder", new { relativePath });

        Assert.True(result.Success, FailureMessage(result));
        Assert.True(Directory.Exists(Path.Combine(fixture.Root, "Content", "Assets", "Levels")));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal(relativePath, mutation.Path);
        Assert.Equal("folder", mutation.Kind);
        Assert.Equal("Assets", mutation.ContentRoot);
        Assert.DoesNotContain(fixture.Root, result.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        Assert.DoesNotContain(result.Events, item => item.Type == EditorEventTypes.DirtyStateChanged);
    }

    [Fact]
    public async Task FilesPreviewReturnsImageDataUrlForPngAndJpeg()
    {
        using var fixture = new FileFixture();
        var pngBytes = new byte[]
        {
            0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 1, 2, 3, 4,
        };
        var jpegBytes = new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 1, 2, 3 };
        File.WriteAllBytes(Path.Combine(fixture.Root, "Content", "Assets", "Textures", "logo.png"), pngBytes);
        File.WriteAllBytes(Path.Combine(fixture.Root, "Content", "Assets", "Textures", "photo.jpg"), jpegBytes);

        var png = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Textures/logo.png" });
        var jpeg = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Textures/photo.jpg" });

        Assert.True(png.Success, FailureMessage(png));
        var pngDto = Deserialize<FilePreviewDto>(png.Output);
        Assert.Equal("image", pngDto.Kind);
        Assert.Equal("data:image/png;base64," + Convert.ToBase64String(pngBytes), pngDto.Content);
        Assert.Null(pngDto.Issue);

        Assert.True(jpeg.Success, FailureMessage(jpeg));
        var jpegDto = Deserialize<FilePreviewDto>(jpeg.Output);
        Assert.Equal("image", jpegDto.Kind);
        Assert.Equal("data:image/jpeg;base64," + Convert.ToBase64String(jpegBytes), jpegDto.Content);
    }

    [Fact]
    public async Task FilesPreviewReturnsTextContentWithSizeCap()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Scripts/Hero.cs", "public class Hero { }");

        var result = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Scripts/Hero.cs" });

        Assert.True(result.Success, FailureMessage(result));
        var dto = Deserialize<FilePreviewDto>(result.Output);
        Assert.Equal("text", dto.Kind);
        Assert.Equal("public class Hero { }", dto.Content);
        Assert.Null(dto.Issue);
    }

    [Fact]
    public async Task FilesPreviewReportsUnsupportedAndMissingFiles()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Audio/beep.wav", "audio-bytes");

        var unsupported = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Audio/beep.wav" });
        var missing = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Textures/Missing.png" });

        Assert.True(unsupported.Success, FailureMessage(unsupported));
        var unsupportedDto = Deserialize<FilePreviewDto>(unsupported.Output);
        Assert.Equal("unsupported", unsupportedDto.Kind);
        Assert.Null(unsupportedDto.Content);

        Assert.False(missing.Success);
        Assert.Equal(CommandErrors.CommandFailed, missing.Error);
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FilesPreviewRejectsOverCapFilesWithoutReadingThem()
    {
        using var fixture = new FileFixture();
        var oversized = new string('a', 256 * 1024 + 1);
        fixture.Write("Content/Assets/Textures/big.png", oversized);
        fixture.Write("Content/Assets/Scripts/big.cs", oversized);

        var overCapImage = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Textures/big.png" });
        var overCapText = await fixture.DispatchAsync("files.preview", new { relativePath = "Content/Assets/Scripts/big.cs" });

        Assert.True(overCapImage.Success, FailureMessage(overCapImage));
        var imageDto = Deserialize<FilePreviewDto>(overCapImage.Output);
        Assert.Equal("image", imageDto.Kind);
        Assert.Null(imageDto.Content);
        Assert.Equal("file-exceeds-256KB", imageDto.Issue);

        Assert.True(overCapText.Success, FailureMessage(overCapText));
        var textDto = Deserialize<FilePreviewDto>(overCapText.Output);
        Assert.Equal("text", textDto.Kind);
        Assert.Null(textDto.Content);
        Assert.Equal("file-exceeds-256KB", textDto.Issue);
    }

    [Fact]
    public async Task ProjectOpenCodeLaunchesTheSolutionWhenPresent()
    {
        using var fixture = new FileFixture();
        var slnPath = Path.Combine(fixture.Root, "FilesFixture.sln");
        File.WriteAllText(slnPath, "Microsoft Visual Studio Solution File");

        var result = await fixture.DispatchAsync("project.openCode", new { });

        Assert.True(result.Success, FailureMessage(result));
        var launch = Assert.Single(fixture.Launches);
        Assert.Equal(slnPath, launch.FileName);
        Assert.True(launch.UseShellExecute);
        var dto = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal("FilesFixture.sln", dto.Path);
        Assert.DoesNotContain(fixture.Root, result.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ProjectOpenCodeFallsBackToTheGameplayCsproj()
    {
        using var fixture = new FileFixture();
        // Project creation now generates a solution; remove it so the fallback is exercised.
        File.Delete(Path.Combine(fixture.Root, "FilesFixture.sln"));
        var csprojPath = Path.Combine(
            fixture.Root, "Source", "FilesFixture.Gameplay", "FilesFixture.Gameplay.csproj");
        Directory.CreateDirectory(Path.GetDirectoryName(csprojPath)!);
        File.WriteAllText(csprojPath, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var result = await fixture.DispatchAsync("project.openCode", new { });

        Assert.True(result.Success, FailureMessage(result));
        var launch = Assert.Single(fixture.Launches);
        Assert.Equal(csprojPath, launch.FileName);
        var dto = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal("Source/FilesFixture.Gameplay/FilesFixture.Gameplay.csproj", dto.Path);
    }

    [Fact]
    public async Task ProjectOpenCodeFailsHonestlyWithoutAnyCodeProject()
    {
        using var fixture = new FileFixture();
        // Project creation now generates a solution and projects; remove them so there
        // is genuinely no code project to open.
        File.Delete(Path.Combine(fixture.Root, "FilesFixture.sln"));
        Directory.Delete(Path.Combine(fixture.Root, "Source"), recursive: true);

        var result = await fixture.DispatchAsync("project.openCode", new { });

        Assert.False(result.Success);
        Assert.Equal(CommandErrors.CommandFailed, result.Error);
        Assert.Empty(fixture.Launches);
    }

    [Fact]
    public async Task FilesOpenFallsBackToExplorerRevealWhenNoAssociationExists()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Scripts/Hero.cs", "public class Hero { }");
        fixture.LaunchFailure = request =>
            request.UseShellExecute
                ? new InvalidOperationException("No application is associated with '.cs'")
                : null;

        var result = await fixture.DispatchAsync("files.open", new { relativePath = "Content/Assets/Scripts/Hero.cs" });

        Assert.True(result.Success, FailureMessage(result));
        var launch = Assert.Single(fixture.Launches);
        Assert.Equal("explorer.exe", launch.FileName, StringComparer.OrdinalIgnoreCase);
        Assert.Contains("/select,", launch.Arguments, StringComparison.Ordinal);
        Assert.False(launch.UseShellExecute);

        var dto = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Contains("Could not open", dto.Message, StringComparison.Ordinal);
        Assert.Contains("revealed it in File Explorer instead", dto.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AssetsNavigatePublishesPayloadEventWithCanonicalPath()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Scripts/Hero.cs", "public class Hero { }");

        var result = await fixture.DispatchAsync("assets.navigate", new { relativePath = "Content/Assets/Scripts/Hero.cs" });

        Assert.True(result.Success, FailureMessage(result));
        var published = Assert.Single(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        Assert.Equal("Content/Assets/Scripts/Hero.cs", published.Payload.GetProperty("path").GetString());
        Assert.Equal("navigate", published.Payload.GetProperty("action").GetString());
        Assert.Equal("Content/Assets/Scripts/Hero.cs", result.Output.GetProperty("relativePath").GetString());
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.DirtyStateChanged);

        var traversal = await fixture.DispatchAsync("assets.navigate", new { relativePath = "../../outside" });
        Assert.False(traversal.Success);
    }

    [Fact]
    public async Task PendingNavigateReturnsTheLastTargetOnceAndThenClears()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Scripts/Hero.cs", "public class Hero { }");
        fixture.Write("Content/Assets/Textures/logo.png", "png");

        // No navigation yet: the mount fetch is a clean no-op.
        var empty = await fixture.DispatchAsync("assets.pendingNavigate", new { });
        Assert.True(empty.Success, FailureMessage(empty));
        Assert.Equal(JsonValueKind.Null, empty.Output.GetProperty("relativePath").ValueKind);

        var first = await fixture.DispatchAsync("assets.navigate", new { relativePath = "Content/Assets/Scripts/Hero.cs" });
        var second = await fixture.DispatchAsync("assets.navigate", new { relativePath = "Content/Assets/Textures/logo.png" });
        Assert.True(first.Success, FailureMessage(first));
        Assert.True(second.Success, FailureMessage(second));

        // The browser consumes the latest target on mount, exactly once.
        var pending = await fixture.DispatchAsync("assets.pendingNavigate", new { });
        Assert.True(pending.Success, FailureMessage(pending));
        Assert.Equal("Content/Assets/Textures/logo.png", pending.Output.GetProperty("relativePath").GetString());

        var cleared = await fixture.DispatchAsync("assets.pendingNavigate", new { });
        Assert.Equal(JsonValueKind.Null, cleared.Output.GetProperty("relativePath").ValueKind);
    }

    [Fact]
    public async Task CreateScriptWritesTemplateWithClassNameSubstituted()
    {
        using var fixture = new FileFixture();
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Tesseract2D.sln")))
        {
            root = root.Parent;
        }
        Assert.NotNull(root);
        var template = File.ReadAllText(
            Path.Combine(root!.FullName, "Editor.Backend", "Templates", ".cs", "Script.tmpl"));

        var result = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Script",
            className = "HeroBehaviour",
        });

        Assert.True(result.Success, FailureMessage(result));
        var written = File.ReadAllText(
            Path.Combine(fixture.Root, "Content", "Assets", "Scripts", "HeroBehaviour.cs"));
        Assert.Contains("class HeroBehaviour : ScriptComponent", written, StringComparison.Ordinal);
        Assert.DoesNotContain("{ClassName}", written, StringComparison.Ordinal);
        Assert.Equal(
            template.Replace("{ClassName}", "HeroBehaviour").Replace("\r\n", "\n"),
            written.Replace("\r\n", "\n"));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal("Content/Assets/Scripts/HeroBehaviour.cs", mutation.Path);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task CreateScriptSupportsAllKindsAndFont()
    {
        using var fixture = new FileFixture();
        var folder = await fixture.DispatchAsync("files.createFolder", new { relativePath = "Content/Assets/Generated" });
        Assert.True(folder.Success, FailureMessage(folder));
        var cases = new (string Kind, string ClassName, string ExpectedFile, string ExpectedToken)[]
        {
            ("Component", "SpinComponent", "SpinComponent.cs", "class SpinComponent"),
            ("DataComponent", "StatsData", "StatsData.cs", "class StatsData"),
            ("SystemComponent", "SpinSystem", "SpinSystem.cs", "Query.Has<TransformComponent>()"),
            ("Manager", "LevelManager", "LevelManager.cs", "class LevelManager"),
            ("Font", "HudFont", "HudFont.spritefont", "FontDescription"),
        };

        foreach (var (kind, className, expectedFile, expectedToken) in cases)
        {
            var result = await fixture.DispatchAsync("files.createScript", new
            {
                relativePath = "Content/Assets/Generated",
                kind,
                className,
            });

            Assert.True(result.Success, $"{kind}: {FailureMessage(result)}");
            var written = File.ReadAllText(
                Path.Combine(fixture.Root, "Content", "Assets", "Generated", expectedFile));
            Assert.Contains(expectedToken, written, StringComparison.Ordinal);
            Assert.DoesNotContain("{ClassName}", written, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task CreateScriptRejectsPathsOutsideTheScriptSourceRoot()
    {
        using var fixture = new FileFixture();

        // The generated gameplay project compiles only Content/Assets/**/*.cs;
        // a script template written anywhere else would be silently absent from
        // every desktop and web package, so creation must fail immediately.
        var result = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Scripts",
            kind = "Script",
            className = "OutsideRoot",
        });

        Assert.False(result.Success, FailureMessage(result));
        Assert.Contains("Content/Assets", FailureMessage(result), StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "Scripts", "OutsideRoot.cs")));
    }

    [Fact]
    public async Task CreateScriptRejectsBadKindsInvalidNamesAndDuplicates()
    {
        using var fixture = new FileFixture();
        // The project scaffold pre-creates Content/Assets/Scripts, so no folder
        // setup is required here.

        var badKind = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Lua",
            className = "Hero",
        });
        Assert.False(badKind.Success);

        var badName = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Script",
            className = "Bad/Name",
        });
        Assert.False(badName.Success);

        var emptyName = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Script",
            className = "  ",
        });
        Assert.False(emptyName.Success);

        var numericName = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Script",
            className = "12",
        });
        Assert.False(numericName.Success);

        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);

        var first = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Script",
            className = "Hero",
        });
        Assert.True(first.Success, FailureMessage(first));
        Assert.Single(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);

        var duplicate = await fixture.DispatchAsync("files.createScript", new
        {
            relativePath = "Content/Assets/Scripts",
            kind = "Script",
            className = "Hero",
        });
        Assert.False(duplicate.Success);
        Assert.Single(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task CreateFileWritesContentsAutoCreatesParentsAndUsesProjectLayoutClassification()
    {
        using var fixture = new FileFixture();
        var relativePath = "Content/Assets/Databases/Weapons.data";

        var result = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath,
            contents = "alpha contents",
        });

        Assert.True(result.Success, FailureMessage(result));
        var fullPath = Path.Combine(fixture.Root, "Content", "Assets", "Databases", "Weapons.data");
        Assert.True(File.Exists(fullPath));
        Assert.Equal("alpha contents", File.ReadAllText(fullPath));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal(relativePath, mutation.Path);
        Assert.Equal("file", mutation.Kind);
        Assert.Equal("Databases", mutation.ContentRoot);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task CreateCommandsRejectAbsolutePathsBeforeAnyWrite()
    {
        using var fixture = new FileFixture();
        var absoluteInside = Path.Combine(fixture.Root, "Content", "AbsoluteFolder");
        var absoluteOutside = Path.Combine(Path.GetTempPath(), "t2d-task8-outside", "AbsoluteFile.txt");

        var folder = await fixture.DispatchAsync("files.createFolder", new { relativePath = absoluteInside });
        var file = await fixture.DispatchAsync("files.createFile", new { relativePath = absoluteOutside });

        Assert.False(folder.Success);
        Assert.False(file.Success);
        Assert.Contains("project-relative", FailureMessage(folder), StringComparison.OrdinalIgnoreCase);
        Assert.Contains("project-relative", FailureMessage(file), StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(absoluteInside));
        Assert.False(File.Exists(absoluteOutside));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task CreateCommandsRejectTraversalAndPathsThatCanonicalizeOutsideTheRoot()
    {
        using var fixture = new FileFixture();
        var sibling = Path.Combine(Path.GetDirectoryName(fixture.Root)!, "t2d-task8-escape.txt");
        var candidates = new[]
        {
            "../t2d-task8-escape.txt",
            "Content/../../t2d-task8-escape.txt",
            "..\\t2d-task8-escape.txt",
            "Content/Assets/../../../t2d-task8-escape.txt",
        };

        foreach (var candidate in candidates)
        {
            var folder = await fixture.DispatchAsync("files.createFolder", new { relativePath = candidate });
            var file = await fixture.DispatchAsync("files.createFile", new { relativePath = candidate });
            Assert.False(folder.Success, $"folder accepted '{candidate}'");
            Assert.False(file.Success, $"file accepted '{candidate}'");
            Assert.Contains("outside", FailureMessage(file), StringComparison.OrdinalIgnoreCase);
        }

        Assert.False(File.Exists(sibling));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task CreateFileThroughDirectoryLinkOutsideRootIsRejectedBeforeWrite()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/real.txt", "real");
        var linkPath = Path.Combine(fixture.Root, "Content", "Assets", "Link");
        Directory.CreateDirectory(linkPath);
        fixture.MapLink(linkPath, Path.Combine(fixture.OutsideRoot, "escape-target"));

        var result = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath = "Content/Assets/Link/escape.txt",
            contents = "must not be written",
        });

        Assert.False(result.Success);
        Assert.Contains("link", FailureMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(linkPath, "escape.txt")));
        Assert.False(File.Exists(Path.Combine(fixture.OutsideRoot, "escape-target", "escape.txt")));
        Assert.Null(fixture.RecycleBin.LastFile);
        Assert.Null(fixture.RecycleBin.LastDirectory);
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        Assert.Contains(fixture.Published, item => item.Type == EditorEventTypes.CommandFailed);
    }

    [Fact]
    public async Task RealDirectoryJunctionOutsideRootIsRejectedBeforeWrite()
    {
        if (!OperatingSystem.IsWindows()) return;

        using var fixture = new FileFixture();
        var outsideTarget = Path.Combine(fixture.OutsideRoot, "junction-target");
        Directory.CreateDirectory(outsideTarget);
        var linkPath = Path.Combine(fixture.Root, "Content", "Assets", "RealLink");
        Directory.CreateDirectory(Path.GetDirectoryName(linkPath)!);
        CreateJunction(linkPath, outsideTarget);

        try
        {
            var result = await fixture.DispatchAsync("files.createFile", new
            {
                relativePath = "Content/Assets/RealLink/escape.txt",
                contents = "must not be written",
            });

            Assert.False(result.Success);
            Assert.Contains("link", FailureMessage(result), StringComparison.OrdinalIgnoreCase);
            Assert.False(File.Exists(Path.Combine(outsideTarget, "escape.txt")));
            Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        }
        finally
        {
            RemoveJunction(linkPath);
        }
    }

    [Fact]
    public async Task CreateFileAtFinalEntryLinkOutsideRootIsRejectedBeforeWrite()
    {
        using var fixture = new FileFixture();
        fixture.MapLink("Content/Assets/linked.txt", Path.Combine(fixture.OutsideRoot, "linked.txt"));

        var result = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath = "Content/Assets/linked.txt",
            contents = "must not be written",
        });

        Assert.False(result.Success);
        Assert.Contains("link", FailureMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "Content", "Assets", "linked.txt")));
        Assert.False(File.Exists(Path.Combine(fixture.OutsideRoot, "linked.txt")));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task DeleteThroughFinalEntryLinkOutsideRootIsRejectedBeforeRecycle()
    {
        using var fixture = new FileFixture();
        var inside = fixture.Write("Content/Assets/notes.txt", "inside");
        var outside = Path.Combine(fixture.OutsideRoot, "notes.txt");
        File.WriteAllText(outside, "outside sentinel");
        fixture.MapLink(inside, outside);

        var result = await fixture.DispatchAsync("files.delete", new { relativePath = "Content/Assets/notes.txt" });

        Assert.False(result.Success);
        Assert.Contains("link", FailureMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.Null(fixture.RecycleBin.LastFile);
        Assert.Null(fixture.RecycleBin.LastDirectory);
        Assert.Equal("outside sentinel", File.ReadAllText(outside));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        Assert.Contains(fixture.Published, item => item.Type == EditorEventTypes.CommandFailed);
    }

    [Fact]
    public async Task FilesListSkipsReparsePointEntries()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/visible.txt", "visible");
        var linked = fixture.Write("Content/Assets/linked.txt", "linked");
        fixture.MapLink(linked, Path.Combine(fixture.OutsideRoot, "linked.txt"));

        var result = await fixture.DispatchAsync("files.list", new { relativePath = "Content/Assets" });

        Assert.True(result.Success, FailureMessage(result));
        var dto = Deserialize<ProjectFileListDto>(result.Output);
        Assert.Contains(dto.Entries, item => item.Path == "Content/Assets/visible.txt");
        Assert.DoesNotContain(dto.Entries, item => item.Path == "Content/Assets/linked.txt");
        Assert.DoesNotContain(fixture.Root, result.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SymlinkedProjectRootUsesCanonicalTargetAsContainmentBoundary()
    {
        using var fixture = new FileFixture();
        fixture.MapLink(fixture.Root, fixture.OutsideRoot);

        var result = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath = "notes.txt",
            contents = "canonical root",
        });

        Assert.True(result.Success, FailureMessage(result));
        Assert.True(File.Exists(Path.Combine(fixture.OutsideRoot, "notes.txt")));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "notes.txt")));
        Assert.Equal("notes.txt", Deserialize<ProjectFileMutationDto>(result.Output).Path);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task ContentRootAdditionsResolveThroughProjectLayoutRatherThanHardcodedDefaults()
    {
        using var fixture = new FileFixture(manifest =>
        {
            manifest.Content.ContentRoot = "GameData";
            manifest.Content.AssetsRoot = "GameData/Resources";
            manifest.Content.ScenesRoot = "GameData/Resources/Levels";
            manifest.Content.DatabasesRoot = "GameData/Tables";
            manifest.Content.ScriptSourceRoot = "GameCode/Scripts";
        });
        var manifest = ProjectManifestSerializer.Load(ProjectLayout.GetManifestPath(fixture.Root));

        var database = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath = "GameData/Tables/Custom.data",
            contents = "custom",
        });
        var scene = await fixture.DispatchAsync("files.createFolder", new { relativePath = "GameData/Resources/Levels" });
        var script = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath = "GameCode/Scripts/CustomScript.cs",
            contents = "class CustomScript {}",
        });
        var defaultLooking = await fixture.DispatchAsync("files.createFile", new
        {
            relativePath = "Content/Assets/Databases/Legacy.data",
            contents = "legacy",
        });

        Assert.True(database.Success, FailureMessage(database));
        Assert.True(scene.Success, FailureMessage(scene));
        Assert.True(script.Success, FailureMessage(script));
        Assert.True(defaultLooking.Success, FailureMessage(defaultLooking));
        Assert.True(File.Exists(Path.Combine(ProjectLayout.GetDatabasesPath(fixture.Root, manifest), "Custom.data")));
        Assert.True(Directory.Exists(ProjectLayout.GetScenesPath(fixture.Root, manifest)));
        Assert.True(File.Exists(Path.Combine(ProjectLayout.GetScriptsPath(fixture.Root, manifest), "CustomScript.cs")));
        Assert.Equal("Databases", Deserialize<ProjectFileMutationDto>(database.Output).ContentRoot);
        Assert.Equal("Scenes", Deserialize<ProjectFileMutationDto>(scene.Output).ContentRoot);
        Assert.Equal("Scripts", Deserialize<ProjectFileMutationDto>(script.Output).ContentRoot);
        Assert.Equal("Content", Deserialize<ProjectFileMutationDto>(defaultLooking.Output).ContentRoot);
    }

    [Fact]
    public async Task DeleteUsesRecycleBinAbstractionForFilesAndFolders()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Textures/guard.png", "png");
        await fixture.DispatchAsync("files.createFolder", new { relativePath = "Content/Assets/Old" });
        var eventCountBeforeDeletes = fixture.Published.Count(item => item.Type == EditorEventTypes.ProjectFilesChanged);

        var file = await fixture.DispatchAsync("files.delete", new { relativePath = "Content/Assets/Textures/guard.png" });
        var folder = await fixture.DispatchAsync("files.delete", new { relativePath = "Content/Assets/Old" });

        Assert.True(file.Success, FailureMessage(file));
        Assert.True(folder.Success, FailureMessage(folder));
        Assert.Equal(Path.Combine(fixture.Root, "Content", "Assets", "Textures", "guard.png"), fixture.RecycleBin.LastFile);
        Assert.Equal(Path.Combine(fixture.Root, "Content", "Assets", "Old"), fixture.RecycleBin.LastDirectory);
        Assert.Equal("Content/Assets/Textures/guard.png", Deserialize<ProjectFileMutationDto>(file.Output).Path);
        Assert.Equal(eventCountBeforeDeletes + 2, fixture.Published.Count(item => item.Type == EditorEventTypes.ProjectFilesChanged));
        // The fake deleter does not physically delete; the bridge must not do so either.
        Assert.True(File.Exists(Path.Combine(fixture.Root, "Content", "Assets", "Textures", "guard.png")));
    }

    [Fact]
    public async Task DeleteFailureIsReportedHonestlyAndDoesNotPermanentlyDelete()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Textures/failed.png", "png");
        fixture.RecycleBin.FailWith = new IOException("recycle bin unavailable");

        var result = await fixture.DispatchAsync("files.delete", new { relativePath = "Content/Assets/Textures/failed.png" });

        Assert.False(result.Success);
        Assert.Contains("recycle bin unavailable", FailureMessage(result), StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "Content", "Assets", "Textures", "failed.png")));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FailurePathsPublishReadableCommandFailedEvents()
    {
        using var fixture = new FileFixture();
        var missing = await fixture.DispatchAsync("files.delete", new { relativePath = "Content/Missing.data" });
        var existing = fixture.Write("Content/Notes.txt", "note");
        var duplicate = await fixture.DispatchAsync("files.createFile", new { relativePath = "Content/Notes.txt" });
        var badList = await fixture.DispatchAsync("files.list", new { relativePath = "Content/DoesNotExist" });

        Assert.False(missing.Success);
        Assert.False(duplicate.Success);
        Assert.False(badList.Success);
        Assert.True(File.Exists(existing));
        foreach (var result in new[] { missing, duplicate, badList })
        {
            var message = FailureMessage(result);
            Assert.False(string.IsNullOrWhiteSpace(message));
            Assert.Contains("Content", message, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(3, fixture.Published.Count(item => item.Type == EditorEventTypes.CommandFailed));
    }

    [Fact]
    public async Task FileDtoFieldsCarryOnlyRelativePathKindAndContentRoot()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Scenes/ProjectBrowserProbe.scene", "scene");

        var result = await fixture.DispatchAsync("files.list", new { relativePath = "Content/Assets/Scenes" });
        var raw = result.Output.GetRawText();

        Assert.True(result.Success, FailureMessage(result));
        var entry = Deserialize<ProjectFileListDto>(result.Output).Entries
            .Single(item => item.Path == "Content/Assets/Scenes/ProjectBrowserProbe.scene");
        Assert.Equal("Content/Assets/Scenes/ProjectBrowserProbe.scene", entry.Path);
        Assert.Equal("ProjectBrowserProbe.scene", entry.Name);
        Assert.Equal("file", entry.Kind);
        Assert.Equal("Scenes", entry.ContentRoot);
        foreach (var forbidden in new[] { "FullName", "Directory", "Attributes", "LastWriteTime", "gameObject" })
        {
            Assert.DoesNotContain(forbidden, raw, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task FilesRenameMovesFileWithinParentAndEmitsProjectFilesChanged()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Textures/OldName.png", "png");

        var result = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = "Content/Assets/Textures/OldName.png",
            newName = "NewName",
        });

        Assert.True(result.Success, FailureMessage(result));
        Assert.False(File.Exists(Path.Combine(fixture.Root, "Content/Assets/Textures/OldName.png")));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "Content/Assets/Textures/NewName.png")));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal("Content/Assets/Textures/NewName.png", mutation.Path);
        Assert.Equal("file", mutation.Kind);
        Assert.DoesNotContain(fixture.Root, result.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FilesRenameMovesDirectoryAndKeepsExtensionWhenOmitted()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Levels/Old.scene", "scene");

        var result = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = "Content/Assets/Levels",
            newName = "NewLevels",
        });

        Assert.True(result.Success, FailureMessage(result));
        Assert.True(File.Exists(Path.Combine(fixture.Root, "Content/Assets/NewLevels/Old.scene")));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal("Content/Assets/NewLevels", mutation.Path);
        Assert.Equal("folder", mutation.Kind);
    }

    [Fact]
    public async Task FilesRenameRejectsRootedTraversingMissingAndUnsafeTargets()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/notes.txt", "note");

        var rooted = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = Path.Combine(fixture.Root, "Content/Assets/notes.txt"),
            newName = "x.txt",
        });
        var traversal = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = "Content/Assets/notes.txt",
            newName = "../escaped.txt",
        });
        var missing = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = "Content/Assets/missing.txt",
            newName = "x.txt",
        });
        var duplicate = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = "Content/Assets/notes.txt",
            newName = "notes.txt",
        });

        Assert.False(rooted.Success);
        Assert.False(traversal.Success);
        Assert.False(missing.Success);
        Assert.False(duplicate.Success);
        Assert.True(File.Exists(Path.Combine(fixture.Root, "Content/Assets/notes.txt")));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FilesRenameRejectsAReparsePointSource()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Link", "link");
        fixture.MapLink("Content/Assets/Link", Path.Combine(fixture.OutsideRoot, "target"));

        var result = await fixture.DispatchAsync("files.rename", new
        {
            relativePath = "Content/Assets/Link",
            newName = "MovedLink",
        });

        Assert.False(result.Success);
        Assert.False(File.Exists(Path.Combine(fixture.Root, "Content/Assets/MovedLink")));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FilesOpenShellLaunchesOnlyAfterPathValidation()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/notes.txt", "note");

        var opened = await fixture.DispatchAsync("files.open", new
        {
            relativePath = "Content/Assets/notes.txt",
        });

        Assert.True(opened.Success, FailureMessage(opened));
        var launch = Assert.Single(fixture.Launches);
        Assert.Equal(Path.Combine(fixture.Root, "Content", "Assets", "notes.txt"), launch.FileName);
        Assert.True(launch.UseShellExecute);
        Assert.Empty(opened.Events);
        Assert.DoesNotContain(fixture.Root, opened.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FilesRevealUsesExplorerSelectForFilesAndOpensDirectories()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/notes.txt", "note");

        var file = await fixture.DispatchAsync("files.reveal", new
        {
            relativePath = "Content/Assets/notes.txt",
        });
        var folder = await fixture.DispatchAsync("files.reveal", new
        {
            relativePath = "Content/Assets",
        });

        Assert.True(file.Success, FailureMessage(file));
        Assert.True(folder.Success, FailureMessage(folder));
        Assert.Equal(2, fixture.Launches.Count);
        Assert.All(fixture.Launches, launch =>
        {
            Assert.Equal("explorer.exe", launch.FileName, StringComparer.OrdinalIgnoreCase);
            Assert.False(launch.UseShellExecute);
        });
        Assert.Contains("/select,", fixture.Launches[0].Arguments, StringComparison.Ordinal);
        Assert.Contains("notes.txt", fixture.Launches[0].Arguments, StringComparison.Ordinal);
        Assert.DoesNotContain("/select,", fixture.Launches[1].Arguments, StringComparison.Ordinal);
        Assert.Contains("Assets", fixture.Launches[1].Arguments, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FilesOpenAndRevealRejectUnsafePathsWithoutLaunchingAnyProcess()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Link.txt", "link");
        fixture.MapLink("Content/Assets/Link.txt", Path.Combine(fixture.OutsideRoot, "target.txt"));

        var absolute = await fixture.DispatchAsync("files.open", new { relativePath = fixture.Root });
        var traversal = await fixture.DispatchAsync("files.reveal", new { relativePath = "Content/../.." });
        var linked = await fixture.DispatchAsync("files.open", new { relativePath = "Content/Assets/Link.txt" });
        var missing = await fixture.DispatchAsync("files.reveal", new { relativePath = "Content/Missing.txt" });

        Assert.False(absolute.Success);
        Assert.False(traversal.Success);
        Assert.False(linked.Success);
        Assert.False(missing.Success);
        Assert.Empty(fixture.Launches);
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Theory]
    [InlineData("hello", "hello.txt")]
    [InlineData("", "empty.bin")]
    public async Task FilesImportWritesDecodedBytes(string content, string fileName)
    {
        using var fixture = new FileFixture();

        var base64 = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(content));
        var result = await fixture.DispatchAsync("files.import", new
        {
            relativePath = $"Content/Assets/Textures/{fileName}",
            contentBase64 = base64,
        });

        Assert.True(result.Success, FailureMessage(result));
        var fullPath = Path.Combine(fixture.Root, "Content", "Assets", "Textures", fileName);
        Assert.True(File.Exists(fullPath));
        Assert.Equal(content, File.ReadAllText(fullPath));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal($"Content/Assets/Textures/{fileName}", mutation.Path);
        Assert.Equal("file", mutation.Kind);
        Assert.Equal("Assets", mutation.ContentRoot);
        Assert.DoesNotContain(fixture.Root, result.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FilesImportAutoRenamesCollisionsAndReturnsTheFinalPath()
    {
        using var fixture = new FileFixture();
        fixture.Write("Content/Assets/Textures/logo.png", "original");

        var base64 = Convert.ToBase64String(new byte[] { 1, 2, 3 });
        var result = await fixture.DispatchAsync("files.import", new
        {
            relativePath = "Content/Assets/Textures/logo.png",
            contentBase64 = base64,
        });

        Assert.True(result.Success, FailureMessage(result));
        Assert.Equal("original", File.ReadAllText(
            Path.Combine(fixture.Root, "Content", "Assets", "Textures", "logo.png")));
        Assert.True(File.Exists(Path.Combine(
            fixture.Root, "Content", "Assets", "Textures", "logo (2).png")));
        var mutation = Deserialize<ProjectFileMutationDto>(result.Output);
        Assert.Equal("Content/Assets/Textures/logo (2).png", mutation.Path);
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task FilesImportCreatesMissingParentFolders()
    {
        using var fixture = new FileFixture();

        var base64 = Convert.ToBase64String(new byte[] { 9, 8, 7 });
        var result = await fixture.DispatchAsync("files.import", new
        {
            relativePath = "Content/Assets/Audio/newfolder/beep.wav",
            contentBase64 = base64,
        });

        Assert.True(result.Success, FailureMessage(result));
        Assert.Equal(
            new byte[] { 9, 8, 7 },
            File.ReadAllBytes(Path.Combine(fixture.Root, "Content", "Assets", "Audio", "newfolder", "beep.wav")));
    }

    [Fact]
    public async Task FilesImportRejectsInvalidBase64AndEscapingPaths()
    {
        using var fixture = new FileFixture();

        var invalid = await fixture.DispatchAsync("files.import", new
        {
            relativePath = "Content/Assets/Textures/bad.png",
            contentBase64 = "not-base64!!",
        });
        var escaping = await fixture.DispatchAsync("files.import", new
        {
            relativePath = "../../Outside/stolen.png",
            contentBase64 = Convert.ToBase64String(new byte[] { 1 }),
        });

        Assert.False(invalid.Success);
        Assert.False(escaping.Success);
        Assert.Empty(Directory.GetFiles(fixture.Root, "*.png", SearchOption.AllDirectories));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task CommandsAreExactlyTheApprovedIdsWithNonMutatingMetadata()
    {
        using var fixture = new FileFixture();
        var described = await fixture.DispatchAsync("command.describe", new { });

        Assert.True(described.Success, FailureMessage(described));
        var entries = described.Output.EnumerateArray().ToList();
        foreach (var id in ApprovedCommandIds)
        {
            var entry = Assert.Single(entries, item => item.GetProperty("id").GetString() == id);
            Assert.False(entry.GetProperty("undoable").GetBoolean());
            Assert.False(entry.GetProperty("mutatesScene").GetBoolean());
            Assert.True(entry.GetProperty("available").GetBoolean());
            var emitted = entry.GetProperty("emits").EnumerateArray()
                .Select(item => item.GetString()).ToList();
            var nonMutating = id is "files.list" or "files.open" or "files.reveal";
            Assert.Equal(nonMutating ? 0 : 1, emitted.Count);
            if (!nonMutating)
            {
                Assert.Contains(EditorEventTypes.ProjectFilesChanged, emitted);
            }
        }
        foreach (var id in ForbiddenCommandIds)
        {
            Assert.DoesNotContain(entries, item => item.GetProperty("id").GetString() == id);
            var rejected = await fixture.DispatchAsync(id, new { relativePath = "Content/Notes.txt" });
            Assert.False(rejected.Success);
        }
    }

    [Fact]
    public async Task NoCommandCreatesOrEditsAnMgcbFile()
    {
        using var fixture = new FileFixture();
        var mgcbPath = Path.Combine(fixture.Root, "Content.mgcb");
        await File.WriteAllTextAsync(mgcbPath, "#!/msbuild/resolveallreferences=true\nsentinel\n");
        var before = Directory.GetFiles(fixture.Root, "*.mgcb", SearchOption.AllDirectories)
            .ToDictionary(path => path, path => File.ReadAllBytes(path));

        await fixture.DispatchAsync("files.list", new { relativePath = "" });
        await fixture.DispatchAsync("files.createFolder", new { relativePath = "Content/Assets/Bridge" });
        await fixture.DispatchAsync("files.createFile", new { relativePath = "Content/Assets/Bridge/sprite.png", contents = "png" });
        await fixture.DispatchAsync("files.delete", new { relativePath = "Content/Assets/Bridge/sprite.png" });

        var after = Directory.GetFiles(fixture.Root, "*.mgcb", SearchOption.AllDirectories);
        Assert.Equal(before.Count, after.Length);
        foreach (var (path, bytes) in before)
        {
            Assert.True(File.Exists(path));
            Assert.Equal(bytes, File.ReadAllBytes(path));
        }
        var allTraffic = fixture.Published.Select(item => item.Payload.GetRawText() + item.Type);
        Assert.DoesNotContain(allTraffic, text => MgcbCommandFragments.Any(fragment =>
            text.Contains(fragment, StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task ListRejectsAbsoluteAndTraversingPathsToo()
    {
        using var fixture = new FileFixture();
        var absolute = await fixture.DispatchAsync("files.list", new { relativePath = fixture.Root });
        var traversal = await fixture.DispatchAsync("files.list", new { relativePath = "Content/../.." });

        Assert.False(absolute.Success);
        Assert.False(traversal.Success);
        Assert.False(string.IsNullOrWhiteSpace(FailureMessage(absolute)));
        Assert.Equal(2, fixture.Published.Count(item => item.Type == EditorEventTypes.CommandFailed));
        Assert.DoesNotContain(fixture.Published, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    private static T Deserialize<T>(JsonElement element)
        => element.Deserialize<T>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException("Command output was empty.");

    private static void CreateJunction(string linkPath, string targetPath)
    {
        var start = new ProcessStartInfo(
            "cmd.exe",
            $"/c mklink /J \"{linkPath}\" \"{targetPath}\"")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Unable to start cmd.exe for junction creation.");
        process.WaitForExit();
        var error = process.StandardError.ReadToEnd();
        Assert.True(process.ExitCode == 0, error);
    }

    private static void RemoveJunction(string linkPath)
    {
        if (!Directory.Exists(linkPath)) return;
        var start = new ProcessStartInfo("cmd.exe", $"/c rmdir \"{linkPath}\"")
        {
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            UseShellExecute = false,
        };
        using var process = Process.Start(start)
            ?? throw new InvalidOperationException("Unable to start cmd.exe for junction cleanup.");
        process.WaitForExit();
    }

    private static string FailureMessage(CommandResult result)
    {
        var failure = result.Events.FirstOrDefault(item => item.Type == EditorEventTypes.CommandFailed);
        if (failure is not null)
        {
            Assert.Equal(EditorEventTypes.CommandFailed, result.Error);
            return failure.Payload.GetProperty("message").GetString() ?? string.Empty;
        }

        return result.Error ?? "Command succeeded unexpectedly.";
    }

    private sealed class FileFixture : IDisposable
    {
        private readonly string _container;
        private readonly Dictionary<string, string> _linkTargets =
            new(StringComparer.OrdinalIgnoreCase);
        private readonly UserSettingsService _settings;
        private readonly EditorSceneSession _session;
        private readonly CommandCatalog _catalog;
        private readonly CommandDispatcher _dispatcher;
        private readonly IDisposable _subscription;

        public FileFixture(Action<ProjectManifest>? configureManifest = null)
        {
            _container = Path.Combine(Path.GetTempPath(), "t2d-task8-files", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_container);
            OutsideRoot = Path.Combine(_container, "outside");
            Directory.CreateDirectory(OutsideRoot);
            RecycleBin = new FakeRecycleBinDeleter();
            _settings = new UserSettingsService(Path.Combine(_container, "settings.json"));
            var projects = new ProjectService(_settings, RecycleBin);
            var info = projects.CreateAsync(_container, "FilesFixture", new[] { "Desktop" })
                .GetAwaiter().GetResult();
            Root = info.RootPath;

            if (configureManifest is not null)
            {
                var manifestPath = ProjectLayout.GetManifestPath(Root);
                var manifest = ProjectManifestSerializer.Load(manifestPath);
                configureManifest(manifest);
                ProjectManifestSerializer.Save(manifestPath, manifest);
            }

            _session = new EditorSceneSession(_settings);
            _session.OpenProject(info);
            var commands = new ProjectFileCommands(
                _session,
                RecycleBin,
                path => _linkTargets.TryGetValue(path, out var target)
                    ? target
                    : ProjectFileCommands.ResolveLinkTargetDefault(path),
                request =>
                {
                    if (LaunchFailure is not null)
                    {
                        var failure = LaunchFailure(request);
                        if (failure is not null)
                        {
                            throw failure;
                        }
                    }

                    Launches.Add(request);
                });
            _catalog = new CommandCatalog();
            commands.Register(_catalog);
            var eventBus = new EventBus();
            AssetsNavigationCommands.Register(_catalog, commands, eventBus, new AssetNavigationTarget());
            _subscription = eventBus.Subscribe(Published.Add);
            _dispatcher = new CommandDispatcher(
                _catalog,
                eventBus,
                new DirtyState(eventBus),
                new UndoStack());
        }

        public string Root { get; }

        public string OutsideRoot { get; }

        public FakeRecycleBinDeleter RecycleBin { get; }

        public List<ProcessLaunchRequest> Launches { get; } = new();

        /// <summary>
        /// Optional launch-failure injection for shell-open fallback tests:
        /// returns the exception the seam should throw for a given request, or
        /// null to record the launch normally.
        /// </summary>
        public Func<ProcessLaunchRequest, Exception?>? LaunchFailure { get; set; }

        public List<EditorEvent> Published { get; } = new();

        /// <summary>
        /// Deterministic seam for link resolution: no elevated symlink creation is
        /// needed to prove that a textual in-root path resolves outside the root.
        /// </summary>
        public void MapLink(string path, string target)
        {
            var fullPath = Path.IsPathRooted(path)
                ? Path.GetFullPath(path)
                : Path.GetFullPath(Path.Combine(Root, path.Replace('/', Path.DirectorySeparatorChar)));
            _linkTargets[fullPath] = Path.GetFullPath(target);
        }

        public Task<CommandResult> DispatchAsync(string id, object input)
            => _dispatcher.DispatchAsync(new CommandRequest(
                id,
                JsonSerializer.SerializeToElement(input)));

        public string Write(string relativePath, string contents)
        {
            var fullPath = Path.Combine(Root, relativePath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
            File.WriteAllText(fullPath, contents);
            return fullPath;
        }

        public void Dispose()
        {
            _subscription.Dispose();
            _session.Clear();
            if (Directory.Exists(_container))
            {
                Directory.Delete(_container, recursive: true);
            }
        }
    }

    private sealed class FakeRecycleBinDeleter : IRecycleBinDeleter
    {
        public string? LastFile { get; private set; }

        public string? LastDirectory { get; private set; }

        public Exception? FailWith { get; set; }

        public void DeleteFile(string path)
        {
            LastFile = path;
            if (FailWith is not null) throw FailWith;
        }

        public void DeleteDirectory(string path)
        {
            LastDirectory = path;
            if (FailWith is not null) throw FailWith;
        }
    }
}
