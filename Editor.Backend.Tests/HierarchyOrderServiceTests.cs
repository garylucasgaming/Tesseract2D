using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Xunit;

namespace Editor.Backend.Tests;

public sealed class HierarchyOrderServiceTests
{
    private const string ScenePath = "Content/Assets/Scenes/Level1.scene";
    private const string FirstId = "11111111-1111-4111-8111-111111111111";
    private const string ChildId = "22222222-2222-4222-8222-222222222222";
    private const string SecondId = "33333333-3333-4333-8333-333333333333";
    private const string ThirdId = "44444444-4444-4444-8444-444444444444";
    private const string StaleId = "99999999-9999-4999-8999-999999999999";

    [Fact]
    public async Task HierarchyOrderServiceAppendsMissingIdsAndPrunesStale()
    {
        var settings = new UserSettingsService(NewSettingsPath());
        await settings.SaveAsync(new UserSettingsDto
        {
            HierarchyOrderByScene = new Dictionary<string, List<string>>
            {
                [ScenePath] = new() { FirstId, StaleId, SecondId },
            },
        });
        var service = new HierarchyOrderService(settings);

        var ordered = service.ApplyOrder(ScenePath, new[] { SecondId, ThirdId, FirstId });

        Assert.Equal(new[] { FirstId, SecondId, ThirdId }, ordered);
    }

    [Fact]
    public async Task HierarchyOrderServiceMovesSiblingBeforeTarget()
    {
        var settings = new UserSettingsService(NewSettingsPath());
        var service = new HierarchyOrderService(settings);
        var current = CurrentHierarchy(FirstId, ChildId, SecondId);

        var result = await service.ReorderAsync(ScenePath, SecondId, FirstId, "before", current);

        Assert.Equal(0, result.Entities.Single(entity => entity.Id == SecondId).Order);
        Assert.Equal(1, result.Entities.Single(entity => entity.Id == FirstId).Order);
        Assert.Equal(2, result.Entities.Single(entity => entity.Id == ChildId).Order);
        Assert.Equal(
            new[] { SecondId, FirstId, ChildId },
            service.ApplyOrder(ScenePath, result.Entities.Select(entity => entity.Id).ToArray()));
    }

    [Fact]
    public async Task HierarchyOrderServiceMovesSiblingAfterTargetSubtree()
    {
        var settings = new UserSettingsService(NewSettingsPath());
        var service = new HierarchyOrderService(settings);
        var current = CurrentHierarchy(FirstId, ChildId, SecondId, ThirdId);

        var result = await service.ReorderAsync(ScenePath, ThirdId, FirstId, "after", current);

        Assert.Equal(0, result.Entities.Single(entity => entity.Id == FirstId).Order);
        Assert.Equal(1, result.Entities.Single(entity => entity.Id == ChildId).Order);
        Assert.Equal(2, result.Entities.Single(entity => entity.Id == ThirdId).Order);
        Assert.Equal(3, result.Entities.Single(entity => entity.Id == SecondId).Order);
    }

    private static SceneHierarchyDto CurrentHierarchy(params string[] ids)
    {
        var entities = new List<SceneEntityDto>();
        foreach (var id in ids)
        {
            var isChild = id == ChildId;
            entities.Add(new SceneEntityDto(
                id,
                isChild ? "Child" : $"Root {id}",
                isChild ? FirstId : null,
                entities.Count,
                isChild ? 1 : 0,
                true,
                Array.Empty<string>()));
        }

        return new SceneHierarchyDto("Level1", ScenePath, true, null, null, entities);
    }

    private static string NewSettingsPath()
        => Path.Combine(Path.GetTempPath(), $"t2d-hierarchy-order-{Guid.NewGuid():N}.json");
}
