using System.Text.Json;
using Editor.Backend.Commands;
using Editor.Backend.Events;
using Editor.Backend.Projects;
using Editor.Backend.Scenes;
using Editor.Backend.Session;
using Editor.Backend.Settings;
using Editor.Backend.Timelines;
using Engine.Core.Serialization;
using Xunit;

namespace Editor.Backend.Tests;

/// <summary>
/// Contract tests for the timeline asset bridge: <c>timeline.save</c> writes
/// only asset files under the project's Timelines folder and emits
/// <see cref="EditorEventTypes.ProjectFilesChanged"/>, list/get return
/// project-relative paths, and malformed input is rejected.
/// </summary>
public sealed class TimelineBackendTests
{
    [Fact]
    public async Task SaveCreatesTimelineFileAndEmitsProjectFilesChanged()
    {
        using var fixture = new TimelineFixture();

        var result = await fixture.DispatchAsync("timeline.save", new
        {
            name = "Intro",
            chains = new object[]
            {
                new
                {
                    name = "intro",
                    actions = new object[]
                    {
                        new { type = "wait", seconds = 1.5f },
                        new { type = "event", targetGameObjectId = Guid.NewGuid().ToString(), targetComponentTypeName = "TimelineTestReceiver", methodName = "Ping" },
                    },
                },
            },
        });

        Assert.True(result.Success, FailureMessage(result));
        var savedPath = Path.Combine(fixture.Root, "Content", "Assets", "Timelines", "Intro.timeline");
        Assert.True(File.Exists(savedPath), $"expected {savedPath} to exist");
        Assert.Single(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        Assert.DoesNotContain(result.Events, item => item.Type == EditorEventTypes.DirtyStateChanged);
        Assert.DoesNotContain(fixture.Root, result.Output.GetRawText(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SaveWithoutPathCollidesWithNumericSuffix()
    {
        using var fixture = new TimelineFixture();
        var request = new
        {
            name = "Intro",
            chains = new object[] { new { name = "intro", actions = Array.Empty<object>() } },
        };

        var first = await fixture.DispatchAsync("timeline.save", request);
        var second = await fixture.DispatchAsync("timeline.save", request);

        Assert.True(first.Success, FailureMessage(first));
        Assert.True(second.Success, FailureMessage(second));
        Assert.Equal("Content/Assets/Timelines/Intro.timeline", Deserialize<TimelineSaveDto>(first.Output).RelativePath);
        Assert.Equal("Content/Assets/Timelines/Intro (2).timeline", Deserialize<TimelineSaveDto>(second.Output).RelativePath);
    }

    [Fact]
    public async Task ListReturnsSavedTimelinesWithCounts()
    {
        using var fixture = new TimelineFixture();
        await SaveIntro(fixture);

        var result = await fixture.DispatchAsync("timeline.list", new { });

        Assert.True(result.Success, FailureMessage(result));
        Assert.Empty(result.Events);
        var dto = Deserialize<TimelineListDto>(result.Output);
        var entry = Assert.Single(dto.Timelines, item => item.RelativePath == "Content/Assets/Timelines/Intro.timeline");
        Assert.Equal("Intro", entry.Name);
        Assert.Equal(1, entry.ChainCount);
        Assert.Equal(2, entry.ActionCount);
        Assert.Null(entry.Issue);
    }

    [Fact]
    public async Task GetReturnsChainsWithWaitAndEventActions()
    {
        using var fixture = new TimelineFixture();
        var targetId = Guid.NewGuid().ToString();
        await SaveIntro(fixture, targetId);

        var result = await fixture.DispatchAsync("timeline.get", new { path = "Content/Assets/Timelines/Intro.timeline" });

        Assert.True(result.Success, FailureMessage(result));
        var dto = Deserialize<TimelineDetailDto>(result.Output);
        Assert.Equal("Content/Assets/Timelines/Intro.timeline", dto.RelativePath);
        Assert.Equal("Intro", dto.Name);
        var chain = Assert.Single(dto.Chains);
        Assert.Equal("intro", chain.Name);
        Assert.Equal(2, chain.Actions.Count);
        Assert.Equal("wait", chain.Actions[0].Type);
        Assert.Equal(1.5f, chain.Actions[0].Seconds);
        Assert.Equal("event", chain.Actions[1].Type);
        Assert.Equal(targetId, chain.Actions[1].TargetGameObjectId);
        Assert.Equal("TimelineTestReceiver", chain.Actions[1].TargetComponentTypeName);
        Assert.Equal("Ping", chain.Actions[1].MethodName);
    }

    [Fact]
    public async Task SaveRejectsDuplicateChainNames()
    {
        using var fixture = new TimelineFixture();

        var result = await fixture.DispatchAsync("timeline.save", new
        {
            name = "Broken",
            chains = new object[]
            {
                new { name = "intro", actions = Array.Empty<object>() },
                new { name = "Intro", actions = Array.Empty<object>() },
            },
        });

        Assert.False(result.Success);
        Assert.DoesNotContain(result.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        Assert.Contains(result.Events, item =>
            item.Type == EditorEventTypes.CommandFailed &&
            item.Payload.GetRawText().Contains("duplicate", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task SavePreservesUnknownActionTypesAndRejectsNegativeWaits()
    {
        using var fixture = new TimelineFixture();

        // Unimplemented type tokens are opaque passthrough: they save, and a
        // later timeline.get reports the raw token back unchanged so files
        // round-trip until the type gets real semantics.
        var passthrough = await fixture.DispatchAsync("timeline.save", new
        {
            name = "ForwardCompat",
            chains = new object[] { new { name = "intro", actions = new object[] { new { type = "wiggle" } } } },
        });

        Assert.True(passthrough.Success, FailureMessage(passthrough));
        Assert.Single(passthrough.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
        var savedPath = Path.Combine(fixture.Root, "Content", "Assets", "Timelines", "ForwardCompat.timeline");
        Assert.True(File.Exists(savedPath), $"expected {savedPath} to exist");

        var readback = await fixture.DispatchAsync("timeline.get", new { path = "Content/Assets/Timelines/ForwardCompat.timeline" });
        Assert.True(readback.Success, FailureMessage(readback));
        var dto = Deserialize<TimelineDetailDto>(readback.Output);
        var action = Assert.Single(dto.Chains[0].Actions);
        Assert.Equal("wiggle", action.Type);

        // Empty type tokens are still rejected outright.
        var missingType = await fixture.DispatchAsync("timeline.save", new
        {
            name = "Broken",
            chains = new object[] { new { name = "intro", actions = new object[] { new { type = "" } } } },
        });

        Assert.False(missingType.Success);
        Assert.DoesNotContain(missingType.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);

        var negativeWait = await fixture.DispatchAsync("timeline.save", new
        {
            name = "Broken",
            chains = new object[] { new { name = "intro", actions = new object[] { new { type = "wait", seconds = -1f } } } },
        });

        Assert.False(negativeWait.Success);
        Assert.DoesNotContain(negativeWait.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    [Fact]
    public async Task SaveRejectsEventWithoutTargetIdAndPathsOutsideTheProject()
    {
        using var fixture = new TimelineFixture();

        var missingTarget = await fixture.DispatchAsync("timeline.save", new
        {
            name = "Broken",
            chains = new object[] { new { name = "intro", actions = new object[] { new { type = "event", methodName = "Ping" } } } },
        });

        Assert.False(missingTarget.Success);
        Assert.DoesNotContain(missingTarget.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);

        var escape = await fixture.DispatchAsync("timeline.save", new
        {
            relativePath = "../../Escaped.timeline",
            name = "Escaped",
            chains = new object[] { new { name = "intro", actions = Array.Empty<object>() } },
        });

        Assert.False(escape.Success);
        Assert.DoesNotContain(escape.Events, item => item.Type == EditorEventTypes.ProjectFilesChanged);
    }

    private static async Task SaveIntro(TimelineFixture fixture, string? targetId = null)
    {
        var result = await fixture.DispatchAsync("timeline.save", new
        {
            name = "Intro",
            chains = new object[]
            {
                new
                {
                    name = "intro",
                    actions = new object[]
                    {
                        new { type = "wait", seconds = 1.5f },
                        new { type = "event", targetGameObjectId = targetId ?? Guid.NewGuid().ToString(), targetComponentTypeName = "TimelineTestReceiver", methodName = "Ping" },
                    },
                },
            },
        });
        Assert.True(result.Success, FailureMessage(result));
    }

    private static string FailureMessage(CommandResult result)
    {
        var events = string.Join("; ", result.Events.Select(item => $"{item.Type}: {item.Payload.GetRawText()}"));
        return $"{result.Error} | output={result.Output.GetRawText()} | events=[{events}]";
    }

    private static T Deserialize<T>(JsonElement output)
        where T : notnull
        => output.Deserialize<T>(new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
           ?? throw new InvalidOperationException($"Could not deserialize {typeof(T).Name}.");

    private sealed class TimelineFixture : IDisposable
    {
        private readonly string _container;
        private readonly EditorSceneSession _session;
        private readonly EventBus _eventBus;
        private readonly CommandDispatcher _dispatcher;
        private readonly IDisposable _subscription;

        public TimelineFixture()
        {
            _container = Path.Combine(Path.GetTempPath(), "t2d-timeline-tests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_container);
            var settings = new UserSettingsService(Path.Combine(_container, "settings.json"));
            var projects = new ProjectService(settings, new FakeRecycleBinDeleter());
            var info = projects.CreateAsync(_container, "TimelineFixture", new[] { "Desktop" })
                .GetAwaiter().GetResult();
            Root = info.RootPath;

            _session = new EditorSceneSession(settings);
            _session.OpenProject(info);

            var catalog = new CommandCatalog();
            TimelineCommands.Register(catalog, new TimelineToolService(_session));

            _eventBus = new EventBus();
            _subscription = _eventBus.Subscribe(Published.Add);
            _dispatcher = new CommandDispatcher(
                catalog,
                _eventBus,
                new DirtyState(_eventBus),
                new UndoStack());
        }

        public string Root { get; }

        public List<EditorEvent> Published { get; } = new();

        public Task<CommandResult> DispatchAsync(string id, object input)
            => _dispatcher.DispatchAsync(new CommandRequest(
                id,
                JsonSerializer.SerializeToElement(input)));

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
        public void DeleteFile(string path)
        {
        }

        public void DeleteDirectory(string path)
        {
        }
    }
}
