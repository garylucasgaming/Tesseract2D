#nullable enable
using Engine.Core.Runtime;

/// <summary>
/// Single place where the platformer scripts read the authored input actions
/// (Content/GameplayInput.inputactions), so action names and held/pressed
/// semantics stay consistent across player and flow code.
/// </summary>
public static class PlatformerInput
{
    public const string MoveAction = "Move";
    public const string JumpAction = "Jump";
    public const string StartAction = "Start";
    public const string MenuAction = "Menu";

    /// <summary>Horizontal move axis in -1..1 (keyboard, left stick X, D-pad).</summary>
    public static float MoveAxis => Input.GetAxis(MoveAction);

    /// <summary>True on the frame Jump is pressed.</summary>
    public static bool JumpPressed => Input.WasPressed(JumpAction);

    /// <summary>True while Jump is held (variable jump height).</summary>
    public static bool JumpHeld => Input.IsDown(JumpAction);

    /// <summary>True on the frame Start/confirm is pressed.</summary>
    public static bool StartPressed => Input.WasPressed(StartAction);

    /// <summary>True on the frame Pause/menu is pressed (opens or closes the shell).</summary>
    public static bool MenuPressed => Input.WasPressed(MenuAction);
}
