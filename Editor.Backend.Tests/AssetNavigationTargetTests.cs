using Editor.Backend.Files;
using Editor.Backend.Events;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Editor.Backend.Scripts;
using Engine.Core.Runtime;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Direct coverage for the pending-navigation target semantics: latest-wins
/// overwriting, consume-and-clear, and explicit Clear (project switch). The
/// 15-second expiry is time-based and deliberately not unit-tested.
/// </summary>
public sealed class AssetNavigationTargetTests
{
    [Fact]
    public void LatestNavigateOverwritesAndConsumeClears()
    {
        var target = new AssetNavigationTarget();

        Assert.Null(target.TryConsume());

        target.Set("Content/Assets/Scripts/Hero.cs");
        target.Set("Content/Assets/Textures/logo.png");

        Assert.Equal("Content/Assets/Textures/logo.png", target.TryConsume());
        Assert.Null(target.TryConsume());
    }

    [Fact]
    public void ClearDropsThePendingTargetWithoutConsuming()
    {
        var target = new AssetNavigationTarget();
        target.Set("Content/Assets/Scripts/Hero.cs");

        target.Clear();

        Assert.Null(target.TryConsume());
    }
}

/// <summary>
/// Direct coverage for the A34 stale-assembly detection: a gameplay project
/// whose built DLL is missing or older than the newest script needs a rebuild,
/// while an up-to-date assembly (or a project with no gameplay csproj) does not.
/// </summary>
public sealed class GameplayRebuildDetectionTests : IDisposable
{
    private readonly string _root;

    public GameplayRebuildDetectionTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-rebuild-detect-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private GameplayScriptService CreateService() =>
        new(new EditorSceneSession(new UserSettingsService(
            Path.Combine(_root, "settings.json"))), new EventBus());

    [Fact]
    public void ProjectWithoutGameplayCsprojNeverNeedsRebuild()
    {
        var service = CreateService();
        Assert.False(service.NeedsRebuild(_root, "Demo"));
    }

    [Fact]
    public void MissingBuiltAssemblyNeedsRebuild()
    {
        var csproj = ProjectPaths.GetGameplayProjectPath(_root, "Demo");
        Directory.CreateDirectory(Path.GetDirectoryName(csproj)!);
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var sourceRoot = ProjectPaths.GetScriptSourceRoot(_root);
        Directory.CreateDirectory(sourceRoot);
        File.WriteAllText(
            Path.Combine(sourceRoot, "Hero.cs"),
            "public class Hero { }");

        var service = CreateService();
        Assert.True(service.NeedsRebuild(_root, "Demo"));
    }

    [Fact]
    public void ScriptNewerThanBuiltAssemblyNeedsRebuild()
    {
        var csproj = ProjectPaths.GetGameplayProjectPath(_root, "Demo");
        Directory.CreateDirectory(Path.GetDirectoryName(csproj)!);
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var dllPath = ProjectPaths.GetGameplayAssemblyPath(_root, "Demo");
        Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
        File.WriteAllText(dllPath, "fake dll bytes");

        var sourceRoot = ProjectPaths.GetScriptSourceRoot(_root);
        Directory.CreateDirectory(sourceRoot);
        var scriptPath = Path.Combine(sourceRoot, "Hero.cs");
        File.WriteAllText(scriptPath, "public class Hero { }");
        // Ensure a strictly newer mtime even on coarse-resolution filesystems.
        File.SetLastWriteTimeUtc(scriptPath, File.GetLastWriteTimeUtc(dllPath).AddSeconds(5));

        var service = CreateService();
        Assert.True(service.NeedsRebuild(_root, "Demo"));
    }

    [Fact]
    public void UpToDateAssemblyDoesNotNeedRebuild()
    {
        var csproj = ProjectPaths.GetGameplayProjectPath(_root, "Demo");
        Directory.CreateDirectory(Path.GetDirectoryName(csproj)!);
        File.WriteAllText(csproj, "<Project Sdk=\"Microsoft.NET.Sdk\" />");

        var dllPath = ProjectPaths.GetGameplayAssemblyPath(_root, "Demo");
        Directory.CreateDirectory(Path.GetDirectoryName(dllPath)!);
        File.WriteAllText(dllPath, "fake dll bytes");

        var sourceRoot = ProjectPaths.GetScriptSourceRoot(_root);
        Directory.CreateDirectory(sourceRoot);
        var scriptPath = Path.Combine(sourceRoot, "Hero.cs");
        File.WriteAllText(scriptPath, "public class Hero { }");
        File.SetLastWriteTimeUtc(scriptPath, File.GetLastWriteTimeUtc(dllPath).AddSeconds(-5));

        var service = CreateService();
        Assert.False(service.NeedsRebuild(_root, "Demo"));
    }
}
