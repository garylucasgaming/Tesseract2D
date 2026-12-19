#nullable enable
using System;
using System.Collections.Generic;
using System.Text;
using Engine.Core.ECS;
using Engine.Core.ECS.Attributes;
using Engine.Core.ECS.Components;
using Engine.Core.ECS.Components.UI;
using Engine.Core.Runtime;
using Microsoft.Xna.Framework;
using Vector3 = Microsoft.Xna.Framework.Vector3;

/// <summary>
/// Runtime hand / reward card widget. Builds its own label + art children,
/// handles hover fan lift with hover tilt/scale, drag state visuals and reports
/// drop/click intents to <see cref="CardRogueliteGame"/> (which decides and
/// mutates state on its next update, never inside the UI input pass).
/// </summary>
public class CardView : ScriptComponent
{
    public const float CardWidth = 164f;
    public const float CardHeight = 224f;

    public const float HandSpacing = 166f;
    public const float HandSideMargin = 24f;
    public const float DesignWidth = 1280f;
    public const float HandBaseY = 586f;
    public const float HandHoverLift = 36f;
    public const float RewardSpacing = 214f;
    public const float RewardBaseY = 414f;
    public const float RewardHoverLift = 16f;

    public string CardRow = string.Empty;
    public string CardTitle = string.Empty;
    public string CardType = "Attack";
    public string CardRarity = "Common";
    public string Icon = string.Empty;
    public int Cost;
    public int ArtSlice;
    public string CardDescription = string.Empty;
    public bool IsReward;
    public int HandIndex;
    public int RewardSlot;

    [HideInInspector] public CardRogueliteGame? Controller { get; set; }
    [HideInInspector] public bool IsSelected { get; private set; }
    [HideInInspector] public UIDragDropComponent? Drag { get; private set; }
    [HideInInspector] public PanelComponent? Panel { get; private set; }
    [HideInInspector] public TransformComponent? CardTransform { get; private set; }
    [HideInInspector] public GameObject? FrameObject { get; private set; }
    [HideInInspector] public GameObject? ArtObject { get; private set; }
    [HideInInspector] public GameObject? TitleLabel { get; private set; }
    [HideInInspector] public GameObject? CostLabel { get; private set; }
    [HideInInspector] public GameObject? TypeLabel { get; private set; }
    [HideInInspector] public GameObject? DescLabel { get; private set; }
    [HideInInspector] public GameObject? HotkeyLabel { get; private set; }

    // doc 35 sec.6.5: child references and transforms are cached once at
    // Configure/BuildChildren time instead of GetComponent walks every frame.
    private SpriteComponent? _frameSprite;
    private TransformComponent? _frameTransform;
    private TransformComponent? _artTransform;
    private TransformComponent? _costTransform;
    private TransformComponent? _titleTransform;
    private TransformComponent? _typeTransform;
    private TransformComponent? _descTransform;
    private TransformComponent? _hotkeyTransform;

    private const string TitleFont = RogueliteUi.BodyFont;
    private const string BodyFont = RogueliteUi.BodyFont;
    private const string CostFont = RogueliteUi.DisplayFont;

    private Vector3 _frameTint = new(255f, 255f, 255f);
    private float _scale = 1f;
    private float _time;

    /// <summary>
    /// Card frame texture. The HEAD-era art set has a single card_frame (no
    /// per-rarity variants), so every rarity renders the same frame; the Basic
    /// starter cards keep the common look.
    /// </summary>
    private static string RarityFrameTexture(string? rarity) => "card_frame";

    /// <summary>Icon tint by card type (the template's per-type accent palette).</summary>
    private static Vector3 IconTint(string? cardType) => cardType switch
    {
        "Attack" => new Vector3(255f, 158f, 132f),
        "Power" => new Vector3(255f, 209f, 117f),
        "Skill" => new Vector3(138f, 204f, 255f),
        _ => new Vector3(230f, 235f, 247f),
    };

    public static Vector2 RewardHome(int slot) => new(640f + (slot - 1) * RewardSpacing, RewardBaseY);

