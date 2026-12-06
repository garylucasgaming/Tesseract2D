using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Engine.Core.Serialization;
using System;
using System.Collections.Generic;
using System.IO;
using Xunit;
using GameComponent = Engine.Core.ECS.GameComponent;

namespace Engine.Tests;

public class TimelineTests
{
    private static TimelineAction Wait(float seconds) => new()
    {
        Kind = TimelineActionKind.Wait,
        Seconds = seconds,
    };

    private static TimelineAction EventAction(string componentType, string method, Guid? targetId = null) => new()
    {
        Kind = TimelineActionKind.Event,
        TargetGameObjectId = targetId ?? Guid.NewGuid(),
        TargetComponentTypeName = componentType,
        MethodName = method,
    };

    // --- runtime model -------------------------------------------------------

    [Fact]
    public void FindChainIsCaseInsensitiveAndMissingReturnsNull()
    {
        var timeline = new Timeline
        {
            Name = "t",
            Chains = { new TimelineChain { Name = "Intro", Actions = { Wait(1f) } } },
        };

        Assert.Same(timeline.Chains[0], timeline.FindChain("intro"));
        Assert.Null(timeline.FindChain("nope"));
        Assert.Null(timeline.FindChain(""));
    }

    [Fact]
    public void TotalDurationSumsOnlyWaits()
    {
        var chain = new TimelineChain
        {
            Name = "intro",
            Actions =
            {
                Wait(1.5f),
                EventAction("T", "Ping"),
                Wait(0.5f),
                EventAction("T", "Ping"),
            },
        };

        Assert.Equal(2f, chain.TotalDuration);
    }

    // --- playback walk -------------------------------------------------------

    [Fact]
    public void PlaybackDelaysEventsByWaitsAndFiresInOrder()
    {
        var fired = new List<string>();
        var chain = new TimelineChain
        {
            Name = "intro",
            Actions =
            {
                Wait(1f),
                EventAction("T", "A"),
                EventAction("T", "B"),
                Wait(0.5f),
                EventAction("T", "C"),
            },
        };
        var playback = new TimelineChainPlayback(chain, chain.Name);

        // 0.4s into the first wait: nothing yet.
        Assert.True(playback.Advance(0.4f, _ => null));
        Assert.Empty(fired);

        // Crosses the 1s mark: both events fire in order, same frame.
        Assert.True(playback.Advance(0.7f, action => { fired.Add(action.MethodName); return null; }));
        Assert.Equal(new[] { "A", "B" }, fired);
        Assert.Equal(3, playback.NextActionIndex);

        // 0.25s into the second wait: still holding.
        Assert.True(playback.Advance(0.25f, action => { fired.Add(action.MethodName); return null; }));
        Assert.Equal(2, fired.Count);

        // Crosses the 0.5s mark: last event fires and the chain finishes.
        Assert.False(playback.Advance(0.3f, action => { fired.Add(action.MethodName); return null; }));
        Assert.Equal(new[] { "A", "B", "C" }, fired);
        Assert.Equal(5, playback.NextActionIndex);
    }

    [Fact]
    public void PlaybackWithNoLeadingWaitFiresImmediately()
    {
        var fired = new List<string>();
        var chain = new TimelineChain
        {
            Name = "instant",
            Actions = { EventAction("T", "A") },
        };
        var playback = new TimelineChainPlayback(chain, chain.Name);

        Assert.False(playback.Advance(0.016f, action => { fired.Add(action.MethodName); return null; }));
        Assert.Equal(new[] { "A" }, fired);
    }

    [Fact]
    public void PlaybackWaitsHandleZeroAndClampedNegativeSeconds()
    {
        var fired = new List<string>();
        var chain = new TimelineChain
        {
            Name = "zero",
            Actions =
            {
                Wait(-3f), // clamped to zero: no delay
                EventAction("T", "A"),
                Wait(0f),
                EventAction("T", "B"),
            },
        };
        var playback = new TimelineChainPlayback(chain, chain.Name);

        Assert.False(playback.Advance(0.016f, action => { fired.Add(action.MethodName); return null; }));
        Assert.Equal(new[] { "A", "B" }, fired);
    }

    // --- serialization -------------------------------------------------------

