using Engine.Core.Runtime;
using System;
using System.Collections.Generic;

namespace Engine.Networking.Id;

/// <summary>
/// Session-scoped assignment of compact <see cref="ushort"/> network ids to
/// world object <see cref="Guid"/>s. The Guid is the world form (GameObject
/// identity); the ushort is the wire form used on the network for bandwidth.
/// Assignment is stable for the lifetime of a session: an object keeps its id
/// until it is despawned (released), after which the ushort is reused for a
/// later spawn. Register this manager on the host-owned <see cref="GameRuntime"/>
/// — it is a plain <see cref="GlobalManager"/>, no statics involved.
/// </summary>
public class NetworkIdManager : GlobalManager
{
    // Id 0 is reserved so it can serve as a sentinel/invalid value in later
    // wire formats; assignments start at 1.
    public const ushort InvalidId = 0;

    private readonly Dictionary<Guid, ushort> _guidToId = new Dictionary<Guid, ushort>();
    private readonly Dictionary<ushort, Guid> _idToGuid = new Dictionary<ushort, Guid>();
    private readonly Queue<ushort> _freeIds = new Queue<ushort>();
    private ushort _nextFreshId = InvalidId + 1;

    /// <summary>Number of currently assigned ids.</summary>
    public int Count => _guidToId.Count;

    /// <summary>True once <see cref="Initialize"/> has run and <see cref="Shutdown"/> has not.</summary>
    public bool IsInitialized { get; private set; }

    /// <summary>
    /// Resets all assignments for a fresh session.
    /// </summary>
    public override void Initialize()
    {
        Clear();
        IsInitialized = true;
    }

    /// <summary>
    /// Nothing to tick — id assignment is event-driven (spawn/despawn calls).
    /// </summary>
    public override void Update(float deltaTime)
    {
    }

    /// <summary>
    /// Returns the network id for <paramref name="guid"/>, assigning a fresh
    /// one (preferring a released id) if none exists yet.
    /// </summary>
    /// <exception cref="InvalidOperationException">All 65535 ids are in use.</exception>
    public ushort AssignOrGet(Guid guid)
    {
        if (_guidToId.TryGetValue(guid, out ushort existing))
            return existing;

        ushort id = TakeNextId();
        _guidToId[guid] = id;
        _idToGuid[id] = guid;
        return id;
    }

    /// <summary>Releases the id assigned to <paramref name="guid"/> (despawn). Returns false if none was assigned.</summary>
    public bool Release(Guid guid)
    {
        if (!_guidToId.TryGetValue(guid, out ushort id))
            return false;

        _guidToId.Remove(guid);
        _idToGuid.Remove(id);
        _freeIds.Enqueue(id);
        return true;
    }

    /// <summary>Looks up the wire id for a world Guid.</summary>
    public bool TryGetId(Guid guid, out ushort id) => _guidToId.TryGetValue(guid, out id);

    /// <summary>
    /// Binds a Guid to an id assigned by the session authority (client-side
    /// spawn replication): the server picked the id, so the client must adopt
    /// it instead of assigning a fresh one. Idempotent — re-registering the
    /// same pair returns true; a Guid already bound to a different id or an id
    /// already used by another Guid returns false.
    /// </summary>
    public bool Register(Guid guid, ushort id)
    {
        if (_guidToId.TryGetValue(guid, out ushort existing))
            return existing == id;

        if (_idToGuid.ContainsKey(id))
            return false;

        _guidToId[guid] = id;
        _idToGuid[id] = guid;
        return true;
    }

    /// <summary>Looks up the world Guid for a wire id.</summary>
    public bool TryGetGuid(ushort id, out Guid guid) => _idToGuid.TryGetValue(id, out guid);

    /// <summary>True if <paramref name="guid"/> currently holds a network id.</summary>
    public bool IsAssigned(Guid guid) => _guidToId.ContainsKey(guid);

    /// <summary>True if <paramref name="id"/> is currently in use.</summary>
    public bool IsInUse(ushort id) => _idToGuid.ContainsKey(id);

    /// <summary>
    /// Clears all assignments and the free pool (session teardown).
    /// </summary>
    public void Clear()
    {
        _guidToId.Clear();
        _idToGuid.Clear();
        _freeIds.Clear();
        _nextFreshId = InvalidId + 1;
        IsInitialized = false;
    }

    /// <summary>
    /// Releases everything on shutdown so a re-Initialize starts clean.
    /// </summary>
    public override void Shutdown()
    {
        Clear();
    }

    private ushort TakeNextId()
    {
        if (_freeIds.Count > 0)
            return _freeIds.Dequeue();

        while (_idToGuid.ContainsKey(_nextFreshId))
        {
            if (_nextFreshId == ushort.MaxValue)
                throw new InvalidOperationException("NetworkIdManager exhausted all 65535 ids.");
            _nextFreshId++;
        }

        ushort id = _nextFreshId;
        _nextFreshId = id == ushort.MaxValue ? (ushort)(InvalidId + 1) : (ushort)(id + 1);

        return id;
    }
}
