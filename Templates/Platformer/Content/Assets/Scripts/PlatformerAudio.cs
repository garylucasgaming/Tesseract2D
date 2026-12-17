#nullable enable
using Engine.Core.ECS;
using Engine.Core.ECS.Components;

/// <summary>Plays a one-shot clip from an entity carrying an AudioComponent.</summary>
internal static class PlatformerAudio
{
    public static void Play(GameObject? sfxEntity)
        => sfxEntity?.GetComponent<AudioComponent>()?.Play();
}
