using Engine.Core.ECS.Attributes;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components
{
    public class ScriptComponent : GameComponent
    {
      
        private bool _isActive = false;

        [HideInInspector]
        [Ignore]
        public bool hasStarted = false;

        /// <summary>
        /// Delta time (seconds) of the frame currently being processed. The
        /// engine sets this before Start/Update run, so scripts can read it
        /// instead of hardcoding frame-time assumptions (e.g. 1f / 60f).
        /// Zero until the first script frame.
        /// </summary>
        [HideInInspector]
        [Ignore]
        public float DeltaTime
        {
            get;
            private set;
        }

        /// <summary>
        /// Engine-side frame-time delivery: records this frame's delta so
        /// <see cref="DeltaTime"/> is current even when a subclass overrides
        /// the <see cref="Update(float)"/> overload without chaining to base.
        /// </summary>
        internal void SetFrameDeltaTime(float deltaTime) => DeltaTime = deltaTime;

        public bool IsActive { 
            get => _isActive; 
            set
            {
                _isActive = value;
                if(_isActive)
                {
                    OnEnable();    
                }
                if(!_isActive)
                {
                    OnDisable();
                }
            }
        }
       

        /// <summary>
        /// called the first frame after initialize
        /// </summary>
        public virtual void Start()
        {
        }

        /// <summary>
        /// called every frame if gameobject is active
        /// </summary>
        public virtual void Update()
        {
        }

        /// <summary>
        /// Frame-time delivery path: the engine calls this overload every
        /// frame with the real frame delta. The default implementation
        /// records the delta and forwards to the parameterless
        /// <see cref="Update"/>, so existing scripts that only override
        /// <c>Update()</c> keep working unchanged. Scripts that need
        /// frame-rate-independent behavior override this overload and use
        /// the <paramref name="deltaTime"/> parameter (or read
        /// <see cref="DeltaTime"/>) instead of assuming 1/60 s frames.
        /// </summary>
        public virtual void Update(float deltaTime)
        {
            DeltaTime = deltaTime;
            Update();
        }

        /// <summary>
        /// run once when the gameobject is set to active
        /// </summary>
        public virtual void OnEnable()
        {
        }

        /// <summary>
        /// run once when the gameobject is set to inactive
        /// </summary>
        public virtual void OnDisable()
        {

        }

        public GameObject? Instantiate(GameObject go)
        {

            if(gameObject?.ContextScene == null || go == null)
                return null;

            // Assuming your duplicate pass handles serialization deep-copying safely
            // Adjust this to match your deep cloning setup from earlier!
            gameObject.ContextScene.AddGameObject(go);
            return go;

        }
        
       

    }
}