    /// <summary>
    /// Fan spacing derived from the viewport (doc 35 sec.6.5). Cards keep the
    /// authored <see cref="HandSpacing"/> while the whole fan fits inside the
    /// viewport minus <see cref="HandSideMargin"/> on both edges; wider hands
    /// compress evenly so even a full hand stays on screen at any resolution
    /// (spacing = (viewportWidth - 2 * margin - cardWidth) / (count - 1)).
    /// </summary>
    public static float HandSpacingFor(int count, float viewportWidth)
    {
        var width = viewportWidth > 1f ? viewportWidth : DesignWidth;
        if (count <= 1)
            return HandSpacing;
        var usable = Math.Max(0f, width - HandSideMargin * 2f - CardWidth);
        return Math.Min(HandSpacing, usable / (count - 1));
    }

    public static Vector2 HandHome(int index, int count, float viewportWidth = DesignWidth)
    {
        var width = viewportWidth > 1f ? viewportWidth : DesignWidth;
        float mid = (Math.Max(1, count) - 1) * 0.5f;
        float offset = index - mid;
        return new Vector2(width * 0.5f + offset * HandSpacingFor(count, width), HandBaseY - Math.Abs(offset) * 8f);
    }

    /// <summary>Viewport width the fan lays out against (falls back to the design width).</summary>
    private float ViewportWidth()
    {
        if (Controller != null)
            return Controller.GetUiViewportWidth();
        var viewport = gameObject?.ContextScene?.Session?.Viewport;
        return viewport.HasValue && viewport.Value.Width > 1 ? viewport.Value.Width : DesignWidth;
    }

    public void Configure(CardRogueliteGame controller, CardDataComponent card, bool isReward, int handIndex, int rewardSlot = 0)
    {
        Controller = controller;
        CardRow = card.DisplayName;
        CardTitle = string.IsNullOrWhiteSpace(card.Title) ? card.DisplayName : card.Title;
        CardType = string.IsNullOrWhiteSpace(card.CardType) ? "Skill" : card.CardType;
        CardRarity = string.IsNullOrWhiteSpace(card.Rarity) ? "Common" : card.Rarity;
        Icon = card.Icon ?? string.Empty;
        Cost = card.Cost;
        ArtSlice = card.ArtSlice;
        CardDescription = card.Description ?? string.Empty;
        IsReward = isReward;
        HandIndex = handIndex;
        RewardSlot = rewardSlot;

        var scene = gameObject?.ContextScene;
        var transform = gameObject!.GetComponent<TransformComponent>()
            ?? gameObject.AddComponent<TransformComponent>();
        CardTransform = transform;
        transform.Origin = TransformComponent.TransformOrigin.Center;
        transform.SizeX = CardWidth;
        transform.SizeY = CardHeight;
        transform.ScaleX = 1f;
        transform.ScaleY = 1f;
        transform.Rotation = 0f;

        var sprite = gameObject.AddComponent<SpriteComponent>();
        // HEAD-era art set: the card root is the card_frame backing; the frame
        // child rides below (see BuildChildren). Both stretch through the
        // engine nine-slice path.
        sprite.TexturePath = "card_frame";
        sprite.SliceIndex = -1;
        sprite.isUI = true;
        sprite.Colour = new Vector3(255f, 255f, 255f);
        sprite.NineSliceEnabled = true;
        sprite.NineSliceLeft = 28;
        sprite.NineSliceTop = 28;
        sprite.NineSliceRight = 28;
        sprite.NineSliceBottom = 28;
        _frameSprite = sprite;

        Panel = gameObject.AddComponent<PanelComponent>();
        Panel.Sprite = sprite;

        // doc 35 sec.3.4: hand and reward cards join the owning canvas's focus
        // set, so the engine's directional navigation / hover-to-focus sync
        // can drive the selection (the controller mirrors focus into its
        // selection index; Submit has no effect on plain panels).
        var focusTarget = gameObject.AddComponent<UIFocusTargetComponent>();
        focusTarget.IsFocusable = true;

        if (IsReward)
        {
            Panel.Clicked = new GameEvent
            {
                TargetGameObject = gameObject,
                TargetComponentTypeName = "CardView",
                MethodName = "OnRewardClicked",
            };
        }
        else
        {
            Drag = gameObject.AddComponent<UIDragDropComponent>();
            Drag.Dropped = new GameEvent
            {
                TargetGameObject = gameObject,
                TargetComponentTypeName = "CardView",
                MethodName = "OnDragDropped",
            };
        }

        BuildChildren(scene);

        // Snap to the initial slot and lay the children out immediately so the
        // first rendered frame is already in place.
        if (IsReward)
        {
            transform.WorldPosition = RewardHome(RewardSlot);
            transform.Rotation = (RewardSlot - 1) * 0.03f;
        }
        else
        {
            int count = Math.Max(1, Controller?.HandCount ?? 1);
            float mid = (count - 1) * 0.5f;
            float offset = HandIndex - mid;
            transform.WorldPosition = HandHome(HandIndex, count, ViewportWidth());
            transform.Rotation = offset * 0.045f;
        }

        IsActive = true;
        Update();
    }

