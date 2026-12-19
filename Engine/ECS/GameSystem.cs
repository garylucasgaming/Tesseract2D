using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS
{

    // The non-generic baseline for global/infrastructure systems
    public abstract class GameSystem
    {
        public bool IsEnabled { get; set; } = true;

        public bool UsedInEditor { get; set; } = false;

        public SystemUpdatePolicy UpdatePolicy = SystemUpdatePolicy.FrameUpdate;


        public float UpdateInterval = 0.0f; // For FixedUpdate and EntityUpdate policies

       public float timer
        {
            get; set;
        } // Internal timer for FixedUpdate and EntityUpdate policies

       public bool shouldUpdate { get; set; } = true; // Internal flag to determine if the system should update this frame

        public GameScene? ContextScene { get; set; }

        // Default to null for global systems that don't belong to a specific component
        public abstract IComponentQuery RequiredComponents{ get; set; }

        /// <summary>
        /// Global/infrastructure systems that iterate scene-level data
        /// (tilemaps, nav meshes) rather than entity components run with a
        /// null <see cref="RequiredComponents"/> by design. SystemsManager
        /// must not warn about those — the warning is reserved for
        /// mid-authoring user systems that forgot to assign a query.
        /// </summary>
        public virtual bool RequiresComponentQuery => true;

        public abstract void Update(HashSet<GameObject> gameObjects, float deltaTime);

        public virtual void Render(HashSet<GameObject> gameObjects, SpriteBatch spriteBatch, SpriteBatchState? batchState = null)
        {
            // Default: Do nothing. Only visual systems override this.
        }
    }
}

