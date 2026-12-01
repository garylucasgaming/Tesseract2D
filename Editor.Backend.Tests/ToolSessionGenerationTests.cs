using Editor.Backend.Events;
using Editor.Backend.Settings;
using Editor.Backend.Tools;
using Xunit;

namespace Editor.Backend.Tests;

public class ToolSessionGenerationTests : IDisposable
{
    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly ToolRegistry _registry;
    private readonly ToolSession _session;

    public ToolSessionGenerationTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-tool-generation-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _registry = new ToolRegistry(BuiltInToolManifests.All, new[] { _root });
        _session = new ToolSession(_registry, _settings, new EventBus());
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task OpenAssignsFreshGenerationAfterClose()
    {
        await _session.InitializeAsync();
        var first = _session.Open(BuiltInToolIds.Hierarchy);
        Assert.True(first.Generation > 0);
        Assert.True(_session.Close(BuiltInToolIds.Hierarchy));

        var second = _session.Open(BuiltInToolIds.Hierarchy);

        Assert.NotEqual(first.Generation, second.Generation);
    }

    [Fact]
    public async Task RepeatedOpenWhileWindowIsOpenAssignsFreshGeneration()
    {
        await _session.InitializeAsync();
        var first = _session.Open(BuiltInToolIds.Hierarchy);

        var second = _session.Open(BuiltInToolIds.Hierarchy);

        Assert.NotEqual(first.Generation, second.Generation);
        Assert.Single(_session.ListWindows());
    }

    [Fact]
    public async Task TryCloseWithCurrentGenerationClosesTheWindow()
    {
        await _session.InitializeAsync();
        var window = _session.Open(BuiltInToolIds.Hierarchy);

        Assert.True(_session.TryClose(BuiltInToolIds.Hierarchy, window.Generation));
        Assert.Empty(_session.ListWindows());
    }

    [Fact]
    public async Task TryCloseWithStaleGenerationLeavesReopenedWindowOpen()
    {
        await _session.InitializeAsync();
        var first = _session.Open(BuiltInToolIds.Hierarchy);
        Assert.True(_session.Close(BuiltInToolIds.Hierarchy));
        var second = _session.Open(BuiltInToolIds.Hierarchy);

        Assert.False(_session.TryClose(BuiltInToolIds.Hierarchy, first.Generation));

        var surviving = Assert.Single(_session.ListWindows());
        Assert.Equal(second.Generation, surviving.Generation);
    }

    [Fact]
    public async Task UpdateGeometryWithStaleGenerationLeavesReopenedWindowUnchanged()
    {
        await _session.InitializeAsync();
        var first = _session.Open(BuiltInToolIds.Hierarchy);
        Assert.True(_session.Close(BuiltInToolIds.Hierarchy));
        _session.Open(BuiltInToolIds.Hierarchy);
        var staleGeometry = new WindowGeometryDto(10, 20, 640, 400);

        Assert.False(_session.UpdateGeometry(BuiltInToolIds.Hierarchy, staleGeometry, first.Generation));

        var surviving = Assert.Single(_session.ListWindows());
        Assert.NotEqual(staleGeometry, surviving.Geometry);
        var saved = await _settings.LoadAsync();
        Assert.False(saved.WindowGeometryById.TryGetValue(BuiltInToolIds.Hierarchy, out var savedGeometry)
                    && savedGeometry == staleGeometry);
    }
}
