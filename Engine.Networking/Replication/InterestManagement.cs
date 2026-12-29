using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Engine.Networking.Replication;

/// <summary>
/// Per-connection interest-management state (Networking-Plan Phase 3 item
/// 16, spatial relevance culling). Server-side only: one instance per
/// connected peer lives in <c>NetworkComponentSystem._interestStates</c> and
/// carries everything the replication tick needs to decide what that peer
/// should see.
/// <list type="bullet">
///   <item><b>Anchor:</b> the world position of the connection's most
///   recently spawned owned object (a PlayerOwner
///   <see cref="NetworkComponent"/> whose <c>OwnerPeerId</c> equals the
///   connection, with a TransformComponent). Recomputed from live component
///   values every replication tick, so anchor movement alone drives
///   enter/leave — no extra input is needed. <see cref="HasAnchor"/> is
///   false when the connection owns nothing spatial: culling is meaningless
///   without a reference point, so <b>everything stays relevant</b> to that
///   connection.</item>
///   <item><b><see cref="Visible"/>:</b> the objects this connection
///   currently holds a replica of (spawn sent, not yet culled). It doubles
///   as the hysteresis memory: a visible object is judged against the leave
///   threshold, a culled one against the (stricter) enter threshold.</item>
///   <item><b><see cref="RelevantThisTick"/>:</b> the objects judged
///   relevant during the current replication tick; the per-connection
///   snapshot scatter filters the encoded entries against this set.</item>
/// </list>
/// "Most recently spawned" is resolved via the monotonic
/// <see cref="ObjectSendState.SpawnOrder"/> stamp the server assigns at
/// first wire announcement (highest stamp wins); ties (objects not yet
/// announced) fall back to sweep enumeration order.
/// </summary>
public sealed class ConnectionInterestState
{
    /// <summary>Whether <see cref="AnchorPosition"/> is meaningful this tick.</summary>
    public bool HasAnchor;

    /// <summary>World position of the connection's anchor object this tick.</summary>
    public Vector2 AnchorPosition;

    /// <summary>Spawn order stamp of the object the anchor was taken from.</summary>
    public int AnchorSpawnOrder;

    /// <summary>Objects this connection currently has a live replica of.</summary>
    public readonly HashSet<Guid> Visible = new();

    /// <summary>Objects judged relevant during the current replication tick.</summary>
    public readonly HashSet<Guid> RelevantThisTick = new();
}

/// <summary>
/// The spatial relevance rule (Networking-Plan Phase 3 item 16), kept pure
/// so the replication tick and tests share one definition. Two thresholds
/// derived from the radius and the hysteresis margin form a dead band that
/// stops objects popping at the boundary:
/// <list type="bullet">
///   <item>a <b>visible</b> object stays relevant while its distance to the
///   anchor is within <c>radius × (1 + margin)</c> (the outer leave
///   radius), and is culled once it exceeds that;</item>
///   <item>a <b>culled</b> object only re-enters relevance once its distance
///   comes within <c>radius × (1 − margin / 2)</c> (the inner enter radius,
///   stricter than the nominal radius, so an object hovering just inside the
///   nominal radius while culled does not flicker back in).</item>
/// </list>
/// With the 0.2 default margin and a 2000-unit radius an object stays
/// visible out to 2400 units and only re-enters inside 1800 units.
/// </summary>
public static class InterestRules
{
    /// <summary>Distance beyond which a visible object leaves relevance.</summary>
    public static float OuterLeaveRadius(float radius, float margin) =>
        radius * (1f + Math.Clamp(margin, 0f, 1.9f));

    /// <summary>Distance inside which a culled object re-enters relevance.</summary>
    public static float InnerEnterRadius(float radius, float margin) =>
        radius * (1f - Math.Clamp(margin, 0f, 1.9f) * 0.5f);

    /// <summary>
    /// The relevance decision for one object at <paramref name="distance"/>
    /// from a connection's anchor, given whether the connection currently
    /// sees it (hysteresis memory).
    /// </summary>
    public static bool IsRelevant(float distance, float radius, float margin, bool currentlyVisible)
    {
        if(float.IsNaN(distance) || float.IsInfinity(distance))
            return false; // a broken position must never make an object globally visible
        return currentlyVisible
            ? distance <= OuterLeaveRadius(radius, margin)
            : distance <= InnerEnterRadius(radius, margin);
    }
}
