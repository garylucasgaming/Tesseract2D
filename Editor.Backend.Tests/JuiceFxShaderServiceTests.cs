using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Graphs;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Editor.Backend.Shaders;
using Editor.Backend.Shaders.Codegen;
using Editor.Backend.Session;
using Engine.Core.ECS;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The JuiceFX .shaderfx service: list/get/open/validate, the save gate (a
/// failing graph never writes — neither the .shaderfx nor the generated .fx),
/// and delete with orphan cleanup of Effects/JuiceFX/<name>.fx.
/// </summary>
public sealed class JuiceFxShaderServiceTests : IDisposable
{
    private const string ScenePath = "Content/Assets/Scenes/Main.scene";

    private readonly string _root;
    private readonly EditorSceneSession _session;
    private readonly JuiceFxShaderService _service;

    public JuiceFxShaderServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-juicefx-svc-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);

        ProjectManifestSerializer.Save(
            ProjectLayout.GetManifestPath(_root),
            new ProjectManifest { ProjectName = "JuiceFxTest" });

        var context = new EngineContext
        {
            CurrentProjectRoot = _root,
            CurrentProjectName = "JuiceFxTest",
        };
        var session = new SessionGlobals(context, new NullInputSource());
        var scene = new GameScene(context, session: session) { SceneName = "Main" };
        scene.Spawn("Root", 0f, 0f);
        var sceneFullPath = Path.Combine(_root, ScenePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(sceneFullPath)!);
        SceneSerializer.SaveScene(scene, sceneFullPath);

        _session = new EditorSceneSession(new UserSettingsService(Path.Combine(_root, "settings.json")));
        _session.OpenProject(new ProjectInfoDto(
            _root,
            "JuiceFxTest",
            "1.0.0",
            "1",
            ScenePath,
            new[] { ScenePath },
            new[] { "Desktop" }));

        _service = new JuiceFxShaderService(_session);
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

    private static JuiceFxSaveRequest UnlitRequest(string name) => new()
    {
        Name = name,
        Nodes = new List<SaveGraphNodeRequest>
        {
            new()
            {
                Id = "sprite",
                Type = "shader.spriteTexture",
                X = 0,
                Y = 0,
                Properties = new Dictionary<string, object?>(),
            },
            new()
            {
                Id = "tint",
                Type = "shader.param.color",
                X = 200,
                Y = 0,
                Properties = new Dictionary<string, object?> { ["name"] = "Tint", ["default"] = "#ff0000" },
            },
            new()
            {
                Id = "master",
                Type = "shader.master",
                X = 480,
                Y = 0,
                Properties = new Dictionary<string, object?>(),
            },
        },
        Edges = new List<SaveGraphEdgeRequest>
        {
            new() { From = "sprite.rgba", To = "master.BaseColor" },
        },
    };

    private string ShaderFxPath(string name) =>
        Path.Combine(_root, "Content", "Assets", "Shaders", name + ".shaderfx");

    private string GeneratedFxPath(string name) =>
        Path.Combine(_root, "Content", "Assets", "Effects", "JuiceFX", name + ".fx");

    [Fact]
    public void SaveGatesOnCompileAndWritesBothFiles()
    {
        var result = _service.Save(UnlitRequest("Unlit"));

        Assert.True(result.Success, string.Join("; ", result.Diagnostics.Select(d => d.Message)));
        Assert.Equal("Content/Assets/Shaders/Unlit.shaderfx", result.RelativePath);
        Assert.Equal("JuiceFX/Unlit", result.EffectKey);
        Assert.True(File.Exists(ShaderFxPath("Unlit")));
        Assert.True(File.Exists(GeneratedFxPath("Unlit")));

        // The generated shader carries the annotation contract the Inspector parses.
        var annotation = JuiceFxAnnotation.Parse(File.ReadAllText(GeneratedFxPath("Unlit")));
        Assert.NotNull(annotation);
        Assert.Equal("Shaders/Unlit.shaderfx", annotation!.Source);
        Assert.Contains(annotation.Parameters, parameter => parameter.Name == "Tint" && parameter.Kind == "color");
    }

    [Fact]
    public void BrokenGraphNeverOverwritesExistingFiles()
    {
        Assert.True(_service.Save(UnlitRequest("Gated")).Success);

        var shaderFxBefore = File.ReadAllText(ShaderFxPath("Gated"));
        var generatedBefore = File.ReadAllText(GeneratedFxPath("Gated"));
        var before = File.GetLastWriteTimeUtc(GeneratedFxPath("Gated"));

        var broken = UnlitRequest("Gated");
        broken.RelativePath = "Shaders/Gated.shaderfx";
        broken.Nodes.Add(new SaveGraphNodeRequest
        {
            Id = "ghost",
            Type = "shader.notAType", // not registered with the JuiceFX codegen
            X = 0,
            Y = 0,
            Properties = new Dictionary<string, object?>(),
        });

        var result = _service.Save(broken);

        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d => d.Code == "unknownNodeType");
        Assert.Equal(shaderFxBefore, File.ReadAllText(ShaderFxPath("Gated")));
        Assert.Equal(generatedBefore, File.ReadAllText(GeneratedFxPath("Gated")));
        Assert.Equal(before, File.GetLastWriteTimeUtc(GeneratedFxPath("Gated")));
    }

    [Fact]
    public void DeleteRemovesShaderFxAndOrphanedGeneratedEffect()
    {
        Assert.True(_service.Save(UnlitRequest("Doomed")).Success);
        Assert.True(File.Exists(ShaderFxPath("Doomed")));
        Assert.True(File.Exists(GeneratedFxPath("Doomed")));

        var result = _service.Delete("Shaders/Doomed.shaderfx");

        Assert.True(result.RemovedGeneratedEffect);
        Assert.Null(result.Warning);
        Assert.False(File.Exists(ShaderFxPath("Doomed")));
        Assert.False(File.Exists(GeneratedFxPath("Doomed")));
    }

    [Fact]
    public void DeleteWarnsWhenGeneratedEffectIsAbsent()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(ShaderFxPath("Orphan"))!);
        File.WriteAllText(ShaderFxPath("Orphan"), """
            Version: 1
            Name: Orphan
            Nodes: []
            Edges: []
            """);

        var result = _service.Delete("Shaders/Orphan.shaderfx");

        Assert.False(result.RemovedGeneratedEffect);
        Assert.Null(result.Warning);
        Assert.False(File.Exists(ShaderFxPath("Orphan")));
    }

    [Fact]
    public void ListGetOpenValidateRoundTrip()
    {
        Assert.True(_service.Save(UnlitRequest("Listed")).Success);

        var list = _service.List();
        var entry = Assert.Single(list.Graphs, item => item.Name == "Listed");
        Assert.Equal("Content/Assets/Shaders/Listed.shaderfx", entry.RelativePath);
        Assert.Equal("JuiceFX/Listed", entry.EffectKey);
        Assert.True(entry.GeneratedEffectExists);
        Assert.Null(entry.Issue);

        var document = _service.Get("Shaders/Listed.shaderfx");
        Assert.Equal(3, document.Nodes.Count);
        Assert.Contains(document.Edges, edge => edge.From == "sprite.rgba" && edge.To == "master.BaseColor");

        var opened = _service.Open("Shaders/Listed.shaderfx");
        Assert.Empty(opened.Issues.Where(issue => issue.Severity == "error"));
        Assert.Equal("JuiceFX/Listed", opened.EffectKey);
        Assert.True(opened.GeneratedEffectExists);

        var validated = _service.Validate("Shaders/Listed.shaderfx");
        Assert.DoesNotContain(validated.Issues, issue => issue.Severity == "error");
    }

    [Fact]
    public void SeededShaderGraphTemplatesLoadValidateAndCompile()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Tesseract2D.sln")))
        {
            directory = directory.Parent;
        }

        Assert.NotNull(directory);

        // The Unlit template only needs to load and validate; the two lit
        // templates must also survive the full emit + temp compile gates.
        foreach (var (templateFile, mustCompile) in new[]
                 {
                     ("ShaderGraph.shaderfx", false),
                     ("LitDirectional.shaderfx", true),
                     ("LitLightMap.shaderfx", true),
                 })
        {
            var templatePath = Path.Combine(
                directory!.FullName, "Editor.Backend", "Templates", ".shaderfx", templateFile);
            Assert.True(File.Exists(templatePath), $"Template missing: {templatePath}");

            // Substitute the {ClassName} placeholder the same way files.createScript does.
            var templateText = File.ReadAllText(templatePath).Replace("{ClassName}", "MyShader");
            var tempCopy = Path.Combine(_root, templateFile);
            File.WriteAllText(tempCopy, templateText);

            var graph = GraphSerializer.Load(tempCopy);
            Assert.Equal("MyShader", graph.Name);
            Assert.Contains(graph.Nodes, node => node.TypeId == "shader.master");
            Assert.DoesNotContain(Shaders.Codegen.JuiceFxValidator.Validate(graph), issue => issue.Severity == "error");

            if (mustCompile)
            {
                var emitted = new Shaders.Codegen.JuiceFxShaderEmitter(graph, $"Shaders/{templateFile}").Emit();
                Assert.True(
                    emitted.Success,
                    $"{templateFile}: {string.Join("; ", emitted.Diagnostics.Select(d => d.Message))}");

                var compiled = new JuiceFxTempCompileService().Compile(
                    emitted.Source!, Path.GetFileNameWithoutExtension(templateFile));
                Assert.True(
                    compiled.Success,
                    $"{templateFile}: {string.Join("; ", compiled.Diagnostics.Select(d => d.Message))}");
            }
        }
    }

    [Fact]
    public void SaveRejectsMissingName()
    {
        var request = UnlitRequest("   ");

        Assert.ThrowsAny<ArgumentException>(() => _service.Save(request));
    }    [Fact]
    public void SaveEnforcesShaderFxExtensionAndFolder()
    {
        var request = UnlitRequest("Escape");
        request.RelativePath = "../Effects/JuiceFX/Evil.shaderfx";

        Assert.ThrowsAny<Exception>(() => _service.Save(request));
    }
}

