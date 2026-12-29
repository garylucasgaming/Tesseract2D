using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace Engine.Core.Serialization
{
    [JsonConverter(typeof(JsonStringEnumConverter))]
    public enum QualityTier
    {
        Low,
        Medium,
        High
    }

    public sealed class RenderingSettingsDto
    {
        public QualityTier QualityTier { get; set; } = QualityTier.Medium;
        public string GraphicsBackend { get; set; } = "DesktopGL";

        /// <summary>
        /// Authored game resolution. Viewports letterbox to this aspect; zero or
        /// negative values fall back to the free-aspect behavior.
        /// </summary>
        public int TargetWidth { get; set; } = 1280;
        public int TargetHeight { get; set; } = 720;

        /// <summary>
        /// B5 polish: render the lighting system's lightmap (and Tier 2 normals
        /// target) at full viewport resolution instead of the half-res default
        /// (locked lighting decision 8). Sharper falloff edges and per-pixel
        /// Tier 2 detail at ~4× the lighting fill cost. Default false = half-res.
        /// </summary>
        public bool LightmapFullResolution { get; set; }

        /// <summary>
        /// Keep the OS cursor visible while the simulation plays. Default true:
        /// play forwards absolute mouse position without pointer lock. Projects
        /// that need captured mouse look (FPS-style aiming) author false so the
        /// editor viewport locks the cursor during play as before.
        /// </summary>
        public bool ShowCursorInPlay { get; set; } = true;
    }

    public sealed class EditorPreferencesDto
    {
        public int GridSizeX { get; set; } = 1;
        public int GridSizeY { get; set; } = 1;
        public bool ShowGrid { get; set; } = true;
        public string GizmoMode { get; set; } = "Transform";
        public Dictionary<string, string> PanelState { get; set; } = new();
    }

    public sealed class ContentSettingsDto
    {
        public string ContentRoot { get; set; } = "Content";
        public string AssetsRoot { get; set; } = "Content/Assets";
        public string ScriptSourceRoot { get; set; } = "Content/Assets/Scripts";
        public string ScriptOutputRoot { get; set; } = "";
        public string ScenesRoot { get; set; } = "Content/Assets/Scenes";
        public string DatabasesRoot { get; set; } = "Content/Assets/Databases";
        public string TargetPlatform { get; set; } = "Desktop";
    }

    /// <summary>
    /// Editor-only physics settings. Collision category bits come from the
    /// Aether.Physics2D <c>Category</c> flags enum (None, Cat1..Cat31, All),
    /// whose member names are fixed in the external package, so projects name
    /// them here and the editor maps bit → display name. The physics runtime
    /// keeps consuming the raw bitmask; these names never reach it.
    /// </summary>
    public sealed class PhysicsSettingsDto
    {
        /// <summary>
        /// Display names for category bits 1..31. Index 0 names Cat1 (bit 1),
        /// index 30 names Cat31 (bit 30); null/empty/extra entries fall back to
        /// the enum member name. Editor display only — saved collider values
        /// stay numeric bitmasks.
        /// </summary>
        public List<string?> CategoryNames { get; set; } = new();
    }

    /// <summary>
    /// Editor-authored multiplayer session settings persisted in the project
    /// manifest. The editor validates and persists these; in-built games consume
    /// them at runtime through <c>Engine.Networking.Session.MultiplayerLauncher</c>.
    /// </summary>
    public sealed class MultiplayerSettingsDto
    {
        /// <summary>Session simulation tick rate in Hz (validated 1..240 by the editor).</summary>
        public int TickRate { get; set; } = 30;

        /// <summary>Maximum players the session admits (validated 1..64 by the editor).</summary>
        public int MaxPlayers { get; set; } = 8;

        /// <summary>UDP port the listen/dedicated server binds (validated 1..65535 by the editor).</summary>
        public int Port { get; set; } = 27015;

        /// <summary>Opts the session into NAT punch-through when a transport supports it.</summary>
        public bool NatPunch { get; set; }

        /// <summary>
        /// NAT punch server (introducer) the host registers with and clients
        /// punch through when <see cref="NatPunch"/> is true, as "host" or
        /// "host:port" (a bare host uses the launcher's default punch port).
        /// Only meaningful when <see cref="NatPunch"/> is true.
        /// </summary>
        public string PunchServerAddress { get; set; } = "";

        /// <summary>
        /// Default replicated-entity authority: "Server" or "PlayerOwner". Unknown
        /// values normalize to "Server".
        /// </summary>
        public string DefaultAuthority { get; set; } = "Server";

        /// <summary>
        /// Scene players join into and the dedicated server loads (scene name or
        /// manifest scene path); empty means "use the project's startup scene".
        /// </summary>
        public string JoinScene { get; set; } = "";
    }

    public class ProjectManifest
    {
        /// <summary>Pinned manifest schema version; the DTO default references this instead of SerializationVersion.Current.</summary>
        public const int FormatVersion = 1;

        public int Version { get; set; } = FormatVersion;
        public string EngineVersion { get; set; } = "1.0.0";
        public string ProjectName { get; set; } = "New Project";
        public string LastUsedScene { get; set; } = "";

        /// <summary>
        /// List of target platform build targets enabled for this project (e.g., "Desktop", "Android", "Web").
        /// </summary>
        public List<string> TargetPlatforms { get; set; } = new List<string> { "Desktop" };

        /// <summary>
        /// Key: unique asset GUID; value: project-relative path on disk.
        /// </summary>
        public Dictionary<string, string> AssetRegistry { get; set; } = new();

        public RenderingSettingsDto Rendering { get; set; } = new();
        public EditorPreferencesDto Editor { get; set; } = new();
        public List<string> RegisteredScenes { get; set; } = new();
        public string StartupScene { get; set; } = "";

        /// <summary>
        /// Project-relative path of the project-level AudioMixer asset (e.g.
        /// "Content/Assets/Audio/Mixer.mixer"); empty means no mixer, and every
        /// scene keeps the implicit unity-gain Master bus. Referenced via
        /// AudioMixerSerializer (YAML), not the compiled content pipeline.
        /// </summary>
        public string AudioMixer { get; set; } = "";

        /// <summary>
        /// Opts the project into the software DSP mixing graph (48 kHz stereo,
        /// dedicated audio thread, bus graph) instead of the default hardware
        /// <c>SoundEffectInstance</c> playback path. False keeps every scene on
        /// the hardware backend unchanged; the software backend only activates
        /// when AudioSystem resolves this flag at session start.
        /// </summary>
        public bool AudioSoftwareMixing { get; set; }

        public ContentSettingsDto Content { get; set; } = new();

        public PhysicsSettingsDto Physics { get; set; } = new();

        public MultiplayerSettingsDto Multiplayer { get; set; } = new();

        internal void Normalize()
        {
            EngineVersion = string.IsNullOrWhiteSpace(EngineVersion) ? "1.0.0" : EngineVersion;
            ProjectName = string.IsNullOrWhiteSpace(ProjectName) ? "New Project" : ProjectName;
            LastUsedScene = string.IsNullOrWhiteSpace(LastUsedScene) ? "" : LastUsedScene;
            StartupScene = string.IsNullOrWhiteSpace(StartupScene) ? "" : StartupScene;

            TargetPlatforms ??= new List<string> { "Desktop" };
            AssetRegistry ??= new Dictionary<string, string>();
            Rendering ??= new RenderingSettingsDto();
            Rendering.GraphicsBackend = string.IsNullOrWhiteSpace(Rendering.GraphicsBackend)
                ? "DesktopGL"
                : Rendering.GraphicsBackend;
            if(Rendering.TargetWidth <= 0)
                Rendering.TargetWidth = 1280;
            if(Rendering.TargetHeight <= 0)
                Rendering.TargetHeight = 720;
            Editor ??= new EditorPreferencesDto();
            Editor.GizmoMode = string.IsNullOrWhiteSpace(Editor.GizmoMode) ? "Transform" : Editor.GizmoMode;
            Editor.PanelState ??= new Dictionary<string, string>();
            RegisteredScenes ??= new List<string>();
            AudioMixer = string.IsNullOrWhiteSpace(AudioMixer) ? "" : AudioMixer;
            Content ??= new ContentSettingsDto();
            Content.ContentRoot = string.IsNullOrWhiteSpace(Content.ContentRoot) ? "Content" : Content.ContentRoot;
            Content.AssetsRoot = string.IsNullOrWhiteSpace(Content.AssetsRoot) ? "Content/Assets" : Content.AssetsRoot;
            Content.ScriptSourceRoot = string.IsNullOrWhiteSpace(Content.ScriptSourceRoot)
                ? "Content/Assets/Scripts"
                : Content.ScriptSourceRoot;
            Content.ScriptOutputRoot = string.IsNullOrWhiteSpace(Content.ScriptOutputRoot)
                ? ""
                : Content.ScriptOutputRoot;
            Content.ScenesRoot = string.IsNullOrWhiteSpace(Content.ScenesRoot)
                ? "Content/Assets/Scenes"
                : Content.ScenesRoot;
            Content.DatabasesRoot = string.IsNullOrWhiteSpace(Content.DatabasesRoot)
                ? "Content/Assets/Databases"
                : Content.DatabasesRoot;
            Content.TargetPlatform = string.IsNullOrWhiteSpace(Content.TargetPlatform)
                ? "Desktop"
                : Content.TargetPlatform;
            Physics ??= new PhysicsSettingsDto();
            Physics.CategoryNames ??= new List<string?>();
            // Whitespace-only names mean "unnamed" and fall back to CatN; extra
            // entries beyond bit 31 are ignored by readers, so trim them here.
            for (var index = 0; index < Physics.CategoryNames.Count; index++)
            {
                Physics.CategoryNames[index] =
                    string.IsNullOrWhiteSpace(Physics.CategoryNames[index])
                        ? null
                        : Physics.CategoryNames[index]!.Trim();
            }

            if (Physics.CategoryNames.Count > 31)
                Physics.CategoryNames.RemoveRange(31, Physics.CategoryNames.Count - 31);

            Multiplayer ??= new MultiplayerSettingsDto();
            Multiplayer.DefaultAuthority =
                string.Equals(Multiplayer.DefaultAuthority, "PlayerOwner", StringComparison.OrdinalIgnoreCase)
                    ? "PlayerOwner"
                    : "Server";
            Multiplayer.JoinScene = string.IsNullOrWhiteSpace(Multiplayer.JoinScene) ? "" : Multiplayer.JoinScene.Trim();
            Multiplayer.PunchServerAddress =
                string.IsNullOrWhiteSpace(Multiplayer.PunchServerAddress)
                    ? ""
                    : Multiplayer.PunchServerAddress.Trim();
        }

        public static void CreateInitialManifest(string projectRootPath, string projectName, List<string> selectedPlatforms)
        {
            var platforms = selectedPlatforms ?? new List<string> { "Desktop" };
            var manifest = new ProjectManifest
            {
                ProjectName = projectName,
                TargetPlatforms = platforms,
                RegisteredScenes = new List<string> { "Content/Assets/Scenes/Main.scene" },
                StartupScene = "Main",
                Content = new ContentSettingsDto
                {
                    TargetPlatform = platforms.Count > 0 ? platforms[0] : "Desktop"
                }
            };

            ProjectManifestSerializer.Save(
                ProjectLayout.GetManifestPath(projectRootPath),
                manifest);
        }
    }
}
