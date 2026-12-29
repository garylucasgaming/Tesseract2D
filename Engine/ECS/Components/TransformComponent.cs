using System;
using Engine.Core.ECS.Attributes;
using Vector2 = Microsoft.Xna.Framework.Vector2;

namespace Engine.Core.ECS.Components
{
    public class TransformComponent : GameComponent
    {
        public enum TransformOrigin
        {
            TopLeft, Top, TopRight, MiddleLeft, Center, MiddleRight, BottomLeft, Bottom, BottomRight
        }

        // IGNORE: Transient runtime flag used for reentrancy control. Never serialize.
        
        private bool _isSettingOffset = false;

  

        [HideInInspector]
      
    
        public bool IsSettingOffset => _isSettingOffset;

        // KEEP PRIVATE FIELDS: Since the primitive floats are your raw data source,
        // we KEEP the private scalar fields to represent your state, but we will
        // IGNORE the public properties that wrap them to prevent double-saving.
        private float _x = 0.0f;
        private float _y = 0.0f;
        private float _xOFF = 0.0f;
        private float _yOFF = 0.0f;
        private float _sizeX = 16f;
        private float _sizeY = 16f;
        private float _scaleX = 4f;
        private float _scaleY = 4f;
        private float _rotation = 0.0f;
        private TransformOrigin _origin = TransformOrigin.TopLeft;

        // Doc 36 R4: raycast elevation + mover body height (world px). Both
        // serialize and are inert outside the raycast sector/collision path,
        // so flat 2D scenes keep their exact behavior. Tween state is runtime
        // only (private fields are never exported by ComponentSerializer).
        private float _z = 0.0f;
        private float _bodyHeight = DefaultBodyHeight;
        private float _zTweenTarget = 0.0f;
        private bool _zTweenActive = false;

        /// <summary>Default mover body height in world px (one standard 32 px tile).</summary>
        public const float DefaultBodyHeight = 32f;

        /// <summary>Default Z tween speed in world px per second (step-up smoothing).</summary>
        public const float DefaultZTweenSpeed = 160f;

        // IGNORE: Computed cache or duplicate structural state.
        
        private Vector2 _originVector = Vector2.Zero;

        // The serializer naturally skips MulticastDelegates like this event.
        public event Action<TransformComponent>? OnTransformChanged;

        private void NotifyChange() => OnTransformChanged?.Invoke(this);

        // IGNORE PROPERTIES: All of these properties map directly to the private fields 
        // we're already capturing. Ignoring them saves processing time and text file bloat.
  
        public TransformOrigin Origin
        {
            get => _origin;
            set
            {
                _origin = value;
                NotifyChange();
            }
        }

        [HideInInspector]
      
        public float X
        {
            get => _x;
            set
            {
                _x = value;
                NotifyChange();
            }
        }

        [HideInInspector]

        public float Y
        {
            get => _y;
            set
            {
                _y = value;
                NotifyChange();
            }
        }

      
        [HideInInspector]
        public float XOffset
        {
            get => _xOFF;
            set
            {
                _isSettingOffset = true;
                try
                {
                    _xOFF = value;
                    NotifyChange();
                }
                finally
                {
                    _isSettingOffset = false;
                }
            }
        }

        
        [HideInInspector]
        public float YOffset
        {
            get => _yOFF;
            set
            {
                _isSettingOffset = true;
                try
                {
                    _yOFF = value;
                    NotifyChange();
                }
                finally
                {
                    _isSettingOffset = false;
                }
            }
        }

    
        [HideInInspector]
        public float SizeX
        {
            get => _sizeX;
            set
            {
                _sizeX = value;
                NotifyChange();
            }
        }

       
        [HideInInspector]
        public float SizeY
        {
            get => _sizeY;
            set
            {
                _sizeY = value;
                NotifyChange();
            }
        }

     
        [HideInInspector]
        public float ScaleX
        {
            get => _scaleX;
            set
            {
                _scaleX = value;
                NotifyChange();
            }
        }