    private GameObject AddChild(string name, bool isUi)
    {
        var scene = gameObject!.ContextScene!;
        var child = scene.Spawn(name, gameObject, true);
        var t = child.GetComponent<TransformComponent>()!;
        t.ScaleX = 1f;
        t.ScaleY = 1f;
        return child;
    }

    private void BuildChildren(GameScene? scene)
    {
        // Kit rarity frame (Plan 34 Phase 3): square 128px kit frame stretched
        // to the card rect through the engine nine-slice path; the borders keep
        // native pixels while the flat interior fills the card. Spawned first
        // so it draws beneath the art icon and labels.
        FrameObject = AddChild("CardFrame_" + CardRow, true);
        _frameTransform = FrameObject.GetComponent<TransformComponent>()!;
        var frameTransform = _frameTransform;
        frameTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
        frameTransform.SizeX = CardWidth;
        frameTransform.SizeY = CardHeight;
        var frameSprite = FrameObject.AddComponent<SpriteComponent>();
        frameSprite.TexturePath = RarityFrameTexture(CardRarity);
        frameSprite.SliceIndex = -1;
        frameSprite.isUI = true;
        frameSprite.Colour = new Vector3(255f, 255f, 255f);
        frameSprite.NineSliceEnabled = true;
        frameSprite.NineSliceLeft = 24;
        frameSprite.NineSliceTop = 24;
        frameSprite.NineSliceRight = 24;
        frameSprite.NineSliceBottom = 24;
        var frameImage = FrameObject.AddComponent<UIImageComponent>();
        frameImage.Sprite = frameSprite;
        frameImage.isEnabled = false; // decorative: never intercepts pointer input
        _frameSprite = frameSprite;

        // Art icon: spritesheet cell from cards_art (the HEAD-era art set has
        // no separate Icons/ textures), tinted per card type at runtime.
        ArtObject = AddChild("CardArt_" + CardRow, true);
        _artTransform = ArtObject.GetComponent<TransformComponent>()!;
        var artTransform = _artTransform;
        artTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
        artTransform.SizeX = 48f;
        artTransform.SizeY = 48f;
        var artSprite = ArtObject.AddComponent<SpriteComponent>();
        artSprite.SpriteSheetPath = "cards_art";
        artSprite.SliceIndex = ArtSlice;
        artSprite.isUI = true;
        artSprite.Colour = IconTint(CardType);
        var artImage = ArtObject.AddComponent<UIImageComponent>();
        artImage.Sprite = artSprite;
        artImage.isEnabled = false; // decorative: never intercepts pointer input

        CostLabel = AddChild("CardCost_" + CardRow, true);
        _costTransform = CostLabel.GetComponent<TransformComponent>();
        var costLabel = CostLabel.AddComponent<LabelComponent>();
        costLabel.Text = Cost.ToString();
        costLabel.FontAssetPath = CostFont;
        costLabel.TextSize = 48f;
        costLabel.TextColor = RogueliteUi.AccentGold;
        costLabel.isEnabled = false;
        RogueliteUi.ApplyTracking(costLabel);

        TitleLabel = AddChild("CardTitle_" + CardRow, true);
        _titleTransform = TitleLabel.GetComponent<TransformComponent>();
        var titleLabel = TitleLabel.AddComponent<LabelComponent>();
        titleLabel.Text = CardTitle;
        titleLabel.FontAssetPath = TitleFont;
        titleLabel.TextSize = 42f;
        titleLabel.TextColor = RogueliteUi.TextPrimary;
        titleLabel.isEnabled = false;
        RogueliteUi.ApplyTracking(titleLabel);

        TypeLabel = AddChild("CardType_" + CardRow, true);
        _typeTransform = TypeLabel.GetComponent<TransformComponent>();
        var typeLabel = TypeLabel.AddComponent<LabelComponent>();
        typeLabel.Text = CardType.ToUpperInvariant();
        typeLabel.FontAssetPath = BodyFont;
        typeLabel.TextSize = 32f;
        typeLabel.TextColor = CardType switch
        {
            "Attack" => RogueliteUi.AccentRed,
            "Power" => RogueliteUi.AccentGold,
            _ => RogueliteUi.AccentCyan,
        };
        typeLabel.isEnabled = false;
        RogueliteUi.ApplyTracking(typeLabel);

        DescLabel = AddChild("CardDesc_" + CardRow, true);
        _descTransform = DescLabel.GetComponent<TransformComponent>();
        var descLabel = DescLabel.AddComponent<LabelComponent>();
        descLabel.Text = WrapDescription(CardDescription, 17);
        descLabel.FontAssetPath = BodyFont;
        descLabel.TextSize = 40f;
        descLabel.TextColor = RogueliteUi.TextSoft;
        descLabel.isEnabled = false;
        RogueliteUi.ApplyTracking(descLabel);

        // Hand slots are played with the number keys 1-8 (0 for slot 9), so
        // show the matching slot digit in the top-right corner of each card.
        if (!IsReward)
        {
            HotkeyLabel = AddChild("CardHotkey_" + CardRow, true);
            _hotkeyTransform = HotkeyLabel.GetComponent<TransformComponent>();
            var hotkey = HotkeyLabel.AddComponent<LabelComponent>();
            hotkey.Text = (HandIndex + 1).ToString();
            hotkey.FontAssetPath = CostFont;
            hotkey.TextSize = 40f;
            hotkey.TextColor = RogueliteUi.AccentCyan;
            hotkey.isEnabled = false;
            RogueliteUi.ApplyTracking(hotkey);
        }
    }

