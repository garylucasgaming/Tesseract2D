#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Collectible coin trigger (plan doc 35 §4.4): collection is driven by an
/// engine <see cref="TriggerVolumeComponent"/> with OneShot semantics — the
/// coin is always consumed on the first player entry, so the engine disables
/// the volume after that single fire (deferred to the end of the trigger
/// pass). The script then hides the sprite and defers the physics/entity
/// disable to Update, exactly like before. One-way platforms, hazards
/// (<see cref="DangerZone"/>) and camera behavior are untouched.
/// </summary>
public class CoinPickup : ScriptComponent
{
    public GameObject? FlowEntity;
    public int Value = 1;
    public GameObject? CoinSfx;

    public bool Collected => _collected;

    // Player contact extents: the authored Player collider is 14×20 in every
    // level; adding it to the coin's own collider size reproduces the old
    // body-overlap contact geometry as the engine's point-vs-box volume test.
    private const float PlayerContactWidth = 14f;
    private const float PlayerContactHeight = 20f;

    private LevelFlow? _flow;
    private bool _initialized;
    private bool _collected;
    private bool _pendingDisable;
    private TriggerVolumeComponent? _volume;

    private LevelFlow? ResolveFlow()
    {
        if (_flow != null && _flow.gameObject != null)
            return _flow;

        if (FlowEntity == null)
            FlowEntity = gameObject?.ContextScene?.Entities?.FindByName("Flow");
        _flow = FlowEntity?.GetComponent<LevelFlow>();
        return _flow;
    }

    private void EnsureInitialized()
    {
        if (_initialized || gameObject == null)
            return;
        _initialized = true;

        ResolveFlow();
        EnsureVolume();
    }

    private void EnsureVolume()
    {
        if (_volume != null || gameObject == null)
            return;

        _volume = gameObject.GetComponent<TriggerVolumeComponent>();
        if (_volume == null)
        {
            float width = PlayerContactWidth;
            float height = PlayerContactHeight;
            foreach (var component in gameObject.Components.Values)
            {
                if (component is BoxColliderComponent box)
                {
                    width += box.Size.X;
                    height += box.Size.Y;
                    break;
                }
            }

            _volume = new TriggerVolumeComponent
            {
                Width = width,
                Height = height,
                FilterComponentType = "PlatformerPlayer",
                OneShot = true, // a coin is consumed on the first player entry
            };
            gameObject.AddComponent(_volume);
            _volume.Entered += HandleEntered;
        }
    }

    private void HandleEntered(GameObject entered)
    {
        var player = entered.GetComponent<PlatformerPlayer>();
        if (player == null || player.IsTeleportGraceActive)
            return;

        Collect();
    }

    public override void Start()
    {
        EnsureInitialized();
    }

    public override void Update()
    {
        if (_collected && _pendingDisable)
            DisableSelf();
    }

    private void Collect()
    {
        if (_collected)
            return;
        _collected = true;

        var flow = ResolveFlow();
        if (flow != null)
        {
            for (int i = 0; i < Value; i++)
                flow.AddCoin();
        }
        PlatformerAudio.Play(CoinSfx);

        // Hide immediately; structural/physics disable is deferred to Update so
        // the physics world is never mutated mid-step.
        var transform = gameObject?.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = Vector2.Zero;
        _pendingDisable = true;
    }

    private void DisableSelf()
    {
        _pendingDisable = false;
        if (gameObject == null)
            return;

        var transform = gameObject.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = Vector2.Zero;

        var body = gameObject.GetComponent<PhysicsBodyComponent>();
        if (body != null)
            body.isActive = false;

        gameObject.isActive = false;
    }
}
