using Engine.Core.ECS;
using System;
using System.Collections.Generic;

namespace Engine.Networking.Replication;

/// <summary>
/// Data-only marker component: attach it to any <see cref="GameObject"/> to
/// opt that object into network replication. It holds no networking logic of
/// its own — the replication system (a later task) discovers these components
/// and reads their settings.
/// </summary>
public class NetworkComponent : GameComponent
{
    /// <summary>
    /// Who is allowed to write the object's replicated state.
    /// </summary>
    public enum NetworkOwnership
    {
        /// <summary>Server-authoritative (default). Clients cannot write it.</summary>
        Server,

        /// <summary>
        /// One player may write it locally (input-driven objects such as their
        /// own avatar); the server still corrects it via snapshots.
        /// </summary>
        PlayerOwner,
    }

    private List<string> _syncedComponentTypeNames = new List<string>();
    private NetworkOwnership _ownership = NetworkOwnership.Server;
    private int? _ownerPeerId = null;
    private float? _syncIntervalOverride = null;

    /// <summary>
    /// Component type names (on the owning GameObject) whose <c>[Sync]</c>
    /// properties get replicated, e.g. "TransformComponent". An empty list
    /// replicates nothing. Names are plain strings so the editor can present
    /// them as a picklist without a type-system dependency.
    /// </summary>
    public List<string> SyncedComponentTypeNames
    {
        get => _syncedComponentTypeNames;
        set => _syncedComponentTypeNames = value ?? new List<string>();
    }

    /// <summary>
    /// Ownership model for this object. Defaults to <see cref="NetworkOwnership.Server"/>.
    /// </summary>
    public NetworkOwnership Ownership
    {
        get => _ownership;
        set => _ownership = value;
    }

    /// <summary>
    /// The peer id of the client that owns this object when
    /// <see cref="Ownership"/> is <see cref="NetworkOwnership.PlayerOwner"/>;
    /// <c>null</c> means no owner has been granted yet (a PlayerOwner object
    /// without an owner stays server-authoritative — no client may write it).
    /// Server-owned objects keep <c>null</c>.
    /// </summary>
    /// <remarks>
    /// The id is the owning client's <b>server-side</b> transport connection
    /// id (transport-agnostic plain int) — the same value the server sees as
    /// the sender of inbound packets, so server-side validation is a plain
    /// equality check. The server assigns it via
    /// <c>NetworkSession.SetObjectOwner</c> and broadcasts it to clients in
    /// the SpawnObject packet; a client learns its own id from the
    /// PeerAssignment packet, so ownership comparisons never depend on the
    /// client's locally-assigned transport id.
    /// </remarks>
    public int? OwnerPeerId
    {
        get => _ownerPeerId;
        set => _ownerPeerId = value;
    }

    /// <summary>
    /// Per-object replication interval override in seconds. <c>null</c> (the
    /// default) = use the session default tick rate.
    /// </summary>
    public float? SyncIntervalOverride
    {
        get => _syncIntervalOverride;
        set
        {
            if (value.HasValue && value.Value < 0f)
                throw new ArgumentOutOfRangeException(nameof(value), "Sync interval cannot be negative.");
            _syncIntervalOverride = value;
        }
    }
}