        [HideInInspector]
        public float ScaleY
        {
            get => _scaleY;
            set
            {
                _scaleY = value;
                NotifyChange();
            }
        }

        public Vector2 GetScreenSpacePosition()
        {
            Vector2 accumulatedPos = Vector2.Zero;
            GameObject? current = gameObject;

            while(current != null)
            {
                var trans = current.GetComponent<TransformComponent>();
                if(trans != null)
                {
                    // If we hit the Canvas root, use its WorldPosition (X, Y) as the screen-space origin.
                    // Otherwise, accumulate local offsets for child elements.
                    if(current.HasComponent<UI.UICanvasComponent>())
                    {
                        accumulatedPos += trans.WorldPosition;
                        break;
                    }
                    else
                    {
                        accumulatedPos += trans.LocalPosition;
                    }
                }

                current = current.Parent as GameObject;
            }

            return accumulatedPos;
        }


        [Angle(radians: true)]
        // Owner-writable: PlayerOwner movement is client-predicted and the
        // owner's ClientSync carries its transform (the prediction reconciliation
        // path). Server-owned transforms stay server-authoritative — ownership
        // of the object gates the write, not the field.
        [Sync(OwnerWritable = true)]
        public float Rotation
        {
            get => _rotation;
            set
            {
                _rotation = value;
                NotifyChange();
            }
        }

        // IGNORE COMPOUND PROPERTIES: These generate completely fresh MonoGame Vector2 structs. 
        // Deserializing into these properties would crash or double-assign values over your raw scalar floats.
     
        [Header("Transform")]
        [Unit("px")]
        // Owner-writable: see the note on Rotation above (owner movement /
        // prediction reconciliation). All other [Sync] fields on PlayerOwner
        // objects stay server-authoritative unless marked OwnerWritable.
        [Sync(OwnerWritable = true)]
        public Vector2 WorldPosition
        {
            get => new Vector2(_x, _y);
            set
            {
                _x = value.X;
                _y = value.Y;
                NotifyChange();
            }
        }

     
        [Unit("px")]
        public Vector2 LocalPosition
        {
            get => new Vector2(_xOFF, _yOFF);
            set
            {
                _isSettingOffset = true;
                try
                {
                    _xOFF = value.X;
                    _yOFF = value.Y;
                    NotifyChange();
                }
                finally
                {
                    _isSettingOffset = false;
                }
            }
        }

        
        [VectorLabels("W", "H")]
        [Min(0)]
        public Vector2 Size
        {
            get => new Vector2(_sizeX, _sizeY);
            set
            {
                _sizeX = value.X;
                _sizeY = value.Y;
                NotifyChange();
            }
        }

        
        [VectorLabels("X", "Y")]
        [Min(0)]
        [Step(0.1)]
        [Precision(2)]
        [Sync(OwnerWritable = true)]
        public Vector2 Scale
        {
            get => new Vector2(_scaleX, _scaleY);
            set
            {
                _scaleX = value.X;
                _scaleY = value.Y;
                NotifyChange();
            }
        }

        /// <summary>
        /// Origin offset in unscaled transform-size units (Center = half Size).
        /// Callers that draw in source-texture pixels convert this fraction
        /// against the sampled source rect; world-space math multiplies by Scale.
        /// </summary>
        public Vector2 GetOriginOffsetUnscaled()
        {
            float x = 0f;
            float y = 0f;
            switch(_origin)
            {
                case TransformOrigin.Top:
                    x = _sizeX * 0.5f;
                    break;
                case TransformOrigin.TopRight:
                    x = _sizeX;
                    break;
                case TransformOrigin.MiddleLeft:
                    y = _sizeY * 0.5f;
                    break;
                case TransformOrigin.Center:
                    x = _sizeX * 0.5f;
                    y = _sizeY * 0.5f;
                    break;
                case TransformOrigin.MiddleRight:
                    x = _sizeX;
                    y = _sizeY * 0.5f;
                    break;
                case TransformOrigin.BottomLeft:
                    y = _sizeY;
                    break;
                case TransformOrigin.Bottom:
                    x = _sizeX * 0.5f;
                    y = _sizeY;
                    break;
                case TransformOrigin.BottomRight:
                    x = _sizeX;
                    y = _sizeY;
                    break;
            }
            return new Vector2(x, y);
        }

