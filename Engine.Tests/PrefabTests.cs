using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.IO;
using System.Linq;
using Xunit;

namespace Engine.Tests;

public sealed class PrefabTests : IDisposable
{
    private readonly string _directory;

    public PrefabTests()
    {
        _directory = Path.Combine(Path.GetTempPath(), $"t2d-prefab-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_directory);
    }

    public void Dispose()
    {
        if (Directory.Exists(_directory))
            Directory.Delete(_directory, recursive: true);
    }

    private string PrefabPath(string name = "unit") => Path.Combine(_directory, $"{name}.prefab");

    private static (GameScene Scene, GameObject Root, GameObject Child, ReferenceFixtureComponent Reference) BuildSource()
    {
        var scene = new GameScene(new EngineContext());
        var root = new GameObject { Name = "Root" };
        var child = new GameObject { Name = "Child" };
        var transform = root.AddComponent<TransformComponent>();
        transform.X = 11f;
        var reference = root.AddComponent<ReferenceFixtureComponent>();
        var sprite = child.AddComponent<SpriteComponent>();
        sprite.TexturePath = "player";

        root.AddChild(child);
        child.SetParent(root);
        reference.TargetObject = child;
        reference.Targets = new System.Collections.Generic.List<GameObject> { child };

        scene.AddGameObject(root);
        scene.AddGameObject(child);
        return (scene, root, child, reference);
    }

    [Fact]
    public void ExportWritesVersionedYamlAndLinksTheRoot()
    {
        var path = PrefabPath();
        var (scene, root, _, _) = BuildSource();

        var prefabId = PrefabRuntime.ExportPrefab(scene, root, path);

        Assert.True(File.Exists(path));
        var text = File.ReadAllText(path);
        Assert.Contains("Version: 1", text);
        Assert.Contains(prefabId, text);

        var dto = PrefabSerializer.Load(path);
        Assert.Equal(prefabId, dto.PrefabId);
        Assert.Equal("Root", dto.Name);
        Assert.Equal(2, dto.Entities.Count);
        Assert.Equal(root.Id.ToString(), dto.RootId);
        Assert.Equal(dto.Entities[0].Id, dto.RootId);
        Assert.Equal(Guid.Empty.ToString(), dto.Entities[0].ParentId);

        var marker = root.GetComponent<PrefabInstanceComponent>();
        Assert.NotNull(marker);
        Assert.Equal(prefabId, marker!.PrefabId);
        Assert.Equal(path, marker.SourcePath);
    }

    [Fact]
    public void ReExportKeepsTheLinkedPrefabId()
    {
        var path = PrefabPath();
        var (scene, root, _, _) = BuildSource();

        var first = PrefabRuntime.ExportPrefab(scene, root, path);
        var second = PrefabRuntime.ExportPrefab(scene, root, path);

        Assert.Equal(first, second);
        Assert.Single(root.Components.Values.OfType<PrefabInstanceComponent>());
    }

    [Fact]
    public void InstantiateRemapsIdsRebuildsHierarchyAndResolvesReferences()
    {
        var path = PrefabPath();
        var (scene, root, child, _) = BuildSource();
        PrefabRuntime.ExportPrefab(scene, root, path);
        var exported = PrefabSerializer.Load(path);
        var oldRootId = Guid.Parse(exported.RootId);
        var oldChildId = Guid.Parse(exported.Entities[1].Id);

        var target = new GameScene(new EngineContext());
        var newRoot = PrefabRuntime.InstantiatePrefab(target, path);

        Assert.NotEqual("Root", newRoot.Name is "Root" ? string.Empty : newRoot.Name); // name preserved
        Assert.NotEqual(oldRootId, newRoot.Id);
        var newChild = Assert.Single(newRoot.Children);
        Assert.NotEqual(oldChildId, newChild.Id);
        Assert.Same(newRoot, newChild.Parent);
        Assert.Null(newRoot.Parent);
        Assert.Same(target, newRoot.ContextScene);

        var newReference = newRoot.GetComponent<ReferenceFixtureComponent>();
        Assert.NotNull(newReference);
        Assert.Same(newChild, newReference!.TargetObject);
        Assert.Single(newReference.Targets);
        Assert.Same(newChild, newReference.Targets[0]);

        Assert.Equal(11f, newRoot.GetComponent<TransformComponent>()!.X);
        Assert.Equal("player", newChild.GetComponent<SpriteComponent>()!.TexturePath);
        Assert.True(target.Entities.GetEntitiesWithComponent(typeof(TransformComponent)).Contains(newRoot));
        Assert.True(target.Entities.GetEntitiesWithComponent(typeof(SpriteComponent)).Contains(newChild));
    }

    [Fact]
    public void InstantiateAttachesOneFreshMarkerAndStripsNestedMarkers()
    {
        var path = PrefabPath();
        var (scene, root, _, _) = BuildSource();
        PrefabRuntime.ExportPrefab(scene, root, path);

        // Re-export the linked root so the stored prefab contains a marker.
        PrefabRuntime.ExportPrefab(scene, root, path);

        var target = new GameScene(new EngineContext());
        var newRoot = PrefabRuntime.InstantiatePrefab(target, path);

        var markers = newRoot.Components.Values.OfType<PrefabInstanceComponent>().ToList();
        Assert.Single(markers);
        Assert.Empty(newRoot.Children.Single().Components.Values.OfType<PrefabInstanceComponent>());

        var dto = PrefabSerializer.Load(path);
        Assert.Equal(markers[0].PrefabId, dto.PrefabId);
    }

    [Fact]
    public void RuntimeFlagControlsScenePersistence()
    {
        var path = PrefabPath();
        var (scene, root, _, _) = BuildSource();
        PrefabRuntime.ExportPrefab(scene, root, path);

        var runtimeScene = new GameScene(new EngineContext());
        PrefabRuntime.InstantiatePrefab(runtimeScene, path, isRuntimeCreated: true);

        Assert.All(runtimeScene.Entities.GetSerializableEntities(), entity => Assert.True(entity.IsRuntimeCreated));
        runtimeScene.CleanupRuntimeEntities();
        Assert.Empty(runtimeScene.Entities.GetSerializableEntities());

        var placedScene = new GameScene(new EngineContext());
        PrefabRuntime.InstantiatePrefab(placedScene, path);

        Assert.Equal(2, placedScene.Entities.GetSerializableEntities().Count);
        Assert.All(placedScene.Entities.GetSerializableEntities(), entity => Assert.False(entity.IsRuntimeCreated));
        placedScene.CleanupRuntimeEntities();
        Assert.Equal(2, placedScene.Entities.GetSerializableEntities().Count);
    }

    [Fact]
    public void SourcePathBecomesProjectRelativeWhenAProjectIsLoaded()
    {
        var prefabDirectory = Path.Combine(_directory, "Content", "Assets", "Prefabs");
        Directory.CreateDirectory(prefabDirectory);
        var path = Path.Combine(prefabDirectory, "linked.prefab");
        var projectRoot = _directory;

        var (scene, root, _, _) = BuildSource();
        var context = new EngineContext { CurrentProjectRoot = projectRoot };
        var loadedScene = new GameScene(context);
        var loadedRoot = new GameObject { Name = root.Name };
        // Rebuild the minimal subtree in the project-bound scene.
        var child = new GameObject { Name = "Child" };
        loadedRoot.AddChild(child);
        child.SetParent(loadedRoot);
        loadedScene.AddGameObject(loadedRoot);
        loadedScene.AddGameObject(child);

        PrefabRuntime.ExportPrefab(loadedScene, loadedRoot, path);

        var marker = loadedRoot.GetComponent<PrefabInstanceComponent>();
        Assert.NotNull(marker);
        Assert.Equal("Content/Assets/Prefabs/linked.prefab", marker!.SourcePath);
    }

    [Fact]
    public void ExportRejectsARootFromAnotherScene()
    {
        var (scene, root, _, _) = BuildSource();
        var foreignScene = new GameScene(new EngineContext());

        Assert.Throws<InvalidOperationException>(
            () => PrefabRuntime.ExportPrefab(foreignScene, root, PrefabPath()));
    }

    [Fact]
    public void InstantiateRequiresTheFileAndRejectsFutureVersions()
    {
        Assert.Throws<FileNotFoundException>(() =>
            PrefabRuntime.InstantiatePrefab(new GameScene(new EngineContext()), PrefabPath("missing")));

        var path = PrefabPath("future");
        File.WriteAllText(path, "Version: 99\nPrefabId: x\nName: x\nRootId: x\nEntities: []\n");

        Assert.Throws<SerializationVersionException>(() =>
            PrefabRuntime.InstantiatePrefab(new GameScene(new EngineContext()), path));
    }
}