    private static string WrapDescription(string text, int maxChars)
    {
        if (string.IsNullOrWhiteSpace(text))
            return string.Empty;

        var lines = new List<string>();
        foreach (var paragraph in text.Split('\n'))
        {
            var words = paragraph.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var line = new StringBuilder();
            foreach (var word in words)
            {
                if (line.Length > 0 && line.Length + 1 + word.Length > maxChars)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }
                if (line.Length > 0)
                    line.Append(' ');
                line.Append(word);
            }
            if (line.Length > 0)
                lines.Add(line.ToString());
        }
        return string.Join("\n", lines);
    }

    public void OnDragDropped()
    {
        Controller?.OnCardDragDropped(this);
    }

    public void OnRewardClicked()
    {
        Controller?.OnRewardCardClicked(this);
    }

    /// <summary>Keyboard/gamepad selection highlight (doc 35 sec.6.5 hand navigation).</summary>
    public void SetSelected(bool selected)
    {
        if (IsSelected == selected)
            return;
        IsSelected = selected;
    }

    /// <summary>
    /// Re-slots an existing view in place after an incremental hand sync:
    /// updates the fan index, the entity name and the hotkey digit without
    /// rebuilding the widget (doc 35 sec.6.5).
    /// </summary>
    public void SetHandIndex(int index)
    {
        if (HandIndex == index)
            return;
        HandIndex = index;
        if (gameObject != null)
            gameObject.Name = "HandCard_" + index;
        var hotkey = HotkeyLabel?.GetComponent<LabelComponent>();
        if (hotkey != null)
        {
            hotkey.Text = (index + 1).ToString();
            RogueliteUi.ApplyTracking(hotkey);
        }
    }

    public override void Update()
    {
        if (gameObject == null || CardTransform == null)
            return;

        _time += DeltaTime;

        bool dragging = Drag != null && Drag.IsDragging;
        Vector2 basePosition;
        float targetRotation;
        float targetScale;

        if (dragging)
        {
            // UIInputSystem moves the root transform with the mouse; keep children attached.
            basePosition = CardTransform.WorldPosition;
            targetRotation = 0f;
            targetScale = 1.06f;
        }
        else if (IsReward)
        {
            var home = RewardHome(RewardSlot);
            bool hovered = Panel != null && Panel.isHovered;
            var target = home + new Vector2(0f, (hovered ? -RewardHoverLift : 0f) + 2.5f * (float)Math.Sin(_time * 2.4f + RewardSlot));
            basePosition = Vector2.Lerp(CardTransform.WorldPosition, target, 0.3f);
            CardTransform.WorldPosition = basePosition;
            targetRotation = hovered ? 0f : (RewardSlot - 1) * 0.03f;
            targetScale = hovered ? 1.05f : 1f;
        }
        else
        {
            // Hand fan: side cards ride slightly higher and tilt outward.
            int count = Math.Max(1, Controller?.HandCount ?? 1);
            var home = HandHome(HandIndex, count, ViewportWidth());
            bool focused = IsSelected || (Panel != null && Panel.isHovered);
            bool hovered = focused && Controller?.CanInteractWithHand(this) != false;
            var target = home + new Vector2(0f, (hovered ? -HandHoverLift : 0f) + 1.8f * (float)Math.Sin(_time * 2.2f + HandIndex));
            basePosition = Vector2.Lerp(CardTransform.WorldPosition, target, 0.35f);
            CardTransform.WorldPosition = basePosition;
            float mid = (count - 1) * 0.5f;
            targetRotation = hovered ? 0f : (HandIndex - mid) * 0.045f;
            targetScale = hovered ? 1.05f : 1f;
        }

        _scale = MathHelper.Lerp(_scale, targetScale, 0.3f);
        if (!dragging)
        {
            CardTransform.Rotation = MathHelper.Lerp(CardTransform.Rotation, targetRotation, 0.3f);
            CardTransform.ScaleX = _scale;
            CardTransform.ScaleY = _scale;
        }
        else
        {
            CardTransform.Rotation = 0f;
            CardTransform.ScaleX = _scale;
            CardTransform.ScaleY = _scale;
        }

        // Hover/selection glow is script-driven: brighten the frame tint while
        // hovered/selected/dragging. Tints are authored in the 0-255 byte
        // contract of SpriteComponent.Colour.
        if (Panel != null)
        {
            bool focused = dragging || IsSelected || Panel.isHovered;
            float glow = dragging ? 36f : (focused ? 23f : 0f);
            var tint = _frameTint + new Vector3(glow);
            var sprite = _frameSprite;
            if (sprite != null)
                sprite.Colour = new Vector3(
                    Math.Min(255f, tint.X),
                    Math.Min(255f, tint.Y + 7f * (float)Math.Sin(_time * 5f) * (focused ? 1f : 0f)),
                    Math.Min(255f, tint.Z));
        }

        LayoutChildren(basePosition, CardTransform.Rotation, _scale);
    }

    private void LayoutChildren(Vector2 center, float rotation, float scale)
    {
        float cos = (float)Math.Cos(rotation);
        float sin = (float)Math.Sin(rotation);

        void Place(TransformComponent? t, float lx, float ly, bool scaleText, bool rotate = true)
        {
            if (t == null)
                return;

            float x = (lx * cos - ly * sin) * scale;
            float y = (lx * sin + ly * cos) * scale;
            t.WorldPosition = center + new Vector2(x, y);
            t.Rotation = rotate ? rotation : 0f;
            t.ScaleX = scaleText ? scale : 1f;
            t.ScaleY = scaleText ? scale : 1f;
        }

        // The rarity frame child covers the full card rect: track the card's
        // center/rotation/scale exactly like the root sprite does.
        if (_frameTransform != null)
        {
            _frameTransform.WorldPosition = center - new Vector2(
                (CardWidth * 0.5f * scale) * cos - (CardHeight * 0.5f * scale) * sin,
                (CardWidth * 0.5f * scale) * sin + (CardHeight * 0.5f * scale) * cos);
            _frameTransform.Rotation = rotation;
            _frameTransform.ScaleX = scale;
            _frameTransform.ScaleY = scale;
        }
        // The art icon is drawn with Origin TopLeft (UI canvas sprite origins
        // are not converted from output pixels to source-cell pixels), so
        // position its top-left so its center tracks the card's art window.
        if (_artTransform != null)
        {
            const float artSize = 48f;
            const float artLocalCenterY = -46f;
            var desiredCenter = center + new Vector2(-artLocalCenterY * sin, artLocalCenterY * cos) * scale;
            var half = new Vector2(artSize * 0.5f * scale, artSize * 0.5f * scale);
            _artTransform.WorldPosition = desiredCenter - new Vector2(half.X * cos - half.Y * sin, half.X * sin + half.Y * cos);
            _artTransform.Rotation = rotation;
            _artTransform.ScaleX = scale;
            _artTransform.ScaleY = scale;
        }
        // Label origins are TopLeft: place the label's top-left corner offset.
        Place(_costTransform, -66f, -103f, true);
        Place(_hotkeyTransform, 52f, -103f, true);
        Place(_titleTransform, -65f, 18f, true);
        Place(_typeTransform, -65f, 42f, true);
        Place(_descTransform, -67f, 58f, true);
    }
}