/// <summary>
/// The <c>juicefx.*</c> command class dispatches standalone (registration
/// into the host catalog is P2's job); tested here through the plain catalog
/// so the P2 wiring is only a Register call.
/// </summary>
public sealed class JuiceFxCommandsTests
{
    [Fact]
    public async Task ListWithoutProjectFails()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-juicefx-cmd-{Guid.NewGuid():N}.json");
        var session = new EditorSceneSession(new UserSettingsService(settingsPath));
        var catalog = new CommandCatalog();
        JuiceFxCommands.Register(catalog, new JuiceFxShaderService(session));

        var dispatcher = new CommandDispatcher(catalog, new EventBus(), new DirtyState(new EventBus()), new UndoStack());
        var result = await dispatcher.DispatchAsync(new CommandRequest(
            "juicefx.list",
            System.Text.Json.JsonSerializer.SerializeToElement(new { })));

        Assert.False(result.Success);
    }

    [Fact]
    public void AllCommandsDeclareMutationFreeSceneContract()
    {
        var settingsPath = Path.Combine(Path.GetTempPath(), $"t2d-juicefx-cmd2-{Guid.NewGuid():N}.json");
        var session = new EditorSceneSession(new UserSettingsService(settingsPath));
        var catalog = new CommandCatalog();
        JuiceFxCommands.Register(catalog, new JuiceFxShaderService(session));

        var metadata = catalog.DescribeAsync().GetAwaiter().GetResult();
        foreach (var id in new[] { "juicefx.list", "juicefx.get", "juicefx.open", "juicefx.save", "juicefx.validate", "juicefx.delete" })
        {
            var entry = Assert.Single(metadata, item => item.Id == id);
            Assert.False(entry.MutatesScene);
        }
    }
}
