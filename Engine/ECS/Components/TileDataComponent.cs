using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components
{

    public enum TileType
    {
        Water, Air, Grass, Stone

    }
    public class TileDataComponent : DataComponent
    {
       
        public override string DisplayName
        {
            get;
            set;
        }


        [Min(1)]
        [Step(1)]
        [Unit("px")]
        public int TileSize
        {
            get;set;
        }

        [EnumButtons]
        public TileType TileType {
            get; set;
        }

        public bool hasCollider { get; set; }

        /// <summary>
        /// Worldgen/runtime flag marking a walkable cell as a slope or stairs
        /// connecting adjacent z levels at the same (x, y). Engine.Core stores
        /// the flag only; consumers (layered pathfinding, rendering, movement)
        /// interpret it.
        /// </summary>
        public bool IsSlope { get; set; }

        /// <summary>
        /// Plain data tag names on this tile (per-tile-type defaults in the tile
        /// database, per-cell overrides in the painted grid). Nothing in
        /// Engine.Core interprets tag semantics; consumers (scripts, GameEvents,
        /// collision, pathfinding) read them.
        /// </summary>
        public List<string> Tags { get; set; } = new List<string>();

        /// <summary>
        /// Phase 6b: per-tile GameEvent reference (the inspector's GameEvent
        /// triple: target GameObject + component type + method). Fired via
        /// <see cref="TileEventTrigger"/> (play mode gameplay decides when —
        /// steps on a cell, interacts, etc.).
        /// </summary>
        public GameEvent TileEvent { get; set; } = new GameEvent();

        /// <summary>
        /// Serialized target key of <see cref="TileEvent"/> — the target
        /// GameObject's id as a "D"-format Guid string. Kept as a plain string
        /// because tile rows load from database/map files before scene entities
        /// exist (a live GameEvent target reference cannot round-trip through
        /// <see cref="Engine.Core.Serialization.ComponentSerializer"/> without
        /// an entity map), while strings survive both paths. The trigger helper
        /// re-resolves it against the scene at fire time; empty = no target.
        /// </summary>
        public string TileEventTargetId { get; set; } = string.Empty;

        /// <summary>
        /// Memberwise clone plus an independent tag list, so per-cell clones
        /// (editor undo journal, painted grid) never share tag mutations.
        /// The GameEvent is cloned too: it is mutable (cached delegate, target
        /// re-binding), so sharing one instance across painted cells of the
        /// same row would leak per-cell edits to every clone.
        /// </summary>
        public override object Clone()
        {
            var copy = (TileDataComponent)base.Clone();
            copy.Tags = new List<string>(Tags ?? new List<string>());
            var source = TileEvent;
            copy.TileEvent = new GameEvent
            {
                TargetGameObject = source?.TargetGameObject,
                TargetComponentTypeName = source?.TargetComponentTypeName ?? string.Empty,
                MethodName = source?.MethodName ?? string.Empty,
            };
            return copy;
        }
    }
}
