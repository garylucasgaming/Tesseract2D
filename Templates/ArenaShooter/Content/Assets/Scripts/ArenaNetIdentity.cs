#nullable enable
using System.Collections.Generic;
using System.Text;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Networking.Replication;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Per-entity network identity for the ArenaShooter template: a small
/// <see cref="GameComponent"/> whose <c>[Sync]</c> properties describe what
/// the entity <i>is</i> (player/enemy/pickup/projectile) and the replica
/// details the engine's synced components do not carry.
/// <para>
/// Sprite appearance itself now rides the engine's <see cref="SpriteComponent"/>
/// replication (<c>SpriteSheetPath</c>/<c>SliceIndex</c>/<c>Colour</c> are
/// <c>[Sync]</c>): replicas receive the bound sprite directly from the spawn
/// packet. This component keeps what the render path still needs from the
/// template's rules: <see cref="NetKind"/> and <see cref="DrawScale"/> drive
/// the replica's body size (<see cref="ReplicaBodySize"/>), layer/depth and the
/// local-player mapping, and <see cref="WeaponRef"/> carries the held weapon
/// slice for remote-player gun visuals.
/// </para>
/// </summary>
public class ArenaNetIdentity : GameComponent
{
    public const int KindPlayer = 0;
    public const int KindEnemy = 1;
    public const int KindPickup = 2;
    public const int KindProjectile = 3;

    /// <summary>What the entity is (one of the Kind* constants).</summary>
    [Sync]
    public int NetKind { get; set; } = KindPlayer;

    /// <summary>Player slot index (players only; -1 otherwise). Drives the HUD's local-player mapping.</summary>
    [Sync]
    public int PlayerIndex { get; set; } = -1;

    /// <summary>Sanitized player display name (10-char cap) shown by the world-space name tag above the head.</summary>
    [Sync]
    public string DisplayName { get; set; } = string.Empty;

    public const int MaxDisplayNameLength = 10;

    /// <summary>Strips control chars, collapses whitespace, caps at 10 chars, falls back to "Player {index}".</summary>
    public static string SanitizeDisplayName(string? raw, int playerIndex)
    {
        var builder = new StringBuilder(MaxDisplayNameLength);
        if(!string.IsNullOrWhiteSpace(raw))
        {
            foreach(var ch in raw)
            {
                if(char.IsControl(ch))
                    continue;
                if(char.IsWhiteSpace(ch))
                {
                    if(builder.Length == 0 || builder[builder.Length - 1] == ' ')
                        continue;
                    builder.Append(' ');
                }
                else
                {
                    builder.Append(ch);
                }
                if(builder.Length >= MaxDisplayNameLength)
                    break;
            }
        }
        var name = builder.ToString().Trim();
        return name.Length > 0 ? name : $"Player {playerIndex}";
    }

    /// <summary>Row scale multiplier for enemy replicas (body size = base × DrawScale).</summary>
    [Sync]
    public float DrawScale { get; set; } = 1f;

    /// <summary>Held weapon sprite ref (<c>sheet:slice</c>, e.g. "weapons:0") so
    /// replicas draw the same gun sprite; defaults to the starting pistol.</summary>
    [Sync]
    public string WeaponRef { get; set; } = "weapons:0";

    /// <summary>
    /// Server-side helper: attaches a <see cref="NetworkComponent"/> (when a
    /// session exists — offline play stays completely un-networked) plus this
    /// identity, listing <paramref name="syncedTypes"/> as the replicated
    /// component set. Returns the NetworkComponent or null when offline.
    /// </summary>
    public static NetworkComponent? AttachReplication(
        GameObject entity,
        int kind,
        int playerIndex,
        float drawScale,
        params string[] syncedTypes)
    {
        var session = ArenaNetRuntime.SessionOf(entity.ContextScene);
        if(session == null)
            return null; // offline: no NetworkComponent, plain local gameplay

        var identity = entity.GetComponent<ArenaNetIdentity>();
        if(identity == null)
            identity = entity.AddComponent<ArenaNetIdentity>();
        identity.NetKind = kind;
        identity.PlayerIndex = playerIndex;
        identity.DrawScale = drawScale;

        var network = entity.GetComponent<NetworkComponent>();
        if(network == null)
        {
            network = new NetworkComponent
            {
                SyncedComponentTypeNames = new List<string>(syncedTypes),
            };
            entity.AddComponent(network);
        }

        return network;
    }

    /// <summary>World-unit body size (TransformComponent.Size) for a replica of this kind.</summary>
    public float ReplicaBodySize
    {
        get
        {
            switch(NetKind)
            {
                case KindPlayer:
                    return ArenaVisuals.PlayerSize;
                case KindEnemy:
                    return ArenaVisuals.EnemySize(DrawScale);
                case KindPickup:
                    return ArenaVisuals.PickupSize;
                case KindProjectile:
                    return ArenaVisuals.ProjectileSize;
                default:
                    return 0f;
            }
        }
    }
}
