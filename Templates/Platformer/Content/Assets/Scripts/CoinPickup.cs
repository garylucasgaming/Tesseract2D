#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// Collectible coin trigger. On contact with a PlatformerPlayer, adds Value coin(s)
/// to LevelFlow, unsubscribes, hides itself, and disables its physics body so it
/// cannot trigger twice. Uses both enter-contact events and a per-frame contact
/// poll as a fallback for spawn order/overlap cases.
/// </summary>
public class CoinPickup : ScriptComponent
{
    public GameObject? FlowEntity;
    public int Value = 1;
    public GameObject? CoinSfx;

    public bool Collected => _collected;

    private readonly List<ColliderComponent> _colliders = new();
    private LevelFlow? _flow;
    private bool _initialized;
    private bool _subscribed;
    private bool _collected;
    private bool _pendingDisable;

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
        if (_collected)
        {
            if (_pendingDisable)
                DisableSelf();
            return;
        }

        EnsureInitialized();

        // Poll live contacts as a fallback (sensor contacts may have zero manifold points).
        foreach (var collider in _colliders)
        {
            if (PlatformerTriggerUtil.FindPlayerInContacts(collider) != null)
            {
                Collect();
                break;
            }
        }

        if (_collected && _pendingDisable)
            DisableSelf();
    }

    private void HandleContact(CollisionContact contact)
    {
        if (_collected)
            return;

        var player = PlatformerTriggerUtil.GetPlayerFromCollider(contact.otherCollider);
        if (player == null)
            return;

        Collect();
    }

    private void Collect()
    {
        if (_collected)
            return;
        _collected = true;
        Unsubscribe();

        var flow = ResolveFlow();
        if (flow != null)
        {
            for (int i = 0; i < Value; i++)
                flow.AddCoin();
        }
        PlatformerAudio.Play(CoinSfx);

        // Hide immediately; structural/physics disable is deferred to Update so a
        // callback fired inside the Aether step never mutates the world mid-step.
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

    private void Unsubscribe()
    {
        if (!_subscribed)
            return;
        _subscribed = false;
        foreach (var collider in _colliders)
        {
            if (collider != null)
                collider.OnCollisionEnterContactEvent -= HandleContact;
        }
    }

    public override void OnDestroy()
    {
        Unsubscribe();
        base.OnDestroy();
    }
}