    [Fact]
    public void SerializerRoundTripsTimeline()
    {
        var targetId = Guid.NewGuid();
        var timeline = new Timeline
        {
            Name = "RoundTrip",
            Chains =
            {
                new TimelineChain
                {
                    Name = "intro",
                    Actions =
                    {
                        Wait(1.5f),
                        EventAction("TimelineTestReceiver", "Ping", targetId),
                        Wait(0.5f),
                        EventAction("TimelineTestReceiver", "Reset", targetId),
                    },
                },
                new TimelineChain { Name = "second", Actions = { EventAction("T", "Go", Guid.Empty) } },
            },
        };

        var path = Path.Combine(Path.GetTempPath(), $"timeline-test-{Guid.NewGuid():N}.timeline");
        try
        {
            TimelineSerializer.Save(timeline, path);
            var loaded = TimelineSerializer.Load(path);

            Assert.Equal("RoundTrip", loaded.Name);
            Assert.Equal(2, loaded.Chains.Count);
            Assert.Equal("intro", loaded.Chains[0].Name);

            var actions = loaded.Chains[0].Actions;
            Assert.Equal(4, actions.Count);
            Assert.Equal(TimelineActionKind.Wait, actions[0].Kind);
            Assert.Equal(1.5f, actions[0].Seconds);
            Assert.Equal(TimelineActionKind.Event, actions[1].Kind);
            Assert.Equal(targetId, actions[1].TargetGameObjectId);
            Assert.Equal("TimelineTestReceiver", actions[1].TargetComponentTypeName);
            Assert.Equal("Ping", actions[1].MethodName);
            Assert.Equal(0.5f, actions[2].Seconds);
            Assert.Equal("Reset", actions[3].MethodName);

            Assert.Equal(Guid.Empty, loaded.Chains[1].Actions[0].TargetGameObjectId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerRejectsNewerVersion()
    {
        var path = Path.Combine(Path.GetTempPath(), $"timeline-test-{Guid.NewGuid():N}.timeline");
        try
        {
            File.WriteAllText(path, "Version: 999\nName: future\n");
            Assert.ThrowsAny<Exception>(() => TimelineSerializer.Load(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerPreservesUnknownActionTypesAsRawPassthrough()
    {
        var path = Path.Combine(Path.GetTempPath(), $"timeline-test-{Guid.NewGuid():N}.timeline");
        try
        {
            File.WriteAllText(
                path,
                """
                Version: 1
                Name: Weird
                Chains:
                  - Name: intro
                    Actions:
                      - Type: Wiggle
                """);

            // Unknown tokens no longer poison the asset: they load as
            // Unknown/RawType so future schemas stay readable.
            var loaded = TimelineSerializer.Load(path);
            var action = Assert.Single(loaded.Chains[0].Actions);
            Assert.Equal(TimelineActionKind.Unknown, action.Kind);
            Assert.Equal("Wiggle", action.RawType);

            // ...and saving writes the raw token back verbatim.
            TimelineSerializer.Save(loaded, path);
            var reloaded = TimelineSerializer.Load(path);
            var roundTripped = Assert.Single(reloaded.Chains[0].Actions);
            Assert.Equal(TimelineActionKind.Unknown, roundTripped.Kind);
            Assert.Equal("Wiggle", roundTripped.RawType);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SerializerMapsMissingWaitSecondsToZero()
    {
        var path = Path.Combine(Path.GetTempPath(), $"timeline-test-{Guid.NewGuid():N}.timeline");
        try
        {
            File.WriteAllText(
                path,
                """
                Version: 1
                Name: Defaults
                Chains:
                  - Name: intro
                    Actions:
                      - Type: wait
                      - Type: event
                """);

            var loaded = TimelineSerializer.Load(path);

            var actions = loaded.Chains[0].Actions;
            Assert.Equal(2, actions.Count);
            Assert.Equal(0f, actions[0].Seconds);
            Assert.Equal(Guid.Empty, actions[1].TargetGameObjectId);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // --- end-to-end system loop ----------------------------------------------

    private sealed class TimelineTestReceiver : GameComponent
    {
        public List<string> Calls { get; } = new();

        public void Ping() => Calls.Add("Ping");

        public void Reset() => Calls.Add("Reset");
    }

    /// <summary>Temp project with a Timelines asset folder; swaps EngineContext.Current.</summary>
    private sealed class TimelineProjectFixture : IDisposable
    {
        public TimelineProjectFixture()
        {
            Root = Path.Combine(Path.GetTempPath(), $"t2d-timeline-tests-{Guid.NewGuid():N}");
            Directory.CreateDirectory(Path.Combine(Root, "Content", "Assets", "Timelines"));

            _previousContext = EngineContext.Current;
            EngineContext.Current = new EngineContext { CurrentProjectRoot = Root };
        }

        public string Root { get; }

        private readonly EngineContext _previousContext;

        public void WriteTimeline(string assetKey, Timeline timeline)
        {
            var path = Path.Combine(Root, "Content", "Assets", "Timelines",
                assetKey.Replace('/', Path.DirectorySeparatorChar) + ".timeline");
            TimelineSerializer.Save(timeline, path);
        }

        public void Dispose()
        {
            EngineContext.Current = _previousContext;
            try
            {
                Directory.Delete(Root, recursive: true);
            }
            catch (IOException)
            {
                // Best effort: temp cleanup must never fail the test.
            }
        }
    }

    [Fact]
    public void SystemFiresChainEventsThroughGameEventsAndDropsFinishedPlaybacks()
    {
        using var fixture = new TimelineProjectFixture();
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context);
        var scene = new GameScene(context, session: session);

        var target = scene.Spawn("Target");
        target.AddComponent<TimelineTestReceiver>();
        var receiver = target.GetComponent<TimelineTestReceiver>()!;

        var actor = scene.Spawn("Actor");
        var component = actor.AddComponent<TimelineComponent>();
        component.TimelinePath = "intro";

        fixture.WriteTimeline("intro", new Timeline
        {
            Name = "intro",
            Chains =
            {
                new TimelineChain
                {
                    Name = "intro",
                    Actions =
                    {
                        Wait(1f),
                        EventAction("TimelineTestReceiver", "Ping", target.Id),
                        EventAction("TimelineTestReceiver", "Ping", target.Id),
                        Wait(0.5f),
                        EventAction("TimelineTestReceiver", "Reset", target.Id),
                        EventAction("TimelineTestReceiver", "Ping", target.Id),
                    },
                },
            },
        });

        component.Play("intro");
        Assert.Single(component.ActiveChains);

        // 1s of waits spread over frames: the two Pings fire in order.
        for (var frame = 0; frame < 4; frame++)
        {
            scene.Update(0.25f, playModeActive: true);
        }

        Assert.Equal(new[] { "Ping", "Ping" }, receiver.Calls);

        // The remaining 0.5s wait, then Reset + final Ping; the chain then ends
        // and the playback is dropped (play-once).
        for (var frame = 0; frame < 4; frame++)
        {
            scene.Update(0.25f, playModeActive: true);
        }

        Assert.Equal(new[] { "Ping", "Ping", "Reset", "Ping" }, receiver.Calls);
        Assert.Empty(component.ActiveChains);
    }

    [Fact]
    public void StopClearsActiveChainsAndPlayRestartsTheChain()
    {
        using var fixture = new TimelineProjectFixture();
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context);
        var scene = new GameScene(context, session: session);

        var target = scene.Spawn("Target");
        target.AddComponent<TimelineTestReceiver>();
        var receiver = target.GetComponent<TimelineTestReceiver>()!;

        var actor = scene.Spawn("Actor");
        var component = actor.AddComponent<TimelineComponent>();
        component.TimelinePath = "intro";

        fixture.WriteTimeline("intro", new Timeline
        {
            Name = "intro",
            Chains =
            {
                new TimelineChain
                {
                    Name = "intro",
                    Actions =
                    {
                        Wait(1f),
                        EventAction("TimelineTestReceiver", "Ping", target.Id),
                    },
                },
            },
        });

        component.Play("intro");
        scene.Update(0.5f, playModeActive: true);
        Assert.Empty(receiver.Calls);

        component.Stop();
        Assert.Empty(component.ActiveChains);
        scene.Update(1f, playModeActive: true);
        Assert.Empty(receiver.Calls);

        // Restart from the top: the wait runs fully again, then Ping fires.
        component.Play("intro");
        scene.Update(0.75f, playModeActive: true);
        Assert.Empty(receiver.Calls);
        scene.Update(0.5f, playModeActive: true);
        Assert.Equal(new[] { "Ping" }, receiver.Calls);
        Assert.Empty(component.ActiveChains);
    }

    [Fact]
    public void DefaultChainFallsBackToFirstChainAndMissingChainIsIgnored()
    {
        using var fixture = new TimelineProjectFixture();
        var context = new EngineContext { PlayState = true };
        var session = new SessionGlobals(context);
        var scene = new GameScene(context, session: session);

        var target = scene.Spawn("Target");
        target.AddComponent<TimelineTestReceiver>();
        var receiver = target.GetComponent<TimelineTestReceiver>()!;

        var actor = scene.Spawn("Actor");
        var component = actor.AddComponent<TimelineComponent>();
        component.TimelinePath = "first";

        fixture.WriteTimeline("first", new Timeline
        {
            Name = "first",
            Chains =
            {
                new TimelineChain
                {
                    Name = "alpha",
                    Actions = { EventAction("TimelineTestReceiver", "Ping", target.Id) },
                },
            },
        });

        // Unknown chain names do not spawn a playback.
        component.Play("nope");
        Assert.Empty(component.ActiveChains);

        // Parameterless Play (the GameEvent-callable form) falls back to the
        // first chain when DefaultChain is empty, and fires immediately.
        component.Play();
        Assert.Single(component.ActiveChains);
        scene.Update(0.016f, playModeActive: true);
        Assert.Equal(new[] { "Ping" }, receiver.Calls);
    }

    // --- inspector schema ----------------------------------------------------

    [RequireComponent(typeof(TimelineSchemaDependencyComponent))]
    private sealed class TimelineSchemaSampleComponent : GameComponent
    {
        [Timeline]
        public string TimelinePath = "";
    }

    private sealed class TimelineSchemaDependencyComponent : GameComponent
    {
    }

    [Fact]
    public void SchemaBuilderMapsTimelineAttributeToTimelineWidgetAndReference()
    {
        var schema = ComponentInspectorSchemaBuilder.Build(typeof(TimelineSchemaSampleComponent));
        var field = Assert.Single(schema.Fields, candidate => candidate.Name == "TimelinePath");

        Assert.Equal("timeline", field.Widget);
        Assert.NotNull(field.References);
        Assert.Equal(typeof(Timeline).FullName, field.References!.AssetType);
    }
}
