#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.ECS.Systems;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Input;
using GameComponent = Engine.Core.ECS.GameComponent;

/// <summary>
/// Runtime-built professional-shell UI helpers for the Platformer template
/// (plan doc 35 §8). The shell panels/buttons/labels are spawned at pause time
/// under the authored <c>HUDCanvas</c> entity — no scene edits — using the
/// same runtime-UI pattern as the other templates' shells. Buttons carry a
/// <see cref="PlatformerShellButtonComponent"/> whose <see cref="GameEvent"/>
/// forwarding mirrors Survival's <c>ShellButtonComponent</c>.
/// </summary>
internal static class PlatformerShellUi
{
    public const string Font = "Kenney Pixel";

    /// <summary>Spawns the shell root panel under <paramref name="canvas"/> and returns it.</summary>
    public static GameObject SpawnPanel(GameScene scene, GameObject canvas, string name, Vector2 position, Vector2 size)
    {
        var entity = SpawnChild(scene, canvas, name, position, size);

        // Sprite first: PanelComponent.OnEnabled reuses an existing sprite.
        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";
        entity.AddComponent<PanelComponent>();
        return entity;
    }

    public static GameObject AddButton(
        GameScene scene,
        UICanvasComponent canvas,
        GameObject parent,
        string name,
        string text,
        string action,
        Vector2 position,
        Vector2 size,
        string font,
        float textSize,
        Vector3 color)
    {
        var entity = SpawnChild(scene, parent, name, position, size);

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";

        var button = entity.AddComponent<ButtonComponent>();
        button.Clicked = new GameEvent
        {
            TargetGameObject = entity,
            TargetComponentTypeName = "PlatformerShellButtonComponent",
            MethodName = "Click",
        };
        // UICanvasComponent rebuilds ChildElements during Render; register
        // immediately too so headless input dispatch and first-frame clicks
        // see the runtime button.
        canvas.ChildElements.Add(button);

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = textSize;
        label.TextColor = color;
        label.Text = text;
        TuneReadableFont(label);

        var shellButton = entity.AddComponent<PlatformerShellButtonComponent>();
        shellButton.Action = action;
        return entity;
    }

    public static GameObject AddLabel(
        GameScene scene,
        GameObject parent,
        string name,
        string text,
        Vector2 position,
        Vector2 size,
        string font,
        float textSize,
        Vector3 color)
    {
        var entity = SpawnChild(scene, parent, name, position, size);

        var sprite = entity.AddComponent<SpriteComponent>();
        sprite.isUI = true;
        sprite.TexturePath = "ui_panel";

        var label = entity.AddComponent<LabelComponent>();
        label.FontAssetPath = font;
        label.TextSize = textSize;
        label.TextColor = color;
        label.Text = text;
        TuneReadableFont(label);
        return entity;
    }

    private static GameObject SpawnChild(GameScene scene, GameObject parent, string name, Vector2 position, Vector2 size)
    {
        var entity = scene.Spawn(name, parent, isRuntimeCreated: true);
        var transform = entity.GetComponent<TransformComponent>()!;
        transform.Origin = TransformComponent.TransformOrigin.TopLeft;
        transform.WorldPosition = position;
        transform.LocalPosition = position;
        transform.Size = size;
        transform.Scale = Vector2.One;
        return entity;
    }

    // ------------------------------------------------------------------
    // Audio settings (plan doc 35 §7: adopt the engine mixing facility)
    // ------------------------------------------------------------------

    private static readonly ConditionalWeakTable<AudioComponent, object> BaseVoiceVolumes = new();

    /// <summary>
    /// Pushes <see cref="PlatformerShellSettings"/> into the EXISTING audio
    /// facilities: the Master bus gain (the engine seeds a default Master bus
    /// even when the project authors no mixer asset) and the authored "Music"
    /// ambience component volume as a multiplier over its AUTHORED volume
    /// (captured at first apply, so the authored mix is scaled, never
    /// destroyed). Config-time frequency (settings changes + pause open),
    /// never per frame.
    /// </summary>
    public static void ApplyAudioSettings(GameScene? scene)
    {
        var mixer = scene?.Systems?.GetSystem<AudioSystem>()?.Mixer;
        var master = mixer?.FindBus(AudioMixer.MasterBusName);
        if (master != null)
            master.Gain = PlatformerShellSettings.MasterVolume;

        var music = FindEntity(scene, "Music")?.GetComponent<AudioComponent>();
        if (music == null)
            return;

        if (!BaseVoiceVolumes.TryGetValue(music, out var boxedAuthored))
        {
            boxedAuthored = music.Volume;
            BaseVoiceVolumes.Add(music, boxedAuthored);
        }

        float authored = (float)boxedAuthored!;
        float scaled = authored * PlatformerShellSettings.MusicVolume;
        if (MathF.Abs(music.Volume - scaled) > 0.001f)
            music.Volume = scaled;
    }

