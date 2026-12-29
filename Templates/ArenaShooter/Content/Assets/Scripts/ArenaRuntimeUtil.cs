#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using Engine.Core.Collections;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Shared null-safe database lookup helpers for the ArenaShooter template
/// scripts (mirrors SurvivalRuntimeUtil's FindRow pattern). Gameplay systems in
/// later phases resolve their <c>Arena*DataComponent</c> rows through here by
/// database name and row name.
/// </summary>
internal static class ArenaRuntimeUtil
{
    public static Database? FindDatabase(GameScene? scene, string? databaseName)
    {
        if(scene?.Database == null || string.IsNullOrWhiteSpace(databaseName))
            return null;

        var clean = databaseName!.Trim();
        var database = scene.Database.GetDatabaseByName(clean);
        if(database != null)
            return database;

        if(clean.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            clean = clean[..^".database".Length];

        database = scene.Database.GetDatabaseByName(clean);
        if(database != null)
            return database;

        foreach(var candidate in scene.Database.Databases)
        {
            if(candidate != null &&
               string.Equals(candidate.Name?.Trim(), clean, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    public static DataComponent? FindRow(GameScene? scene, string databaseName, string? rowName)
    {
        if(string.IsNullOrWhiteSpace(rowName))
            return null;

        var database = FindDatabase(scene, databaseName);
        if(database == null)
            return null;

        var trimmed = rowName!.Trim();
        var row = database.GetComponent(trimmed);
        if(row != null)
            return row;

        foreach(var candidate in database.ComponentDatabase.Values)
        {
            if(candidate != null &&
               string.Equals(candidate.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    public static T? FindRow<T>(GameScene? scene, string databaseName, string? rowName) where T : DataComponent
        => FindRow(scene, databaseName, rowName) as T;

    public static List<T> AllRows<T>(GameScene? scene, string databaseName) where T : DataComponent
    {
        var result = new List<T>();
        var database = FindDatabase(scene, databaseName);
        if(database == null)
            return result;

        foreach(var candidate in database.ComponentDatabase.Values)
        {
            if(candidate is T typed)
                result.Add(typed);
        }

        return result;
    }

    /// <summary>Finds a scene entity by exact name (scene-authored or runtime-created).</summary>
    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if(scene?.Entities == null || string.IsNullOrEmpty(name))
            return null;

        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            if(string.Equals(entity.Name, name, StringComparison.Ordinal))
                return entity;
        }

        return null;
    }

    /// <summary>Finds the first live entity carrying the given component type.</summary>
    public static T? FindComponent<T>(GameScene? scene) where T : GameComponent
    {
        if(scene?.Entities == null)
            return null;

        foreach(var entity in scene.Entities.GetSerializableEntities())
        {
            if(entity == null || entity._isDestroyed)
                continue;
            var component = entity.GetComponent<T>();
            if(component != null)
                return component;
        }

        return null;
    }

    /// <summary>Coarse pause guard for arena scripts. The template has no pause
    /// system yet (Survival keeps a per-scene runtime flag for its pause
    /// overlay); always false so gameplay runs unpaused. A pause overlay is a
    /// later-phase feature.</summary>
    public static bool IsPaused(GameScene? scene)
        => false;

    /// <summary>
    /// True only while the host is in play mode; scripts early-return otherwise.
    /// </summary>
    public static bool IsPlaying(GameScene? scene)
        => scene?.Context?.PlayState == true;

    /// <summary>
    /// Mouse position projected into the active camera's world space (the desktop
    /// twin-stick aim source; mirrors Survival's ClickMoveController screen-to-world
    /// path). Returns null without an active camera/viewport.
    /// </summary>
    public static Vector2? MouseWorldPosition(GameScene? scene)
    {
        if(scene == null)
            return null;
        var session = scene.Session;
        var camera = scene.HasActiveCamera ? scene.ActiveCamera : session?.EditorCamera;
        var viewport = session?.Viewport;
        if(camera == null || viewport == null || viewport.Value.Width <= 0 || viewport.Value.Height <= 0)
            return null;
        return camera.ScreenToWorld(Input.MousePosition, viewport.Value);
    }

    /// <summary>
    /// Parses the template's sprite reference encoding used by database rows:
    /// <c>&lt;sheetName&gt;:&lt;sliceIndex&gt;</c> (e.g. "enemies:4"). A ref with
    /// no colon means the whole sheet (slice -1). Returns null for empty refs.
    /// </summary>
    public static (string Sheet, int Slice)? ParseSpriteRef(string? spriteRef)
    {
        if(string.IsNullOrWhiteSpace(spriteRef))
            return null;
        var trimmed = spriteRef.Trim();
        var separator = trimmed.IndexOf(':');
        if(separator < 0)
            return (trimmed, -1);
        var sheet = trimmed[..separator].Trim();
        if(!int.TryParse(trimmed[(separator + 1)..].Trim(), out var slice))
            return (sheet, -1);
        return (sheet, slice);
    }

    /// <summary>
    /// Root of the host's built content folder (<c>&lt;contentRoot&gt;/Bin/Content</c>);
    /// XNB asset loads resolve here. Null when the project context is unavailable.
    /// </summary>
    public static string? BuiltContentRoot(GameScene? scene)
    {
        var root = scene?.Context?.CurrentProjectRoot;
        if(string.IsNullOrWhiteSpace(root))
            return null;
        return Path.Combine(root, "Content", "Bin", "Content");
    }

    /// <summary>
    /// True when a built XNB exists under <paramref name="folder"/> in the
    /// built content root (e.g. folder "Textures", name "enemies"). Gameplay
    /// code gates sprite/audio component attachment on this so an unbuilt
    /// project stays invisible-but-quiet instead of spamming per-frame asset
    /// load errors (SpriteRenderSystem retries every frame while a sprite is
    /// unloaded). Opening the project in the editor once builds the content
    /// and the same scripts bind sprites/audio on the next boot.
    /// </summary>
    public static bool BuiltAssetExists(GameScene? scene, string folder, string name)
    {
        var builtRoot = BuiltContentRoot(scene);
        if(builtRoot == null || string.IsNullOrWhiteSpace(name))
            return false;
        return File.Exists(Path.Combine(builtRoot, folder, name + ".xnb"));
    }
}
