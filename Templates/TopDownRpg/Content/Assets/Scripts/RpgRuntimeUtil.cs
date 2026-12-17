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
/// Shared null-safe helpers for TopDownRpg scripts: entity lookup (including
/// HUD canvas descendants), database row lookup, dialogue-open checks, sound
/// playback and owned-list deduplication.
/// </summary>
internal static class RpgRuntimeUtil
{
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

            foreach (var descendant in entity.GetAllChildren())
            {
                if (descendant != null && descendant.Name == name)
                    return descendant;
            }
        }

        return null;
    }

    public static DialogueBox? FindDialogueBox(GameScene? scene)
    {
        if (scene?.Entities == null)
            return null;

        var game = FindEntity(scene, "Game");
        var box = game?.GetComponent<DialogueBox>();
        if (box != null)
            return box;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var candidate = entity?.GetComponent<DialogueBox>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static bool IsDialogueOpen(GameScene? scene)
        => FindDialogueBox(scene)?.IsOpen ?? false;

    public static HeroController? FindHero(GameScene? scene)
    {
        var player = FindEntity(scene, "Player");
        var hero = player?.GetComponent<HeroController>();
        if (hero != null)
            return hero;

        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var candidate = entity?.GetComponent<HeroController>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static T? FindComponent<T>(GameScene? scene) where T : Engine.Core.ECS.GameComponent
    {
        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            var candidate = entity?.GetComponent<T>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    public static LabelComponent? FindLabel(GameScene? scene, GameObject? authored, string fallbackName)
    {
        var target = authored ?? FindEntity(scene, fallbackName);
        return target?.GetComponent<LabelComponent>();
    }

    public static Database? FindDatabase(GameScene? scene, string? databaseName)
    {
        if (scene?.Database == null || string.IsNullOrWhiteSpace(databaseName))
            return null;

        var clean = databaseName.Trim();
        var database = scene.Database.GetDatabaseByName(clean);
        if (database != null)
            return database;

        if (clean.EndsWith(".database", StringComparison.OrdinalIgnoreCase))
            clean = clean.Substring(0, clean.Length - ".database".Length);

        database = scene.Database.GetDatabaseByName(clean);
        if (database != null)
            return database;

        foreach (var candidate in scene.Database.Databases)
        {
            if (candidate != null &&
                (string.Equals(candidate.Name?.Trim(), clean, StringComparison.OrdinalIgnoreCase) ||
                 string.Equals(candidate.Name?.Trim(), databaseName.Trim(), StringComparison.OrdinalIgnoreCase)))
                return candidate;
        }

        return null;
    }

    public static DataComponent? FindRow(GameScene? scene, string? databaseName, string? rowName)
    {
        if (string.IsNullOrWhiteSpace(rowName))
            return null;

        var database = FindDatabase(scene, databaseName);
        if (database == null)
            return null;

        var trimmed = rowName!.Trim();
        var row = database.GetComponent(trimmed);
        if (row != null)
            return row;

        foreach (var candidate in database.ComponentDatabase.Values)
        {
            if (candidate != null &&
                string.Equals(candidate.DisplayName, trimmed, StringComparison.OrdinalIgnoreCase))
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Converts an authored 0..1 row tint into SpriteComponent.Colour, whose
    /// byte-backed storage and renderer path expect 0..255 (255 = untinted).
    /// </summary>
    public static Vector3 ToSpriteColour(float r, float g, float b)
        => new Vector3(
            Math.Clamp(r, 0f, 1f) * 255f,
            Math.Clamp(g, 0f, 1f) * 255f,
            Math.Clamp(b, 0f, 1f) * 255f);

    /// <summary>
    /// Restores readable tracking on Kenney Mini labels. The content pipeline's
    /// glyph advances are tighter than the TTF metrics (and spaces collapse to a
    /// single pixel), so a small native-pixel Spacing keeps letters and words
    /// clearly separated regardless of TextSize.
    /// </summary>
    public static void TuneReadableFont(GameObject? labelObject, float spacing = 2f)
    {
        var label = labelObject?.GetComponent<LabelComponent>();
        TuneReadableFont(label, spacing);
    }

    public static void TuneReadableFont(LabelComponent? label, float spacing = 2f)
    {
        var font = label?.Font;
        if (font == null)
            return;
        if (Math.Abs(font.Spacing - spacing) > 0.0001f)
            font.Spacing = spacing;
    }

    /// <summary>Plays a pooled combat effect (slash, enemy bite or hit spark).</summary>
    public static bool SpawnCombatFx(
        GameScene? scene,
        string name,
        Vector2 position,
        float rotation,
        int startSlice,
        int frameCount,
        float duration,
        float startScale = 1f,
        float endScale = 1.15f,
        Vector3? tint = null)
    {
        if (scene == null)
            return false;

        var pool = FindComponent<CombatFx>(scene);
        if (pool == null)
            return false;

        return pool.Spawn(name, position, rotation, startSlice, frameCount, duration, startScale, endScale, tint);
    }

    public static void PlaySfx(GameObject? sfxEntity)
    {
        sfxEntity?.GetComponent<AudioComponent>()?.Play();
    }

    public static void PlayNamedSfx(GameScene? scene, GameObject? authored, string fallbackName)
    {
        var audio = authored?.GetComponent<AudioComponent>();
        if (audio == null && !string.IsNullOrEmpty(fallbackName))
            audio = FindEntity(scene, fallbackName)?.GetComponent<AudioComponent>();
        audio?.Play();
    }

    public static void AddUnique(List<string> list, string? value)
    {
        if (list == null || string.IsNullOrWhiteSpace(value))
            return;

        foreach (var existing in list)
        {
            if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                return;
        }

        list.Add(value!);
    }

    public static int CountOwned(List<string>? list, string? value)
    {
        if (list == null || string.IsNullOrWhiteSpace(value))
            return 0;

        int count = 0;
        foreach (var existing in list!)
        {
            if (string.Equals(existing, value, StringComparison.OrdinalIgnoreCase))
                count++;
        }
        return count;
    }
}
