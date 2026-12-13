namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Marks this GameObject's transform as the 2D audio listener position
    /// (typically placed on the camera or the player). One active listener per
    /// scene: the first enabled one wins. With no enabled listener,
    /// <see cref="AudioSystem"/> playback is identical to pre-spatialization
    /// behavior (full volume, centered pan, component pitch).
    /// </summary>
    public class AudioListenerComponent : GameComponent
    {
    }
}
