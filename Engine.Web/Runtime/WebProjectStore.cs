using Engine.Core.Runtime;
using Engine.Core.Serialization;
using Engine.Core.Utilities;
using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Threading.Tasks;

namespace Engine_Web.Runtime
{
    /// <summary>
    /// KNI web spike (Phase 3): the wasm host has no file system, so the bundled
    /// test project is served statically from wwwroot and fetched over HTTP into
    /// memory. A bundle is a real project layout rooted at
    /// <c>wwwroot/{bundleRoot}</c>:
    /// <list type="bullet">
    /// <item><c>{bundleRoot}/Content/ProjectManifest.db</c> — the project manifest.</item>
    /// <item><c>{bundleRoot}/&lt;registered scene relative path&gt;</c> — scene YAML,
    /// e.g. <c>{bundleRoot}/Content/Assets/Scenes/Main.scene</c>.</item>
    /// </list>
    /// Scene text is fed to <see cref="SceneSerializer"/> through the KNI virtual
    /// scene reader, so <c>GameHost.LoadScene</c> works path-identically to disk
    /// hosts. Content XNBs are NOT fetched here — the ContentManager loads them
    /// lazily from <c>wwwroot/content</c> via KNI's TitleContainer (HTTP).
    /// </summary>
    public sealed class WebProjectStore
    {
        private readonly Dictionary<string, string> _sceneText =
            new(StringComparer.OrdinalIgnoreCase);

        public ProjectManifest? Manifest { get; }
        public string? ProjectName { get; }
        /// <summary>The scene path (as passed to GameHost.LoadScene) to start on; null = manifest-less run.</summary>
        public string? StartupScenePath { get; }

        public WebProjectStore(ProjectManifest? manifest, string? projectName, string? startupScenePath)
        {
            Manifest = manifest;
            ProjectName = projectName;
            StartupScenePath = startupScenePath;
        }

        /// <summary>
        /// Fetches the bundled project. Returns a manifest-less store (engine boots
        /// on the fallback empty scene) when the bundle is absent or broken, so a
        /// bare wwwroot still boots.
        /// </summary>
        public static async Task<WebProjectStore> TryLoadAsync(HttpClient http, string bundleRoot)
        {
            bundleRoot = bundleRoot.TrimEnd('/');
            var manifestUrl = $"{bundleRoot}/Content/ProjectManifest.db";

            string json;
            try
            {
                json = await http.GetStringAsync(manifestUrl);
            }
            catch(Exception ex)
            {
                Log.Warning($"[Web] No bundled project manifest at '{manifestUrl}' ({ex.Message}); running manifest-less.");
                return new WebProjectStore(null, null, null);
            }

            ProjectManifest manifest;
            try
            {
                manifest = ProjectManifestSerializer.LoadFromText(json, manifestUrl);
            }
            catch(Exception ex)
            {
                Log.Warning($"[Web] Bundled manifest '{manifestUrl}' is invalid: {ex.Message}; running manifest-less.");
                return new WebProjectStore(null, null, null);
            }

            var store = new WebProjectStore(manifest, manifest.ProjectName, null);
            store.InstallVirtualSceneReader();

            string? startup = null;
            foreach(var scenePath in manifest.RegisteredScenes)
            {
                var url = $"{bundleRoot}/{scenePath.Replace('\\', '/')}";
                try
                {
                    store._sceneText[scenePath] = await http.GetStringAsync(url);
                    Log.Info($"[Web] Bundled scene fetched: {url}");
                }
                catch(Exception ex)
                {
                    Log.Warning($"[Web] Bundled scene '{url}' could not be fetched: {ex.Message}");
                    continue;
                }

                var sceneName = System.IO.Path.GetFileNameWithoutExtension(scenePath.Replace('\\', '/'));
                if(startup is null ||
                   sceneName.Equals(manifest.StartupScene, StringComparison.OrdinalIgnoreCase))
                {
                    startup = scenePath;
                }
            }

            if(startup is null)
            {
                Log.Warning("[Web] No bundled scene could be fetched; running on the fallback empty scene.");
            }

            return new WebProjectStore(manifest, manifest.ProjectName, startup);
        }

        /// <summary>
        /// Wires the KNI-only virtual scene reader so SceneSerializer (and
        /// therefore GameHost.LoadScene) resolves the registered scene paths from
        /// fetched text instead of the file system.
        /// </summary>
        private void InstallVirtualSceneReader()
        {
            SceneSerializer.SetVirtualSceneReader(path =>
                _sceneText.TryGetValue(path, out var text) ? new System.IO.StringReader(text) : null);
        }
    }
}
