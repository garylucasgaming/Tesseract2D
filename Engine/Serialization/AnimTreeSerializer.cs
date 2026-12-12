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
        public int Version { get; set; } = AnimTreeSerializer.FormatVersion;

        public string Name { get; set; } = string.Empty;

        /// <summary>Id of the state playback starts in (the implicit entry node).</summary>
        public string EntryStateId { get; set; } = string.Empty;

        /// <summary>
        /// Editor canvas position of the implicit Any State node. Additive
        /// fields — trees without them stay loadable (the editor falls back to
        /// its computed anchor), so the format version stays at 1.
        /// </summary>
        public float? AnyStateX { get; set; }
        public float? AnyStateY { get; set; }

        public List<AnimTreeAnimationDto> Animations { get; set; } = new();

        public List<AnimTreeStateDto> States { get; set; } = new();

        public List<AnimTreeTransitionDto> Transitions { get; set; } = new();
    }

    /// <summary>
    /// One animation clip node (new shape): everything intrinsic to the
    /// playback definition. States reference it by id — see
    /// <see cref="AnimTreeStateDto.AnimationId"/>.
    /// </summary>
    public sealed class AnimTreeAnimationDto
    {
        public string Id { get; set; } = string.Empty;

        /// <summary>Content asset key of the sheet texture (resolved via Spritesheet.TryLoad).</summary>
        public string SheetPath { get; set; } = string.Empty;

        /// <summary>Slice indices to play in order; empty means every cell of the sheet.</summary>
        public List<int> Frames { get; set; } = new();

        /// <summary>Playback defaults; a state override wins when set.</summary>
        public float? Fps { get; set; }
        public bool? Loop { get; set; }
        public float? Speed { get; set; }

        public List<AnimTreeCellEventDto> CellEvents { get; set; } = new();

        /// <summary>Editor canvas position of the animation node.</summary>
        public float X { get; set; }
        public float Y { get; set; }

        /// <summary>When true, cells that carry events are exposed as typed output ports on the node.</summary>
        public bool ExposeCellPorts { get; set; }
    }

    /// <summary>
    /// One playback state. The legacy inline fields (SheetPath, Frames,
    /// CellEvents, ExposeCellPorts) are load-only: trees authored before
    /// animations were separate nodes carry the payload on the state, and the
    /// loader synthesizes an implicit <see cref="AnimTreeAnimationDto"/> from
    /// it. Saves never write them — the tool migrates such trees to the new
    /// shape on save.
    /// </summary>
    public sealed class AnimTreeStateDto
    {
        public string Id { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        /// <summary>Id of the animation this state plays; empty when unbound.</summary>
        public string AnimationId { get; set; } = string.Empty;

        /// <summary>
        /// Legacy inline clip payload (load-only, never written on save): when
        /// present the loader moves it onto a synthesized implicit animation.
        /// </summary>
        public string SheetPath { get; set; } = string.Empty;

        /// <summary>Slice indices to play in order; empty means every cell of the sheet.</summary>
        public List<int> Frames { get; set; } = new();

        public List<AnimTreeCellEventDto> CellEvents { get; set; } = new();

        /// <summary>When true, cells that carry events are exposed as typed output ports on the node.</summary>
        public bool ExposeCellPorts { get; set; }

        /// <summary>Playback overrides; null keeps the bound animation's value.</summary>
        public float? Fps { get; set; }
        public bool? Loop { get; set; }
        public float? Speed { get; set; }

        /// <summary>Editor canvas position of the state node.</summary>
        public float X { get; set; }
        public float Y { get; set; }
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

    /// <summary>
    /// Save-side shape of one state: the pure machine node plus its binding
    /// and overrides. The legacy inline payload fields of
    /// <see cref="AnimTreeStateDto"/> are load-only and never written — saving
    /// a legacy tree through this serializer migrates it to the new shape.
    /// </summary>
    public sealed class AnimTreeStateSaveDto
    {
        public string Id { get; set; } = string.Empty;

        public string DisplayName { get; set; } = string.Empty;

        /// <summary>Id of the animation this state plays; empty when unbound.</summary>
        public string AnimationId { get; set; } = string.Empty;

        /// <summary>Playback overrides; null keeps the bound animation's value.</summary>
        public float? Fps { get; set; }
        public bool? Loop { get; set; }
        public float? Speed { get; set; }

        /// <summary>Editor canvas position of the state node.</summary>
        public float X { get; set; }
        public float Y { get; set; }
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

    /// <summary>
    /// The new-shape file contract: animations are their own list and states
    /// reference them by id. Written by <see cref="AnimTreeSerializer.Save"/>;
    /// <see cref="AnimTreeDataDto"/> remains the load contract so legacy trees
    /// with inline state payloads keep loading (hybrid format).
    /// </summary>
    public sealed class AnimTreeSaveDataDto
    {
        public int Version { get; set; } = AnimTreeSerializer.FormatVersion;

        public string Name { get; set; } = string.Empty;

        public string EntryStateId { get; set; } = string.Empty;

        public float? AnyStateX { get; set; }
        public float? AnyStateY { get; set; }

        public List<AnimTreeAnimationDto> Animations { get; set; } = new();

        public List<AnimTreeStateSaveDto> States { get; set; } = new();

        public List<AnimTreeTransitionDto> Transitions { get; set; } = new();
    }

    public static class AnimTreeSerializer
    {
        /// <summary>Pinned AnimTree schema version; DTO defaults reference this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;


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

            var dto = new AnimTreeSaveDataDto
            {
                Name = tree.Name,
                EntryStateId = tree.EntryStateId,
                AnyStateX = tree.AnyStateX,
                AnyStateY = tree.AnyStateY,
            };

            foreach (var animation in tree.Animations)
            {
                var animationDto = new AnimTreeAnimationDto
                {
                    Id = animation.Id,
                    SheetPath = animation.SheetPath,
                    Fps = animation.Fps,
                    Loop = animation.Loop,
                    Speed = animation.Speed,
                    X = animation.X,
                    Y = animation.Y,
                    ExposeCellPorts = animation.ExposeCellPorts,
                };

                animationDto.Frames.AddRange(animation.Frames);
                foreach (var cellEvent in animation.CellEvents)
                {
                    animationDto.CellEvents.Add(new AnimTreeCellEventDto
                    {
                        CellIndex = cellEvent.CellIndex,
                        TargetGameObjectId = cellEvent.TargetGameObjectId,
                        TargetComponentTypeName = cellEvent.TargetComponentTypeName,
                        MethodName = cellEvent.MethodName,
                    });
                }

                dto.Animations.Add(animationDto);
            }

            foreach (var state in tree.States)
            {
                dto.States.Add(new AnimTreeStateSaveDto
                {
                    Id = state.Id,
                    DisplayName = state.DisplayName,
                    AnimationId = state.AnimationId,
                    Fps = state.Fps,
                    Loop = state.Loop,
                    Speed = state.Speed,
                    X = state.X,
                    Y = state.Y,
                });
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
                AnyStateX = dto.AnyStateX,
                AnyStateY = dto.AnyStateY,
            };

            foreach (var animationDto in dto.Animations ?? new List<AnimTreeAnimationDto>())
            {
                var animation = new AnimTreeAnimation
                {
                    Id = animationDto.Id,
                    SheetPath = animationDto.SheetPath,
                    Fps = animationDto.Fps,
                    Loop = animationDto.Loop,
                    Speed = animationDto.Speed,
                    X = animationDto.X,
                    Y = animationDto.Y,
                    ExposeCellPorts = animationDto.ExposeCellPorts,
                };

                animation.Frames.AddRange(animationDto.Frames ?? new List<int>());
                foreach (var cellEvent in animationDto.CellEvents ?? new List<AnimTreeCellEventDto>())
                {
                    animation.CellEvents.Add(new AnimTreeCellEvent
                    {
                        CellIndex = cellEvent.CellIndex,
                        TargetGameObjectId = cellEvent.TargetGameObjectId,
                        TargetComponentTypeName = cellEvent.TargetComponentTypeName,
                        MethodName = cellEvent.MethodName,
                    });
                }

                tree.Animations.Add(animation);
            }

            // Legacy states authored their clip inline (SheetPath etc. on the
            // state). The loader synthesizes one implicit animation per such
            // state with a stable derived id, so the runtime model is uniform:
            // every bound state resolves through ResolveStateAnimation.
            var takenAnimationIds = tree.Animations
                .Select(animation => animation.Id)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (var stateDto in dto.States ?? new List<AnimTreeStateDto>())
            {
                var state = new AnimTreeState
                {
                    Id = stateDto.Id,
                    DisplayName = stateDto.DisplayName,
                    Fps = stateDto.Fps,
                    Loop = stateDto.Loop,
                    Speed = stateDto.Speed,
                    X = stateDto.X,
                    Y = stateDto.Y,
                };

                if (HasInlineAnimationPayload(stateDto))
                {
                    // The inline payload always wins for its own state; when
                    // the authored/hybrid id collides with another animation a
                    // numeric suffix keeps the synthesized clip distinct.
                    var baseId = string.IsNullOrWhiteSpace(stateDto.AnimationId)
                        ? $"anim-{state.Id}"
                        : stateDto.AnimationId.Trim();
                    var implicitId = UniqueAnimationId(baseId, takenAnimationIds);
                    var implicitAnimation = new AnimTreeAnimation
                    {
                        Id = implicitId,
                        SheetPath = stateDto.SheetPath,
                        // Overrides stay on the state, exactly as legacy trees
                        // played them; the synthesized clip carries no playback
                        // values of its own. Placed to the left of the state
                        // node so the migrated graph shows both nodes instead
                        // of stacking them.
                        X = stateDto.X - 240f,
                        Y = stateDto.Y,
                        ExposeCellPorts = stateDto.ExposeCellPorts,
                    };
                    implicitAnimation.Frames.AddRange(stateDto.Frames ?? new List<int>());
                    foreach (var cellEvent in stateDto.CellEvents ?? new List<AnimTreeCellEventDto>())
                    {
                        implicitAnimation.CellEvents.Add(new AnimTreeCellEvent
                        {
                            CellIndex = cellEvent.CellIndex,
                            TargetGameObjectId = cellEvent.TargetGameObjectId,
                            TargetComponentTypeName = cellEvent.TargetComponentTypeName,
                            MethodName = cellEvent.MethodName,
                        });
                    }

                    tree.Animations.Add(implicitAnimation);
                    state.AnimationId = implicitId;
                }
                else
                {
                    state.AnimationId = stateDto.AnimationId?.Trim() ?? string.Empty;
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

        /// <summary>
        /// Whether a state carries the legacy inline clip payload; empty values
        /// (a state saved in the new shape, with the fields at their defaults)
        /// never synthesize an animation.
        /// </summary>
        private static bool HasInlineAnimationPayload(AnimTreeStateDto stateDto) =>
            !string.IsNullOrWhiteSpace(stateDto.SheetPath) ||
            (stateDto.Frames is { Count: > 0 }) ||
            (stateDto.CellEvents is { Count: > 0 }) ||
            stateDto.ExposeCellPorts;

        /// <summary>
        /// Stable id for a synthesized implicit animation: derived from the
        /// state id (or the authored binding id in a hybrid file), with a
        /// numeric suffix when it would collide with an existing animation.
        /// </summary>
        private static string UniqueAnimationId(string baseId, ISet<string> takenIds)
        {
            var candidate = baseId;
            var index = 2;
            while (!takenIds.Add(candidate))
            {
                candidate = $"{baseId}{index}";
                index++;
            }

            return candidate;
        }
    }
}
