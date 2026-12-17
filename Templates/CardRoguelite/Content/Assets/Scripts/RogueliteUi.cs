#nullable enable
using System;
using System.Collections.Generic;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Vector3 = Microsoft.Xna.Framework.Vector3;

/// <summary>Small null-safe helpers shared by the Card Roguelite scripts.</summary>
internal static class RogueliteUi
{
    public const string DisplayFont = "Kenney Blocks";
    public const string BodyFont = "Kenney Future";
    public const float TrackingSpacing = 2f;

    // Cohesive dark-slate palette: high-contrast warm white body text, muted
    // blue secondary text, and saturating gold / cyan / red accents.
    public static readonly Vector3 TextPrimary = new(0.94f, 0.95f, 0.97f);
    public static readonly Vector3 TextSoft = new(0.76f, 0.82f, 0.93f);
    public static readonly Vector3 TextMuted = new(0.54f, 0.61f, 0.75f);
    public static readonly Vector3 TextDim = new(0.38f, 0.43f, 0.54f);
    public static readonly Vector3 AccentGold = new(1.00f, 0.82f, 0.45f);
    public static readonly Vector3 AccentCyan = new(0.50f, 0.85f, 1.00f);
    public static readonly Vector3 AccentRed = new(1.00f, 0.46f, 0.46f);
    public static readonly Vector3 AccentGreen = new(0.58f, 0.92f, 0.66f);
    public static readonly Vector3 AccentOrange = new(1.00f, 0.66f, 0.42f);
    public static readonly Vector3 TextOnButton = new(0.97f, 0.98f, 1.00f);

    /// <summary>
    /// Applies the readable tracking fix to every loaded label font. The content
    /// pipeline's glyph advances are tighter than the TTF metrics (spaces collapse
    /// to a few pixels), so a small native-pixel Spacing keeps letters and words
    /// legible at every TextSize. Called each frame because fonts load lazily and
    /// runtime cards create new labels.
    /// </summary>
    public static void TuneFonts(GameScene? scene, float spacing = TrackingSpacing)
    {
        if (scene?.Entities == null)
            return;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;
            TuneEntityFont(entity, spacing);
            foreach (var child in entity.GetAllChildren())
            {
                if (child != null)
                    TuneEntityFont(child, spacing);
            }
        }
    }

    public static void SetLabelFont(GameScene? scene, string name, string fontPath)
    {
        var label = FindLabel(scene, name);
        if (label != null && !string.Equals(label.FontAssetPath, fontPath, StringComparison.Ordinal))
            label.FontAssetPath = fontPath;
    }

    private static void TuneEntityFont(GameObject entity, float spacing)
    {
        var font = entity.GetComponent<LabelComponent>()?.Font;
        if (font == null)
            return;
        if (Math.Abs(font.Spacing - spacing) > 0.0001f)
            font.Spacing = spacing;
    }

    public static void SetLabelStyle(GameScene? scene, string name, float size, Vector3 color)
    {
        var label = FindLabel(scene, name);
        if (label == null)
            return;
        label.TextSize = size;
        label.TextColor = color;
    }

    public static GameObject? FindEntity(GameScene? scene, string name)
    {
        if (scene?.Entities == null || string.IsNullOrWhiteSpace(name))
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

    public static LabelComponent? FindLabel(GameScene? scene, string name)
        => FindEntity(scene, name)?.GetComponent<LabelComponent>();

    public static void SetText(GameScene? scene, string name, string text)
    {
        var label = FindLabel(scene, name);
        if (label != null)
            label.Text = text ?? string.Empty;
    }

    public static void SetTextColor(GameScene? scene, string name, Vector3 color)
    {
        var label = FindLabel(scene, name);
        if (label != null)
            label.TextColor = color;
    }

    public static void SetSpriteColour(GameObject? entity, byte r, byte g, byte b)
    {
        var sprite = entity?.GetComponent<SpriteComponent>();
        if (sprite != null)
            sprite.Colour = new Vector3(r, g, b);
    }

    public static void SetSpriteSlice(GameObject? entity, string sheet, int slice)
    {
        var sprite = entity?.GetComponent<SpriteComponent>();
        if (sprite == null)
            return;

        sprite.SpriteSheetPath = sheet;
        sprite.SliceIndex = slice;
    }

    /// <summary>
    /// Shows/hides a screen subtree. The UI canvas does not honour
    /// <see cref="UIElementComponent.IsActive"/> when rendering and draws every
    /// descendant at its own transform, so each UI-only descendant is hidden via
    /// scale zero plus disabled input, and restored to unit scale.
    /// </summary>
    public static void SetUiTreeVisible(GameScene? scene, string rootName, bool visible)
    {
        var root = FindEntity(scene, rootName);
        if (root == null)
            return;

        ApplyVisible(root, visible);
        foreach (var descendant in root.GetAllChildren())
        {
            if (descendant != null)
                ApplyVisible(descendant, visible);
        }
    }

    private static void ApplyVisible(GameObject entity, bool visible)
    {
        var ui = entity.GetComponent<UIElementComponent>();
        if (ui == null)
            return;

        var transform = entity.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = visible ? Vector2.One : Vector2.Zero;
        ui.isEnabled = visible;
    }

    /// <summary>Recursively show/hide a runtime-created UI subtree (cards, button icons).</summary>
    public static void SetRuntimeUiVisible(GameObject root, bool visible)
    {
        ApplyRuntimeVisible(root, visible);
        foreach (var child in root.GetAllChildren())
        {
            if (child != null)
                ApplyRuntimeVisible(child, visible);
        }
    }

    private static void ApplyRuntimeVisible(GameObject entity, bool visible)
    {
        var ui = entity.GetComponent<UIElementComponent>();
        if (ui != null)
        {
            var transform = entity.GetComponent<TransformComponent>();
            if (transform != null)
                transform.Scale = visible ? Vector2.One : Vector2.Zero;
            ui.isEnabled = visible;
        }
    }

    public static void PlaySfx(GameScene? scene, string entityName)
        => FindEntity(scene, entityName)?.GetComponent<AudioComponent>()?.Play();

    public static void SetShaderFloat(GameObject? entity, string parameterName, float value)
    {
        var shader = entity?.GetComponent<ShaderComponent>();
        if (shader == null)
            return;

        if (shader.Parameters == null)
            shader.Parameters = new List<ShaderParameterValue>();

        foreach (var parameter in shader.Parameters)
        {
            if (parameter != null && string.Equals(parameter.Name, parameterName, StringComparison.OrdinalIgnoreCase))
            {
                if (!parameter.Number.Equals(value))
                {
                    parameter.Number = value;
                    shader.MarkParametersDirty();
                }
                return;
            }
        }

        shader.AddParameter(new ShaderParameterValue
        {
            Name = parameterName,
            Kind = ShaderParameterKind.Float,
            Number = value,
        });
    }
}
