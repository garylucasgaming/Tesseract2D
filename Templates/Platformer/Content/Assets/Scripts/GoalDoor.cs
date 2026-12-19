#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Goal trigger (usually a static sensor). Player presence is resolved by an
/// engine <see cref="TriggerVolumeComponent"/> (plan doc 35 §4.4) instead of
/// collider contact events + a per-frame contact poll. The volume is not
/// OneShot on purpose: <see cref="Reach"/> keeps firing while the player
/// remains on / returns to the goal exactly like the old poll did, and a
/// restart reloads the scene fresh.
/// </summary>
public class GoalDoor : ScriptComponent
{
    public GameObject? FlowEntity;

    public bool Reached => _reached;

    // Player contact extents: the authored Player collider is 14×20 in every
    // level; adding it to the goal's own collider size reproduces the old
    // body-overlap contact geometry as the engine's point-vs-box volume test.
    private const float PlayerContactWidth = 14f;
    private const float PlayerContactHeight = 20f;

    private LevelFlow? _flow;
    private bool _initialized;
    private bool _reached;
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
                OneShot = false, // keeps re-firing Reach like the old contact poll
            };
            gameObject.AddComponent(_volume);
            _volume.Entered += HandleEntered;
            _volume.Stay += HandleEntered;
        }
    }

    private void HandleEntered(GameObject entered)
    {
        var player = entered.GetComponent<PlatformerPlayer>();
        if (player == null || player.IsTeleportGraceActive)
            return;

        Reach();
    }

    public override void Start()
    {
        EnsureInitialized();
    }

    private void Reach()
    {
        _reached = true;
        ResolveFlow()?.Win();
    }
}
