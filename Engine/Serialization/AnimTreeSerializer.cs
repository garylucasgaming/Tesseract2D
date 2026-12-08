using Engine.Core.Runtime;
using Engine.Core.Utilities;
using System;
using System.IO;
using YamlDotNet.Serialization;
using YamlDotNet.Serialization.NamingConventions;

namespace Engine.Core.Serialization
{
    /// <summary>
    /// One <c>.animtree</c> asset: a Unity-Animator-style state machine over
    /// spritesheet playback, authored by the animation tree tool under the
    /// project's AnimTrees folder. Engine-owned and project-shared.
    /// </summary>
    public sealed class AnimTreeDataDto
    {
        public int Version { get; set; } = SerializationVersion.Current;

        public string Name { get; set; } = string.Empty;

        /// <summary>Id of the state playback starts in (the implicit entry node).</summary>
        public string EntryStateId { get; set; } = string.Empty;

        public List<AnimTreeStateDto> States { get; set; } = new();

        public List<AnimTreeTransitionDto> Transitions { get; set; } = new();
    }

    public sealed class AnimTreeStateDto
    {
        public string Id { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        /// <summary>Content asset key of the sheet texture (resolved via Spritesheet.TryLoad).</summary>
        public string SheetPath { get; set; } = string.Empty;

        /// <summary>Slice indices to play in order; empty means every cell of the sheet.</summary>
        public List<int> Frames { get; set; } = new();

        /// <summary>Playback overrides; null keeps the entity's AnimationComponent value.</summary>
        public float? Fps { get; set; }
        public bool? Loop { get; set; }
        public float? Speed { get; set; }

        public List<AnimTreeCellEventDto> CellEvents { get; set; } = new();

        /// <summary>Editor canvas position of the state node.</summary>
        public float X { get; set; }
        public float Y { get; set; }

        /// <summary>When true, cells that carry events are exposed as typed output ports on the node.</summary>
        public bool ExposeCellPorts { get; set; }
    }

    /// <summary>
    /// The serialized <see cref="GameEvent"/> triple (the same
    /// TargetGameObjectId / component / method form TimelineAction and
    /// ComponentSerializer's <c>$ref: GameEvent</c> use) attached to one sheet
    /// cell. Guid.Empty targets the tree's own entity.
    /// </summary>
    public sealed class AnimTreeCellEventDto
    {
        public int CellIndex { get; set; }

        public Guid TargetGameObjectId { get; set; } = Guid.Empty;

        public string TargetComponentTypeName { get; set; } = string.Empty;

        public string MethodName { get; set; } = string.Empty;
    }

    public sealed class AnimTreeTransitionDto
    {
        public string FromStateId { get; set; } = string.Empty;

        public string ToStateId { get; set; } = string.Empty;

        /// <summary>Trigger name fired via the runtime component's SetTrigger; empty when unused.</summary>
        public string Trigger { get; set; } = string.Empty;

        /// <summary>Component-data conditions, referenced by name — parameters are not stored on the tree.</summary>
        public List<AnimTreeConditionDto> Conditions { get; set; } = new();

        /// <summary>Auto-transition once playback passes this fraction (0..1) of the state's animation; 1 = on completion.</summary>
        public float ExitTimeFraction { get; set; } = 1f;

        /// <summary>
        /// Timer gate in seconds (Slice D); null keeps the transition on exit
        /// time. Additive field — trees without it stay loadable, so the format
        /// version stays at 1.
        /// </summary>
        public float? TimerSeconds { get; set; }

        /// <summary>Higher-priority transitions are evaluated first.</summary>
        public int Priority { get; set; }
    }

    public sealed class AnimTreeConditionDto
    {
        public string ComponentType { get; set; } = string.Empty;

        public string PropertyName { get; set; } = string.Empty;

        /// <summary>Comparison operator: ==, !=, &gt;, &lt;, IsTrue, IsFalse.</summary>
        public string Operator { get; set; } = string.Empty;

        /// <summary>Right-hand side as authored; the runtime parses it per operator.</summary>
        public string Value { get; set; } = string.Empty;
    }

    public static class AnimTreeSerializer
    {
        private static readonly ISerializer Serializer = new SerializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .Build();

        private static readonly IDeserializer Deserializer = new DeserializerBuilder()
            .WithNamingConvention(NullNamingConvention.Instance)
            .IgnoreUnmatchedProperties()
            .Build();

