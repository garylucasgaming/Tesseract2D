#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;

/// <summary>
/// Static bridge between the template's systems and scripts. The HUD looks up
/// the live <see cref="TurnSystem"/> here; tests call <see cref="Reset"/> before
/// constructing a fresh host so stale scene references never leak.
/// </summary>
public static class IsoTacticsRuntime
{
    public static TurnSystem? Active { get; internal set; }

    public static void Reset()
    {
        Active = null;
    }

    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if (scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;

        var direct = scene.Entities.FindByName(name);
        if (direct != null)
            return direct;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;
            if (entity.Name == name)
                return entity;
            foreach (var child in entity.GetAllChildren())
            {
                if (child != null && child.Name == name)
                    return child;
            }
        }
        return null;
    }

    public static DataComponent? FindRow(GameScene? scene, string databaseName, string rowName)
    {
        if (scene?.Database == null || string.IsNullOrWhiteSpace(rowName))
            return null;

        var database = scene.Database.GetDatabaseByName(databaseName);
        if (database == null)
        {
            foreach (var candidate in scene.Database.Databases)
            {
                if (candidate != null &&
                    string.Equals(candidate.Name?.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    database = candidate;
                    break;
                }
            }
        }
        return database?.GetComponent(rowName.Trim());
    }

    public static Vector3 ToTint(float r, float g, float b)
        => new(Math.Clamp(r, 0f, 1f) * 255f, Math.Clamp(g, 0f, 1f) * 255f, Math.Clamp(b, 0f, 1f) * 255f);
}