    // ------------------------------------------------------------------
    // Scene lookups (cold path: shell refs, labels)
    // ------------------------------------------------------------------

    /// <summary>Named-entity lookup including canvas descendants (labels live under panels).</summary>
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

    public static T? FindComponent<T>(GameScene? scene) where T : GameComponent
    {
        if (scene?.Entities == null)
            return null;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null)
                continue;

            var candidate = entity.GetComponent<T>();
            if (candidate != null)
                return candidate;
        }

        return null;
    }

    /// <summary>
    /// Content-pipeline TTF fonts arrive with collapsed glyph advances; a small
    /// native spacing keeps every shell label legible (doc 35 sec. 3.3).
    /// </summary>
    public static void TuneReadableFont(LabelComponent? label, float spacing = 2f)
    {
        if (label == null)
            return;

        if (Math.Abs(label.FontSpacing - spacing) > 0.0001f)
            label.FontSpacing = spacing;
    }

    // ------------------------------------------------------------------
    // Binding-derived controls text (plan doc 35 §8.4)
    // ------------------------------------------------------------------

    /// <summary>
    /// Controls text generated from the ACTIVE action-map bindings; a rebind
    /// is immediately reflected. Empty when no map is loaded (headless/rootless
    /// hosts keep their fallback).
    /// </summary>
    public static string BuildControlsText()
    {
        string menu = ActionKeyList(PlatformerInput.MenuAction);
        if (string.IsNullOrWhiteSpace(menu))
            return string.Empty;

        return
            "Move: " + OrDash(ActionKeyList(PlatformerInput.MoveAction)) + " (pad stick/d-pad)\n" +
            "Jump: " + OrDash(ActionKeyList(PlatformerInput.JumpAction)) + "\n" +
            "Start / confirm: " + OrDash(ActionKeyList(PlatformerInput.StartAction)) + "\n" +
            "Pause: " + menu;
    }

    private static string OrDash(string value) => string.IsNullOrWhiteSpace(value) ? "-" : value;

    /// <summary>Keyboard/mouse display names of an action joined with " / ".</summary>
    private static string ActionKeyList(string actionName)
    {
        var map = Input.Current?.ActionMap;
        if (map == null || !map.TryGet(actionName, out var action))
            return string.Empty;

        var builder = new System.Text.StringBuilder();
        foreach (var binding in action.Bindings)
        {
            if (binding.Device != InputDevice.Keyboard && binding.Device != InputDevice.Mouse)
                continue;

            string display = binding.GetDisplayName();
            if (string.IsNullOrWhiteSpace(display))
                continue;

            if (builder.Length > 0)
                builder.Append(" / ");
            builder.Append(display);
        }

        return builder.ToString();
    }

    /// <summary>
    /// Replaces the first keyboard binding of an action through the engine's
    /// persistent rebind facility (plan doc 35 §7:
    /// <c>InputManager.RebindAction</c> persists to the session's rebind
    /// profile). Other bindings (gamepad, extra keys) are kept.
    /// </summary>
    public static void RebindFirstKeyboardBinding(string actionName, Keys newKey)
    {
        var map = Input.Current?.ActionMap;
        if (map == null || !map.TryGet(actionName, out var action))
            return;

        var bindings = new List<InputBinding>(action.Bindings.Count);
        var replaced = false;
        foreach (var binding in action.Bindings)
        {
            if (!replaced && binding.Device == InputDevice.Keyboard)
            {
                bindings.Add(InputBinding.Key(newKey));
                replaced = true;
            }
            else
            {
                bindings.Add(binding);
            }
        }

        if (!replaced)
            bindings.Add(InputBinding.Key(newKey));

        // Persists the override to the session rebind profile automatically.
        Input.RebindAction(actionName, bindings.ToArray());
    }
}
