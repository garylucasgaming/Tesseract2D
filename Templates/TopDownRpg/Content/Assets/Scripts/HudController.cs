#nullable enable
using System;
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Microsoft.Xna.Framework;

/// <summary>
/// Presenter for the HUD labels/icons. HeroController pushes stats and
/// equipment through <see cref="SetStats"/>/<see cref="SetEquipment"/>/<see cref="SetEquipmentIcon"/>;
/// every frame Update ticks the transient message countdown, derives the
/// interaction prompt from the nearest enabled <see cref="InteractionComponent"/>
/// in range and floats that prompt above the player in world space.
/// Label/icon references are serialized GameObjects with FindByName fallbacks.
/// </summary>
public class HudController : ScriptComponent
{
    public GameObject? HpLabel;
    public GameObject? ManaLabel;
    public GameObject? LoadoutLabel;
    public GameObject? SwordLabel;
    public GameObject? ArmorLabel;
    public GameObject? SpellLabel;
    public GameObject? QuestLabel;
    public GameObject? MessageLabel;
    public GameObject? MessagePanel;
    public GameObject? PromptLabel;
    public GameObject? PromptPanel;
    public GameObject? ControlsLabel;
    public GameObject? SwordIcon;
    public GameObject? ArmorIcon;
    public GameObject? SpellIcon;

    public string PromptText => _promptText;
    public string MessageText => _messageText;

    private float FrameDt => DeltaTime;

    private string _promptText = string.Empty;
    private string _messageText = string.Empty;
    private float _messageRemaining;