        /// <summary>
        /// World elevation in pixels (doc 36 R4, §7 BodyHeight resolution).
        /// Default 0; inert outside the raycast sector/collision path. Setting
        /// this directly cancels any active step-up tween.
        /// </summary>
        [Header("Elevation")]
        [Unit("px")]
        public float Z
        {
            get => _z;
            set
            {
                _z = value;
                _zTweenTarget = value;
                _zTweenActive = false;
                NotifyChange();
            }
        }

        /// <summary>
        /// Mover body height in world pixels (feet Z to head Z + BodyHeight).
        /// Defaults to one standard 32 px tile; used by the raycast span-gated
        /// collision rule (doc 36 R4). Inert for flat 2D scenes.
        /// </summary>
        [Min(0)]
        [Unit("px")]
        public float BodyHeight
        {
            get => _bodyHeight;
            set
            {
                _bodyHeight = value;
                NotifyChange();
            }
        }

        /// <summary>Active step-up/down tween target (runtime only, not serialized).</summary>
        public float ZTweenTarget => _zTweenTarget;

        /// <summary>True while the engine Z tween is still approaching its target (runtime only).</summary>
        public bool IsZTweening => _zTweenActive;

        /// <summary>
        /// Starts (or retargets) a linear Z tween toward <paramref name="target"/>
        /// (used by the raycast step-up mover path). Immediate when already there.
        /// </summary>
        public void SetZTweenTarget(float target)
        {
            _zTweenTarget = target;
            if(MathF.Abs(target - _z) <= 1e-4f)
            {
                _z = target;
                _zTweenActive = false;
                return;
            }
            _zTweenActive = true;
        }

        /// <summary>
        /// Advances the active Z tween by <paramref name="deltaSeconds"/> at
        /// <paramref name="speedPxPerSecond"/>; snaps and clears when within reach.
        /// </summary>
        public void TickZTween(float deltaSeconds, float speedPxPerSecond = DefaultZTweenSpeed)
        {
            if(!_zTweenActive || deltaSeconds <= 0f)
                return;

            float speed = speedPxPerSecond > 0f ? speedPxPerSecond : DefaultZTweenSpeed;
            float diff = _zTweenTarget - _z;
            float step = speed * deltaSeconds;
            if(MathF.Abs(diff) <= step)
            {
                _z = _zTweenTarget;
                _zTweenActive = false;
            }
            else
            {
                _z += MathF.Sign(diff) * step;
            }
            NotifyChange();
        }

        public Vector2 GetOriginOffset() => GetOriginOffsetUnscaled() * Scale;

        /// <summary>
        /// Origin in the pixel space of a sampled source rectangle (or full
        /// texture). SpriteBatch scales the supplied origin by the draw scale,
        /// so converting the transform's Size-relative pivot into source pixels
        /// keeps the rendered box aligned when Size differs from the source
        /// dimensions or Scale is not 1.
        /// </summary>
        public Vector2 GetOriginInSourcePixels(Vector2 rawDimension)
        {
            if(_sizeX <= 0f || _sizeY <= 0f)
                return Vector2.Zero;
            var origin = GetOriginOffsetUnscaled();
            return new Vector2(
                origin.X / _sizeX * rawDimension.X,
                origin.Y / _sizeY * rawDimension.Y);
        }

        // IGNORE READ-ONLY VALUE PROPERTIES
        [HideInInspector]
     
        public Vector2 OriginVector
        {
            get => GetOriginOffset();
        }

        [HideInInspector]
      
        public Vector2 RenderTopLeft
        {
            get => WorldPosition - GetOriginOffset();
        }
    }
}