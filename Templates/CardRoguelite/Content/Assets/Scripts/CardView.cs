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
    public const float HandBaseY = 586f;
    public const float HandHoverLift = 36f;
    public const float RewardSpacing = 214f;
    public const float RewardBaseY = 414f;
    public const float RewardHoverLift = 16f;

    public string CardRow = string.Empty;
    public string CardTitle = string.Empty;
    public string CardType = "Attack";
    public int Cost;
    public int ArtSlice;
    public string CardDescription = string.Empty;
    public bool IsReward;
    public int HandIndex;
    public int RewardSlot;

    [HideInInspector] public CardRogueliteGame? Controller { get; set; }
    [HideInInspector] public UIDragDropComponent? Drag { get; private set; }
    [HideInInspector] public PanelComponent? Panel { get; private set; }
    [HideInInspector] public TransformComponent? CardTransform { get; private set; }
    [HideInInspector] public GameObject? ArtObject { get; private set; }
    [HideInInspector] public GameObject? TitleLabel { get; private set; }
    [HideInInspector] public GameObject? CostLabel { get; private set; }
    [HideInInspector] public GameObject? TypeLabel { get; private set; }
    [HideInInspector] public GameObject? DescLabel { get; private set; }
    [HideInInspector] public GameObject? HotkeyLabel { get; private set; }

    private const string TitleFont = RogueliteUi.BodyFont;
    private const string BodyFont = RogueliteUi.BodyFont;
    private const string CostFont = RogueliteUi.DisplayFont;

    private Vector3 _baseTint = Vector3.One;
    private float _scale = 1f;
    private float _time;

    public static Vector2 RewardHome(int slot) => new(640f + (slot - 1) * RewardSpacing, RewardBaseY);

    public static Vector2 HandHome(int index, int count)
    {
        float mid = (Math.Max(1, count) - 1) * 0.5f;
        float offset = index - mid;
        return new Vector2(640f + offset * HandSpacing, HandBaseY - Math.Abs(offset) * 8f);
    }

    public void Configure(CardRogueliteGame controller, CardDataComponent card, bool isReward, int handIndex, int rewardSlot = 0)
    {
        Controller = controller;
        CardRow = card.DisplayName;
        CardTitle = string.IsNullOrWhiteSpace(card.Title) ? card.DisplayName : card.Title;
        CardType = string.IsNullOrWhiteSpace(card.CardType) ? "Skill" : card.CardType;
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
        sprite.TexturePath = "card_frame";
        sprite.SliceIndex = -1;
        sprite.isUI = true;
        sprite.Colour = Vector3.One;

        _baseTint = CardType switch
        {
            "Attack" => new Vector3(1.00f, 0.62f, 0.52f),
            "Power" => new Vector3(1.00f, 0.82f, 0.46f),
            "Skill" => new Vector3(0.54f, 0.80f, 1.00f),
            _ => new Vector3(0.90f, 0.92f, 0.97f),
        };

        Panel = gameObject.AddComponent<PanelComponent>();
        Panel.Sprite = sprite;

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
            transform.WorldPosition = HandHome(HandIndex, count);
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
        // Art icon (spritesheet cell from cards_art) presented in the dark art window.
        ArtObject = AddChild("CardArt_" + CardRow, true);
        var artTransform = ArtObject.GetComponent<TransformComponent>()!;
        artTransform.Origin = TransformComponent.TransformOrigin.TopLeft;
        artTransform.SizeX = 48f;
        artTransform.SizeY = 48f;
        var artSprite = ArtObject.AddComponent<SpriteComponent>();
        artSprite.SpriteSheetPath = "cards_art";
        artSprite.SliceIndex = ArtSlice;
        artSprite.isUI = true;
        artSprite.Colour = Vector3.One;
        var artImage = ArtObject.AddComponent<UIImageComponent>();
        artImage.Sprite = artSprite;
        artImage.isEnabled = false; // decorative: never intercepts pointer input

        CostLabel = AddChild("CardCost_" + CardRow, true);
        var costLabel = CostLabel.AddComponent<LabelComponent>();
        costLabel.Text = Cost.ToString();
        costLabel.FontAssetPath = CostFont;
        costLabel.TextSize = 48f;
        costLabel.TextColor = RogueliteUi.AccentGold;
        costLabel.isEnabled = false;

        TitleLabel = AddChild("CardTitle_" + CardRow, true);
        var titleLabel = TitleLabel.AddComponent<LabelComponent>();
        titleLabel.Text = CardTitle;
        titleLabel.FontAssetPath = TitleFont;
        titleLabel.TextSize = 42f;
        titleLabel.TextColor = RogueliteUi.TextPrimary;
        titleLabel.isEnabled = false;

        TypeLabel = AddChild("CardType_" + CardRow, true);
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

        DescLabel = AddChild("CardDesc_" + CardRow, true);
        var descLabel = DescLabel.AddComponent<LabelComponent>();
        descLabel.Text = WrapDescription(CardDescription, 17);
        descLabel.FontAssetPath = BodyFont;
        descLabel.TextSize = 40f;
        descLabel.TextColor = RogueliteUi.TextSoft;
        descLabel.isEnabled = false;

        // Hand slots are played with the number keys 1-8 (0 for slot 9), so
        // show the matching slot digit in the top-right corner of each card.
        if (!IsReward)
        {
            HotkeyLabel = AddChild("CardHotkey_" + CardRow, true);
            var hotkey = HotkeyLabel.AddComponent<LabelComponent>();
            hotkey.Text = (HandIndex + 1).ToString();
            hotkey.FontAssetPath = CostFont;
            hotkey.TextSize = 40f;
            hotkey.TextColor = RogueliteUi.AccentCyan;
            hotkey.isEnabled = false;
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

    public override void Update()
    {
        if (gameObject == null || CardTransform == null)
            return;

        _time += 1f / 60f;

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
            var home = HandHome(HandIndex, count);
            bool hovered = Panel != null && Panel.isHovered && Controller?.CanInteractWithHand(this) != false;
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

        // Hover glow is script-driven: brighten the frame tint while hovered/dragging.
        if (Panel != null)
        {
            float glow = dragging ? 0.14f : (Panel.isHovered ? 0.09f : 0f);
            var tint = _baseTint + new Vector3(glow);
            var sprite = gameObject.GetComponent<SpriteComponent>();
            if (sprite != null)
                sprite.Colour = new Vector3(
                    Math.Min(1f, tint.X),
                    Math.Min(1f, tint.Y + 0.03f * (float)Math.Sin(_time * 5f) * (Panel.isHovered || dragging ? 1f : 0f)),
                    Math.Min(1f, tint.Z));
        }

        LayoutChildren(basePosition, CardTransform.Rotation, _scale);
    }

    private void LayoutChildren(Vector2 center, float rotation, float scale)
    {
        float cos = (float)Math.Cos(rotation);
        float sin = (float)Math.Sin(rotation);

        void Place(GameObject? child, float lx, float ly, bool scaleText, bool rotate = true)
        {
            if (child == null)
                return;

            var t = child.GetComponent<TransformComponent>();
            if (t == null)
                return;

            float x = (lx * cos - ly * sin) * scale;
            float y = (lx * sin + ly * cos) * scale;
            t.WorldPosition = center + new Vector2(x, y);
            t.Rotation = rotate ? rotation : 0f;
            t.ScaleX = scaleText ? scale : 1f;
            t.ScaleY = scaleText ? scale : 1f;
        }

        // The art icon is drawn with Origin TopLeft (UI canvas sprite origins
        // are not converted from output pixels to source-cell pixels), so
        // position its top-left so its center tracks the card's art window.
        if (ArtObject != null)
        {
            var artT = ArtObject.GetComponent<TransformComponent>();
            if (artT != null)
            {
                const float artSize = 48f;
                const float artLocalCenterY = -46f;
                var desiredCenter = center + new Vector2(-artLocalCenterY * sin, artLocalCenterY * cos) * scale;
                var half = new Vector2(artSize * 0.5f * scale, artSize * 0.5f * scale);
                artT.WorldPosition = desiredCenter - new Vector2(half.X * cos - half.Y * sin, half.X * sin + half.Y * cos);
                artT.Rotation = rotation;
                artT.ScaleX = scale;
                artT.ScaleY = scale;
            }
        }
        // Label origins are TopLeft: place the label's top-left corner offset.
        Place(CostLabel, -66f, -103f, true);
        Place(HotkeyLabel, 52f, -103f, true);
        Place(TitleLabel, -65f, 18f, true);
        Place(TypeLabel, -65f, 42f, true);
        Place(DescLabel, -67f, 58f, true);
    }
}
