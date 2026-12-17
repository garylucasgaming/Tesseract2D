#nullable enable
using System.Collections.Generic;
using Engine.Core.ECS;

/// <summary>Shared contact/collider helpers for Platformer trigger scripts.</summary>
internal static class PlatformerTriggerUtil
{
    public const int MaxContactScan = 64;

    public static List<ColliderComponent> GetColliders(GameObject? go)
    {
        var colliders = new List<ColliderComponent>();
        if (go == null)
            return colliders;

        foreach (var component in go.Components.Values)
        {
            if (component is ColliderComponent collider)
                colliders.Add(collider);
        }
        return colliders;
    }

    public static PlatformerPlayer? GetPlayerFromCollider(ColliderComponent? collider)
    {
        var player = collider?.gameObject?.GetComponent<PlatformerPlayer>();
        return player != null && !player.IsTeleportGraceActive ? player : null;
    }

    /// <summary>
    /// Polls a collider fixture's live body contacts for a touching contact with a
    /// PlatformerPlayer collider. Works for sensors (where manifold point count is
    /// often zero) and for tilemap-adjacent bodies.
    /// </summary>
    public static PlatformerPlayer? FindPlayerInContacts(ColliderComponent? collider)
    {
        var fixture = collider?.collider;
        var body = fixture?.Body;
        if (fixture == null || body == null)
            return null;

        var edge = body.ContactList;
        int guard = 0;
        while (edge != null && guard++ < MaxContactScan)
        {
            var contact = edge.Contact;
            edge = edge.Next;

            if (contact == null || !contact.IsTouching || !contact.Enabled)
                continue;

            var fixtureA = contact.FixtureA;
            var fixtureB = contact.FixtureB;
            var other = ReferenceEquals(fixtureA, fixture) ? fixtureB
                      : ReferenceEquals(fixtureB, fixture) ? fixtureA
                      : null;
            if (other == null)
                continue;

            if (other.Tag is ColliderComponent otherCollider)
            {
                var player = GetPlayerFromCollider(otherCollider);
                if (player != null)
                    return player;
            }
        }
        return null;
    }
}