    // Cached actor reference: the player entity is stable for the lifetime of
    // a scene, so its transform is resolved once instead of per frame.
    private TransformComponent? _playerTransform;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        EnsureReferences();
        SetLabelText(PromptLabel, string.Empty);        SetLabelText(MessageLabel, string.Empty);
        SetLabelText(ControlsLabel,
            "Move: WASD / Arrows   Attack: Z / J   Cast: X / K\n" +
            "Interact: E / Enter   Change Gear: Q Sword  R Armor  F Spell");
        HidePanel(MessagePanel);
        HidePanel(PromptPanel);
        SetLabelScale(PromptLabel, 0f);
        _promptText = string.Empty;
        _messageText = string.Empty;
        _messageRemaining = 0f;
    }

    /// <summary>Updates the HP and mana labels.</summary>
    public void SetStats(int hp, int maxHp, int mana, int maxMana)
    {
        EnsureReferences();
        SetLabelText(HpLabel, $"HP: {hp}/{maxHp}");
        SetLabelText(ManaLabel, $"MP: {mana}/{maxMana}");
    }

    /// <summary>Updates the three equipped-item rows (name plus change-gear key hint).</summary>
    public void SetEquipment(string sword, string armor, string spell)
    {
        EnsureReferences();
        SetLabelText(SwordLabel, $"Sword: {sword ?? string.Empty}  [Q]");
        SetLabelText(ArmorLabel, $"Armor: {armor ?? string.Empty}  [R]");
        SetLabelText(SpellLabel, $"Spell: {spell ?? string.Empty}  [F]");
        if (SwordLabel == null && LoadoutLabel != null)
            SetLabelText(LoadoutLabel, $"Sword: {sword ?? string.Empty}  Armor: {armor ?? string.Empty}  Spell: {spell ?? string.Empty}");
    }

    /// <summary>
    /// Re-binds one equipment icon sprite ("SwordIcon"/"ArmorIcon"/"SpellIcon")
    /// to a spritesheet slice and tint colour. Assignments are skipped when the
    /// value is unchanged so the sprite loader is not dirtied every frame.
    /// </summary>
    public void SetEquipmentIcon(string iconName, string sheetPath, int slice, float r, float g, float b)
    {
        GameObject? icon = null;
        if (string.Equals(iconName, "SwordIcon", StringComparison.OrdinalIgnoreCase))
        {
            EnsureReferences();
            icon = SwordIcon;
        }
        else if (string.Equals(iconName, "ArmorIcon", StringComparison.OrdinalIgnoreCase))
        {
            EnsureReferences();
            icon = ArmorIcon;
        }
        else if (string.Equals(iconName, "SpellIcon", StringComparison.OrdinalIgnoreCase))
        {
            EnsureReferences();
            icon = SpellIcon;
        }

        if (icon == null)
            return;

        var sprite = icon.GetComponent<SpriteComponent>();
        if (sprite == null)
            sprite = icon.AddComponent<SpriteComponent>();

        if (!string.Equals(sprite.SpriteSheetPath, sheetPath, StringComparison.Ordinal))
            sprite.SpriteSheetPath = sheetPath;
        if (sprite.SliceIndex != slice)
            sprite.SliceIndex = slice;

        var colour = RpgRuntimeUtil.ToSpriteColour(r, g, b);
        if (sprite.Colour != colour)
            sprite.Colour = colour;
    }

    /// <summary>Updates the quest tracker label text.</summary>
    public void SetQuestText(string text)
    {
        EnsureReferences();
        SetLabelText(QuestLabel, text ?? string.Empty);
    }

    /// <summary>Shows a transient message for <paramref name="seconds"/> seconds.</summary>
    public void ShowMessage(string text, float seconds = 2.5f)
    {
        EnsureReferences();
        _messageText = text ?? string.Empty;
        _messageRemaining = Math.Max(0f, seconds);
        SetLabelText(MessageLabel, _messageText);
        if (!string.IsNullOrEmpty(_messageText))
            ShowPanel(MessagePanel);
        else
            HidePanel(MessagePanel);
    }

    /// <summary>Sets the prompt label and the value exposed by <see cref="PromptText"/>.</summary>
    public void SetPrompt(string text)
    {
        EnsureReferences();
        _promptText = text ?? string.Empty;
        SetLabelText(PromptLabel, _promptText);
    }

    public override void Update()
    {
        var scene = gameObject?.ContextScene;
        if (scene?.Context?.PlayState != true)
            return;

        EnsureReferences();
        // doc 35 sec. 3.3: label tracking is recorded when refs resolve
        // (EnsureReferences) and applied by the engine at font-load time; no
        // per-frame tune walk here anymore.

        if (!string.IsNullOrEmpty(_messageText))
        {
            _messageRemaining -= FrameDt;
            if (_messageRemaining <= 0f)
            {
                _messageRemaining = 0f;
                _messageText = string.Empty;
                SetLabelText(MessageLabel, string.Empty);
                HidePanel(MessagePanel);
            }
        }
        else
        {
            HidePanel(MessagePanel);
        }

        InteractionComponent? best = null;
        float bestDistanceSq = float.MaxValue;

        if (_playerTransform == null || _playerTransform.gameObject == null)
            _playerTransform = RpgRuntimeUtil.FindEntity(scene, "Player")?.GetComponent<TransformComponent>();
        var playerTransform = _playerTransform;
        Vector2 playerPosition = playerTransform?.WorldPosition ?? Vector2.Zero;

        foreach (var entity in scene.Entities.GetSerializableEntities())
        {
            if (entity == null || !entity.isActive)
                continue;

            var interaction = entity.GetComponent<InteractionComponent>();
            if (interaction == null || !interaction.isEnabled)
                continue;

            var transform = entity.GetComponent<TransformComponent>();
            if (transform == null)
                continue;

            if (playerTransform != null)
            {
                float radius = Math.Max(0f, interaction.Radius);
                if (Vector2.DistanceSquared(playerPosition, transform.WorldPosition) > radius * radius + 0.0001f)
                    continue;
            }
            else if (!interaction.InRange)
            {
                continue;
            }

            float distanceSq = playerTransform != null
                ? Vector2.DistanceSquared(playerPosition, transform.WorldPosition)
                : 0f;

            if (best == null || distanceSq < bestDistanceSq)
            {
                best = interaction;
                bestDistanceSq = distanceSq;
            }
        }

        string prompt = best?.Prompt ?? string.Empty;
        SetPrompt(string.IsNullOrEmpty(prompt) ? string.Empty : "[E] " + prompt);
        UpdatePromptVisual(_promptText, playerPosition);
    }

    private void UpdatePromptVisual(string text, Vector2 playerPosition)
    {
        var label = PromptLabel?.GetComponent<LabelComponent>();
        var labelTransform = PromptLabel?.GetComponent<TransformComponent>();
        var panelTransform = PromptPanel?.GetComponent<TransformComponent>();

        if (string.IsNullOrEmpty(text) || label == null || labelTransform == null)
        {
            SetLabelScale(PromptLabel, 0f);
            HidePanel(PromptPanel);
            return;
        }

        float textScale = label.TextSize / 48f;
        Vector2 measured = label.Font != null
            ? label.Font.MeasureString(text) * textScale
            : new Vector2(Math.Max(1, text.Length) * 6.2f * textScale, 20f * textScale);
        float padX = 6f;
        float padY = 2f;
        float boxWidth = Math.Max(28f, measured.X + padX * 2f);
        float boxHeight = Math.Max(18f, measured.Y + padY * 2f);
        float boxX = playerPosition.X - boxWidth * 0.5f;
        float boxY = playerPosition.Y - 10f - boxHeight - 10f;

        SetLabelScale(PromptLabel, 1f);
        ShowPanel(PromptPanel);
        SetTransform(labelTransform, boxX + padX, boxY + padY - 1f, 16f, 16f);
        if (panelTransform != null)
            SetTransform(panelTransform, boxX, boxY, boxWidth, boxHeight);
    }

    private void EnsureReferences()
    {
        var scene = gameObject?.ContextScene;
        HpLabel ??= RpgRuntimeUtil.FindEntity(scene, "HpLabel");
        ManaLabel ??= RpgRuntimeUtil.FindEntity(scene, "ManaLabel");
        LoadoutLabel ??= RpgRuntimeUtil.FindEntity(scene, "LoadoutLabel");
        SwordLabel ??= RpgRuntimeUtil.FindEntity(scene, "SwordLabel");
        ArmorLabel ??= RpgRuntimeUtil.FindEntity(scene, "ArmorLabel");
        SpellLabel ??= RpgRuntimeUtil.FindEntity(scene, "SpellLabel");
        QuestLabel ??= RpgRuntimeUtil.FindEntity(scene, "QuestLabel");
        MessageLabel ??= RpgRuntimeUtil.FindEntity(scene, "MessageLabel");
        MessagePanel ??= RpgRuntimeUtil.FindEntity(scene, "MessagePanel");
        PromptLabel ??= RpgRuntimeUtil.FindEntity(scene, "PromptLabel");
        PromptPanel ??= RpgRuntimeUtil.FindEntity(scene, "PromptPanel");
        ControlsLabel ??= RpgRuntimeUtil.FindEntity(scene, "ControlsLabel");
        SwordIcon ??= RpgRuntimeUtil.FindEntity(scene, "SwordIcon");
        ArmorIcon ??= RpgRuntimeUtil.FindEntity(scene, "ArmorIcon");
        SpellIcon ??= RpgRuntimeUtil.FindEntity(scene, "SpellIcon");

        // doc 35 sec. 3.3: record label tracking once when refs resolve
        // (idempotent; the engine applies FontSpacing at font-load time).
        TuneAllLabels();
    }

    private void TuneAllLabels()
    {
        RpgRuntimeUtil.TuneReadableFont(HpLabel);
        RpgRuntimeUtil.TuneReadableFont(ManaLabel);
        RpgRuntimeUtil.TuneReadableFont(SwordLabel);
        RpgRuntimeUtil.TuneReadableFont(ArmorLabel);
        RpgRuntimeUtil.TuneReadableFont(SpellLabel);
        RpgRuntimeUtil.TuneReadableFont(QuestLabel);
        RpgRuntimeUtil.TuneReadableFont(MessageLabel);
        RpgRuntimeUtil.TuneReadableFont(PromptLabel);
        RpgRuntimeUtil.TuneReadableFont(ControlsLabel);
    }

    private static void SetLabelText(GameObject? labelObject, string text)
    {
        var label = labelObject?.GetComponent<LabelComponent>();
        if (label == null)
            return;
        RpgRuntimeUtil.TuneReadableFont(label);
        if (label.Text != text)
            label.Text = text;
    }

    private static void SetLabelScale(GameObject? labelObject, float scale)
    {
        var transform = labelObject?.GetComponent<TransformComponent>();
        if (transform == null)
            return;
        transform.Scale = new Vector2(scale, scale);
    }

    private static void ShowPanel(GameObject? panelObject)
    {
        var transform = panelObject?.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = Vector2.One;
    }

    private static void HidePanel(GameObject? panelObject)
    {
        var transform = panelObject?.GetComponent<TransformComponent>();
        if (transform != null)
            transform.Scale = Vector2.Zero;
    }

    private static void SetTransform(TransformComponent transform, float x, float y, float sizeX, float sizeY)
    {
        transform.X = x;
        transform.Y = y;
        transform.XOffset = x;
        transform.YOffset = y;
        transform.SizeX = sizeX;
        transform.SizeY = sizeY;
    }
}
