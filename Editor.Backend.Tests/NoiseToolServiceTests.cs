using Editor.Backend.Graphs;
using Editor.Backend.Scenes;
using Editor.Backend.Settings;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// The preview safeguard: an unpreviewable graph (e.g. two root output nodes
/// right after dropping a second noise source, before wiring it into a math
/// combine) is a normal mid-editing state. <see cref="NoiseToolService.Preview"/>
/// must report it as a result with <see cref="NoisePreviewDto.Error"/> set —
/// never throw, because a thrown command failure emits <c>CommandFailed</c>,
/// and every emitted event is broadcast to the webviews from the bridge's
/// background delivery thread (see docs/10-known-issues.md).
/// </summary>
public sealed class NoiseToolServiceTests : IDisposable
{
    private readonly string _root;
    private readonly UserSettingsService _settings;
    private readonly EditorSceneSession _session;
    private readonly NoiseToolService _service;

    public NoiseToolServiceTests()
    {
        _root = Path.Combine(Path.GetTempPath(), $"t2d-noise-tool-{Guid.NewGuid():N}");
        Directory.CreateDirectory(_root);
        _settings = new UserSettingsService(Path.Combine(_root, "settings.json"));
        _session = new EditorSceneSession(_settings);
        _service = new NoiseToolService(_session);
    }

    public void Dispose()
    {
        _session.Clear();
        try
        {
            if (Directory.Exists(_root))
                Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Preview_TwoRootInlineGraph_ReturnsErrorInsteadOfThrowing()
    {
        var request = new NoisePreviewRequest
        {
            Graph = TwoUnconnectedNoiseNodes("NewNoise"),
        };

        var result = _service.Preview(request);

        Assert.NotNull(result.Error);
        Assert.Contains("2 root output nodes", result.Error, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(string.Empty, result.ImageDataUrl);
        Assert.Equal("error", result.Source);
    }

    [Fact]
    public void Preview_MissingPath_ReturnsErrorInsteadOfThrowing()
    {
        var request = new NoisePreviewRequest { Path = "does/not/exist" };

        var result = _service.Preview(request);

        Assert.NotNull(result.Error);
        Assert.Equal(string.Empty, result.ImageDataUrl);
    }

    private static SaveGraphRequest TwoUnconnectedNoiseNodes(string name, int nodeCount = 2)    {
        var request = new SaveGraphRequest
        {
            Name = name,
            DatabaseName = string.Empty,
            Nodes = new List<SaveGraphNodeRequest>(),
            Edges = new List<SaveGraphEdgeRequest>(),
        };
        var ids = new[] { "start", "worley1", "extra1" };
        for (var index = 0; index < Math.Min(nodeCount, ids.Length); index++)
        {
            request.Nodes!.Add(new SaveGraphNodeRequest
            {
                Id = ids[index],
                Type = "noise.perlin",
                X = 60 + index * 120,
                Y = 60,
                Properties = new Dictionary<string, object?> { { "seed", index } },
            });
        }

        return request;
    }
}
