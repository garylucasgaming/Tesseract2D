using System;
using System.Collections.Generic;
using System.IO;
using Android.Content.Res;

namespace Engine.Android
{
    /// <summary>
    /// MVP project delivery (docs/buildtargetimplementation.md Phase 2): the test
    /// project — manifest (<c>Content/ProjectManifest.db</c>) plus built content
    /// (<c>Content/Bin/Content</c>) and any per-project gameplay DLL — is bundled
    /// into APK assets under <c>Assets/Project</c> and extracted once into app
    /// data. The extracted layout is the desktop file layout verbatim, so the
    /// shared bootstrap's <c>ProjectPaths</c>/<c>ProjectLayout</c> resolution works
    /// unchanged (sidesteps a stream-based IO refactor, per plan).
    /// <para>
    /// Extraction is idempotent: a version stamp in app data is compared against
    /// the code constant and the bundle re-extracts when it differs.
    /// </para>
    /// </summary>
    public sealed class AndroidProjectBundle
    {
        /// <summary>Bump when the bundled project under Assets/Project changes.</summary>
        public const string BundleVersion = "1";

        private const string AssetRoot = "Project";
        private const string ExtractFolderName = "T2DProject";
        private const string StampFileName = "bundle.stamp";

        private static AndroidProjectBundle? _instance;

        private readonly AssetManager _assets;
        private readonly string _filesDirectory;

        private AndroidProjectBundle(AssetManager assets, string filesDirectory)
        {
            _assets = assets;
            _filesDirectory = filesDirectory;
        }

        /// <summary>
        /// Activity1 hands over the environment in OnCreate, before the Game exists
        /// (the activity is the only place with an AssetManager).
        /// </summary>
        public static void SetEnvironment(AssetManager assets, string filesDirectory)
        {
            _instance = new AndroidProjectBundle(assets, filesDirectory);
        }

        public static AndroidProjectBundle Instance => _instance ?? throw new InvalidOperationException(
            "[AndroidProjectBundle] SetEnvironment must be called (Activity1.OnCreate) before extraction.");

        /// <summary>Extracted project root under app data, created on demand.</summary>
        public string Extract()
        {
            var projectRoot = Path.Combine(_filesDirectory, ExtractFolderName);
            var stampPath = Path.Combine(_filesDirectory, StampFileName);

            var stamp = File.Exists(stampPath) ? File.ReadAllText(stampPath) : null;
            if(stamp == BundleVersion && Directory.Exists(projectRoot))
            {
                return projectRoot;
            }

            if(Directory.Exists(projectRoot))
            {
                Directory.Delete(projectRoot, recursive: true);
            }

            CopyAssetDirectory(AssetRoot, projectRoot);
            File.WriteAllText(stampPath, BundleVersion);
            return projectRoot;
        }

        /// <summary>
        /// Recursively copies APK assets. AssetManager.List returns subdirectory
        /// names for directories and an empty array for files, and APK assets have
        /// no empty directories — a lost empty folder never matters here because the
        /// desktop layout's meaningful directories all ship with files.
        /// </summary>
        private void CopyAssetDirectory(string assetPath, string targetDirectory)
        {
            Directory.CreateDirectory(targetDirectory);

            foreach(var entry in _assets.List(assetPath) ?? Array.Empty<string>())
            {
                var childAssetPath = $"{assetPath}/{entry}";
                var childTargetPath = Path.Combine(targetDirectory, entry);

                var children = _assets.List(childAssetPath) ?? Array.Empty<string>();
                if(children.Length > 0)
                {
                    CopyAssetDirectory(childAssetPath, childTargetPath);
                    continue;
                }

                // Files and childless entries: probe by open — a childless directory
                // throws FileNotFoundException too, and there is nothing to copy.
                try
                {
                    using var input = _assets.Open(childAssetPath);
                    using var output = File.Create(childTargetPath);
                    input.CopyTo(output);
                }
                catch(FileNotFoundException)
                {
                    // Childless directory; nothing to extract.
                }
                catch(IOException ex) when(ex.InnerException is FileNotFoundException)
                {
                    // Childless directory; nothing to extract.
                }
            }
        }
    }
}
