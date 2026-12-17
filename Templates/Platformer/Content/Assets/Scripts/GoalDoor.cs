#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Goal trigger (usually a static sensor). On contact with a PlatformerPlayer marks
/// Reached and asks LevelFlow to Win. Keeps firing on later runs after a restart.
/// </summary>
public class GoalDoor : ScriptComponent
{
    public GameObject? FlowEntity;

    public bool Reached => _reached;

    private readonly List<ColliderComponent> _colliders = new();
    private LevelFlow? _flow;
    private bool _initialized;
    private bool _subscribed;
    private bool _reached;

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
        _colliders.Clear();
        _colliders.AddRange(PlatformerTriggerUtil.GetColliders(gameObject));
        if (!_subscribed)
        {
            foreach (var collider in _colliders)
                collider.OnCollisionEnterContactEvent += HandleContact;
            _subscribed = true;
        }
    }

    public override void Start()
    {
        EnsureInitialized();
    }

    public override void Update()
    {
        EnsureInitialized();

        // Fallback poll for missed enter events / pre-existing overlaps.
        foreach (var collider in _colliders)
        {
            if (PlatformerTriggerUtil.FindPlayerInContacts(collider) != null)
            {
                Reach();
                break;
            }
        }
    }

    private void HandleContact(CollisionContact contact)
    {
        if (PlatformerTriggerUtil.GetPlayerFromCollider(contact.otherCollider) == null)
            return;
        Reach();
    }

    private void Reach()
    {
        _reached = true;
        ResolveFlow()?.Win();
    }

    public override void OnDestroy()
    {
        if (_subscribed)
        {
            _subscribed = false;
            foreach (var collider in _colliders)
            {
                if (collider != null)
                    collider.OnCollisionEnterContactEvent -= HandleContact;
            }
        }
        base.OnDestroy();
    }
}
