using Engine.Core.Serialization;
using System.Text.Json;
using Xunit;

namespace Engine.Tests;

public class ProjectManifestSerializerTests
{
    [Fact]
    public void ManifestSerializerLoadsFixtureManifestWithV1Defaults()
    {
        var manifest = ProjectManifestSerializer.Load(FixturePaths.Get("Content/ProjectManifest.db"));

        Assert.Equal("FontsFixture", manifest.ProjectName);
        Assert.Equal("Main", manifest.LastUsedScene);
        Assert.Equal(1, manifest.Version);
        Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);
        Assert.Equal("Desktop", manifest.Content.TargetPlatform);
    }

    [Fact]
    public void ManifestSerializerLoadsEmptyManifestWithDefaults()
    {
        var path = WriteTempManifest("{}");

        try
        {
            var manifest = ProjectManifestSerializer.Load(path);

            Assert.Equal(1, manifest.Version);
            Assert.Equal(QualityTier.Medium, manifest.Rendering.QualityTier);
            Assert.Empty(manifest.RegisteredScenes);
        }
        finally
        {
            DeleteTempManifest(path);
        }
    }

    [Fact]
    public void ManifestSerializerNormalizesNullAndWhitespaceScalarsWithDefaults()
    {
        var path = WriteTempManifest(
            "{\"EngineVersion\":null,\"ProjectName\":null,\"LastUsedScene\":null,\"StartupScene\":null," +
            "\"Rendering\":{\"GraphicsBackend\":null},\"Editor\":{\"GizmoMode\":null,\"PanelState\":null}," +
            "\"Content\":{\"ContentRoot\":null,\"AssetsRoot\":null,\"ScriptSourceRoot\":null," +
            "\"ScriptOutputRoot\":null,\"ScenesRoot\":null,\"DatabasesRoot\":null,\"TargetPlatform\":null}}");

        try
        {
            var manifest = ProjectManifestSerializer.Load(path);

            Assert.Equal("1.0.0", manifest.EngineVersion);
            Assert.Equal("New Project", manifest.ProjectName);
            Assert.Equal("", manifest.LastUsedScene);
            Assert.Equal("", manifest.StartupScene);
            Assert.Equal("DesktopGL", manifest.Rendering.GraphicsBackend);
            Assert.Equal("Transform", manifest.Editor.GizmoMode);
            Assert.Empty(manifest.Editor.PanelState);
            Assert.Equal("Content", manifest.Content.ContentRoot);
            Assert.Equal("Content/Assets", manifest.Content.AssetsRoot);
            Assert.Equal("Content/Assets/Scripts", manifest.Content.ScriptSourceRoot);
            Assert.Equal("", manifest.Content.ScriptOutputRoot);
            Assert.Equal("Content/Assets/Scenes", manifest.Content.ScenesRoot);
            Assert.Equal("Content/Assets/Databases", manifest.Content.DatabasesRoot);
            Assert.Equal("Desktop", manifest.Content.TargetPlatform);
        }
        finally
        {
            DeleteTempManifest(path);
        }

        var whitespacePath = WriteTempManifest(
            "{\"LastUsedScene\":\"   \",\"StartupScene\":\"   \",\"Content\":{\"ScriptOutputRoot\":\"   \"}}");

        try
        {
            var normalized = ProjectManifestSerializer.Load(whitespacePath);

            Assert.Equal("", normalized.LastUsedScene);
            Assert.Equal("", normalized.StartupScene);
            Assert.Equal("", normalized.Content.ScriptOutputRoot);
        }
        finally
        {
            DeleteTempManifest(whitespacePath);
        }
    }

    [Fact]
    public void ManifestSerializerThrowsOnFutureVersion()
    {
        var path = WriteTempManifest("{\"Version\":999}");

        try
        {
            Assert.Throws<SerializationVersionException>(() => ProjectManifestSerializer.Load(path));
        }
        finally
        {
            DeleteTempManifest(path);
        }
    }

    [Fact]
    public void ManifestSerializerRoundTripsV1Fields()
    {
        var path = WriteTempManifest("{}");
        var manifest = new ProjectManifest
        {
            ProjectName = "RoundTrip",
            RegisteredScenes = new List<string>
            {
                "Content/Assets/Scenes/Main.scene",
                "Content/Assets/Scenes/Overlay.scene"
            },
            StartupScene = "Main",
            Rendering = new RenderingSettingsDto
            {
                QualityTier = QualityTier.High,
                GraphicsBackend = "DesktopGL"
            },
            Editor = new EditorPreferencesDto
            {
                GridSizeX = 32,
                GridSizeY = 32,
                ShowGrid = false,
                GizmoMode = "Scale"
            },
            Content = new ContentSettingsDto
            {
                ContentRoot = "GameContent",
                AssetsRoot = "GameContent/Assets",
                ScenesRoot = "GameContent/Assets/Scenes",
                TargetPlatform = "Desktop"
            }
        };

        try
        {
            ProjectManifestSerializer.Save(path, manifest);
            var reloaded = ProjectManifestSerializer.Load(path);

            Assert.Equal(1, reloaded.Version);
            Assert.Equal("RoundTrip", reloaded.ProjectName);
            Assert.Equal(manifest.RegisteredScenes, reloaded.RegisteredScenes);
            Assert.Equal("Main", reloaded.StartupScene);
            Assert.Equal(QualityTier.High, reloaded.Rendering.QualityTier);
            Assert.Equal(32, reloaded.Editor.GridSizeX);
            Assert.False(reloaded.Editor.ShowGrid);
            Assert.Equal("Scale", reloaded.Editor.GizmoMode);
            Assert.Equal("GameContent/Assets/Scenes", reloaded.Content.ScenesRoot);
        }
        finally
        {
            DeleteTempManifest(path);
        }
    }

    [Fact]
    public void ManifestSerializerLoadsPhysicsCategoryNamesWithNormalization()
    {
        var path = WriteTempManifest(
            "{\"Physics\":{\"CategoryNames\":[\" Player \",\"  \",\"Enemy\",null," +
            "\"" + string.Join("\",\"", Enumerable.Range(5, 30).Select(index => $"Cat{index}")) + "\"]}}");

        try
        {
            var manifest = ProjectManifestSerializer.Load(path);

            Assert.Equal("Player", manifest.Physics.CategoryNames[0]);
            // Whitespace-only entries mean "unnamed" (CatN fallback in the UI).
            Assert.Null(manifest.Physics.CategoryNames[1]);
            Assert.Equal("Enemy", manifest.Physics.CategoryNames[2]);
            Assert.Null(manifest.Physics.CategoryNames[3]);
            // Entries beyond bit 31 are dropped; only 31 slots survive.
            Assert.Equal(31, manifest.Physics.CategoryNames.Count);
        }
        finally
        {
            DeleteTempManifest(path);
        }
    }

    [Fact]
    public void ManifestSerializerDefaultsPhysicsBlock()
    {
        var path = WriteTempManifest("{}");

        try
        {
            var manifest = ProjectManifestSerializer.Load(path);

            Assert.NotNull(manifest.Physics);
            Assert.Empty(manifest.Physics.CategoryNames);
        }
        finally
        {
            DeleteTempManifest(path);
        }
    }

    [Fact]
    public void ManifestSerializerRoundTripsPhysicsCategoryNames()
    {
        var path = WriteTempManifest("{}");
        var manifest = new ProjectManifest
        {
            Physics = new PhysicsSettingsDto
            {
                CategoryNames = new List<string?> { "Player", null, "Enemy", "World" }
            }
        };

        try
        {
            ProjectManifestSerializer.Save(path, manifest);
            var reloaded = ProjectManifestSerializer.Load(path);

            Assert.Equal(manifest.Physics.CategoryNames, reloaded.Physics.CategoryNames);
        }
        finally
        {
            DeleteTempManifest(path);
        }
    }

    [Fact]
    public void CreateInitialManifestWritesV1Defaults()
    {
        var projectRoot = Path.Combine(Path.GetTempPath(), $"t2d-manifest-{Guid.NewGuid():N}");
        Directory.CreateDirectory(Path.Combine(projectRoot, "Content"));

        try
        {
            ProjectManifest.CreateInitialManifest(
                projectRoot,
                "Scratch",
                new List<string> { "Desktop", "Web" });

            var manifest = ProjectManifestSerializer.Load(
                Path.Combine(projectRoot, "Content", "ProjectManifest.db"));

            Assert.Equal(1, manifest.Version);
            Assert.Equal("Scratch", manifest.ProjectName);
            Assert.Equal(new[] { "Desktop", "Web" }, manifest.TargetPlatforms);
            Assert.Equal("Desktop", manifest.Content.TargetPlatform);
        }
        finally
        {
            if(Directory.Exists(projectRoot))
                Directory.Delete(projectRoot, recursive: true);
        }
    }

    private static string WriteTempManifest(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"t2d-manifest-{Guid.NewGuid():N}.db");
        File.WriteAllText(path, json);
        return path;
    }

    private static void DeleteTempManifest(string path)
    {
        if(File.Exists(path))
            File.Delete(path);
    }
}
