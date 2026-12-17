#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;
using Microsoft.Xna.Framework;

/// <summary>
/// NPC presenter/bridge: binds an <see cref="NpcDataComponent"/> row to the
/// sprite and to the sibling <see cref="DialogueRunnerComponent.GraphPath"/>.
/// <see cref="Talk"/> (wired from InteractionComponent.OnInteract) asks the
/// scene's "Game" DialogueBox to open the runner.
/// </summary>
public class NpcActor : ScriptComponent
{
    public NpcDataComponent? Row => _row;

    private const string NpcSheetPath = "dungeon_tiles";

    private NpcDataComponent? _row;
    private bool _initialized;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        _initialized = true;
        InitializeFromRow();
    }

    private void EnsureInitialized()
    {
        if (_initialized)
            return;

        _initialized = true;
        InitializeFromRow();
    }

    private void InitializeFromRow()
    {
        if (gameObject == null)
            return;

        var slot = gameObject.GetComponent<DataRowSlotComponent>();
        _row = slot?.GetRow<NpcDataComponent>();
        if (_row == null)
            return;

        var sprite = gameObject.GetComponent<SpriteComponent>();
        if (sprite != null)
        {
            sprite.SpriteSheetPath = string.IsNullOrWhiteSpace(_row.IconSheet) ? NpcSheetPath : _row.IconSheet;
            sprite.SliceIndex = _row.IconSlice;
            sprite.Colour = RpgRuntimeUtil.ToSpriteColour(_row.TintR, _row.TintG, _row.TintB);
        }

        var runner = gameObject.GetComponent<DialogueRunnerComponent>();
        if (runner != null)
            runner.GraphPath = _row.DialogueGraph;
    }

    /// <summary>InteractionComponent.OnInteract target: opens this NPC's dialogue graph.</summary>
    public void Talk()
    {
        EnsureInitialized();
        var scene = gameObject?.ContextScene;
        if (RpgRuntimeUtil.IsDialogueOpen(scene))
            return;

        var runner = gameObject?.GetComponent<DialogueRunnerComponent>();
        if (runner == null)
            return;

        var dialogueBox = RpgRuntimeUtil.FindDialogueBox(scene);
        dialogueBox?.Open(runner);
    }
}
