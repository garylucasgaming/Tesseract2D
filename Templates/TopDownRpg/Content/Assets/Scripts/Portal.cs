#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>
/// Gate transition actor on portal entities. <see cref="Enter"/> (wired from
/// InteractionComponent.OnInteract) requests a host scene change to
/// <see cref="TargetScene"/> unless dialogue is open; keeps the interaction
/// re-armable (OneShot=false) and records <see cref="LastRequestedScene"/> for
/// tests/telemetry.
/// </summary>
public class Portal : ScriptComponent
{
    public string TargetScene = string.Empty;
    public string Prompt = string.Empty;

    public string LastRequestedScene => _lastRequestedScene;

    private string _lastRequestedScene = string.Empty;

    public override void Start()
    {
        if (!IsActive)
            IsActive = true;
        var interaction = gameObject?.GetComponent<InteractionComponent>();
        if (interaction == null)
            return;

        interaction.OneShot = false;
        if (!string.IsNullOrWhiteSpace(Prompt))
            interaction.Prompt = Prompt;
    }

    /// <summary>InteractionComponent.OnInteract target: requests TargetScene unless a dialogue is open.</summary>
    public void Enter()
    {
        var scene = gameObject?.ContextScene;
        if (RpgRuntimeUtil.IsDialogueOpen(scene))
            return;

        string target = TargetScene ?? string.Empty;
        _lastRequestedScene = target;
        scene?.RequestSceneChange(target);
    }
}