        public static void Save(AnimTree tree, string absoluteFilePath)
        {
            ArgumentNullException.ThrowIfNull(tree);

            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("An animation tree file path is required.", nameof(absoluteFilePath));

            var dto = new AnimTreeDataDto
            {
                Name = tree.Name,
                EntryStateId = tree.EntryStateId,
            };

            foreach (var state in tree.States)
            {
                var stateDto = new AnimTreeStateDto
                {
                    Id = state.Id,
                    DisplayName = state.DisplayName,
                    SheetPath = state.SheetPath,
                    Fps = state.Fps,
                    Loop = state.Loop,
                    Speed = state.Speed,
                    X = state.X,
                    Y = state.Y,
                    ExposeCellPorts = state.ExposeCellPorts,
                };

                stateDto.Frames.AddRange(state.Frames);
                foreach (var cellEvent in state.CellEvents)
                {
                    stateDto.CellEvents.Add(new AnimTreeCellEventDto
                    {
                        CellIndex = cellEvent.CellIndex,
                        TargetGameObjectId = cellEvent.TargetGameObjectId,
                        TargetComponentTypeName = cellEvent.TargetComponentTypeName,
                        MethodName = cellEvent.MethodName,
                    });
                }

                dto.States.Add(stateDto);
            }

            foreach (var transition in tree.Transitions)
            {
                var transitionDto = new AnimTreeTransitionDto
                {
                    FromStateId = transition.FromStateId,
                    ToStateId = transition.ToStateId,
                    Trigger = transition.Trigger,
                    ExitTimeFraction = transition.ExitTimeFraction,
                    TimerSeconds = transition.TimerSeconds,
                    Priority = transition.Priority,
                };

                foreach (var condition in transition.Conditions)
                {
                    transitionDto.Conditions.Add(new AnimTreeConditionDto
                    {
                        ComponentType = condition.ComponentType,
                        PropertyName = condition.PropertyName,
                        Operator = condition.Operator,
                        Value = condition.Value,
                    });
                }

                dto.Transitions.Add(transitionDto);
            }

            var directory = Path.GetDirectoryName(absoluteFilePath);
            if (!string.IsNullOrEmpty(directory))
                Directory.CreateDirectory(directory);

            using (var writer = File.CreateText(absoluteFilePath))
            {
                Serializer.Serialize(writer, dto);
            }

            Log.Info($"[AnimTreeSerializer] Saved animation tree '{dto.Name}' to {absoluteFilePath}");
        }

        public static AnimTree Load(string absoluteFilePath)
        {
            if (string.IsNullOrWhiteSpace(absoluteFilePath))
                throw new ArgumentException("An animation tree file path is required.", nameof(absoluteFilePath));

            if (!File.Exists(absoluteFilePath))
                throw new FileNotFoundException($"Animation tree file not found: {absoluteFilePath}", absoluteFilePath);

            AnimTreeDataDto? dto;
            using (var reader = File.OpenText(absoluteFilePath))
            {
                dto = Deserializer.Deserialize<AnimTreeDataDto>(reader);
            }

            if (dto is null)
                throw new InvalidOperationException($"[AnimTreeSerializer] '{absoluteFilePath}' did not contain an animation tree.");

            SerializationVersion.Validate(dto.Version, "AnimTree", absoluteFilePath);

            var tree = new AnimTree
            {
                Name = dto.Name,
                EntryStateId = dto.EntryStateId,
            };

            foreach (var stateDto in dto.States ?? new List<AnimTreeStateDto>())
            {
                var state = new AnimTreeState
                {
                    Id = stateDto.Id,
                    DisplayName = stateDto.DisplayName,
                    SheetPath = stateDto.SheetPath,
                    Fps = stateDto.Fps,
                    Loop = stateDto.Loop,
                    Speed = stateDto.Speed,
                    X = stateDto.X,
                    Y = stateDto.Y,
                    ExposeCellPorts = stateDto.ExposeCellPorts,
                };

                state.Frames.AddRange(stateDto.Frames ?? new List<int>());
                foreach (var cellEvent in stateDto.CellEvents ?? new List<AnimTreeCellEventDto>())
                {
                    state.CellEvents.Add(new AnimTreeCellEvent
                    {
                        CellIndex = cellEvent.CellIndex,
                        TargetGameObjectId = cellEvent.TargetGameObjectId,
                        TargetComponentTypeName = cellEvent.TargetComponentTypeName,
                        MethodName = cellEvent.MethodName,
                    });
                }

                tree.States.Add(state);
            }

            foreach (var transitionDto in dto.Transitions ?? new List<AnimTreeTransitionDto>())
            {
                var transition = new AnimTreeTransition
                {
                    FromStateId = transitionDto.FromStateId,
                    ToStateId = transitionDto.ToStateId,
                    Trigger = transitionDto.Trigger,
                    ExitTimeFraction = transitionDto.ExitTimeFraction,
                    TimerSeconds = transitionDto.TimerSeconds,
                    Priority = transitionDto.Priority,
                };

                foreach (var condition in transitionDto.Conditions ?? new List<AnimTreeConditionDto>())
                {
                    transition.Conditions.Add(new AnimTreeCondition
                    {
                        ComponentType = condition.ComponentType,
                        PropertyName = condition.PropertyName,
                        Operator = condition.Operator,
                        Value = condition.Value,
                    });
                }

                tree.Transitions.Add(transition);
            }

            return tree;
        }
    }
}
