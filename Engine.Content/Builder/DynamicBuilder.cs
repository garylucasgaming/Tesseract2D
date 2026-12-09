using Microsoft.Xna.Framework.Content.Pipeline;
using Microsoft.Xna.Framework.Content.Pipeline.Processors;
using MonoGame.Framework.Content.Pipeline.Builder;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Content.Builder
{
    public class DynamicBuilder : ContentBuilder
    {
        private string _targetAssetFolder;

        public void Initialize(string projectAssetFolder)
        {
            _targetAssetFolder = projectAssetFolder;
        }

        public ContentBuilderParams contentCollectionArgs = new ContentBuilderParams()
        {
            Mode = ContentBuilderMode.Builder,
            WorkingDirectory = $"{AppContext.BaseDirectory}../../../", // path to where your content folder can be located
            SourceDirectory = "Engine.Content/Assets", // Not actually needed as this is the default, but added for reference
            Platform = TargetPlatform.DesktopGL

        };

        public override IContentCollection GetContentCollection()
        {
            var content = new ContentCollection();
            // Use the dynamically injected path
            content.Include<WildcardRule>("*");
            //start by including everything
            content.Include<WildcardRule>("");
            content.Include<WildcardRule>("*.spritefont", file => Path.GetFileNameWithoutExtension(file));

            // Normal-map import handling (lighting plan decision 13): textures
            // whose path contains "normal" (lowercase) or that live under a
            // NormalMaps folder import WITHOUT alpha premultiplication — the
            // default TextureProcessor multiplies RGB by alpha, which corrupts
            // the raw tangent-space directions the lighting shader unpacks in
            // semi-transparent regions (and diverges from the preview, which
            // reads raw pixels via Texture2D.FromStream). Later rules override
            // the wildcard include above; a sprite texture must not carry
            // "normal" in its path or it loses premultiplication too.
            var normalProcessor = new NormalTextureProcessor();
            content.Include<WildcardRule>("*normal*.png", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normal*.jpg", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normal*.jpeg", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normal*.tga", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normal*.bmp", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normalmaps/*.png", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normalmaps/*.jpg", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normalmaps/*.jpeg", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normalmaps/*.tga", new TextureImporter(), normalProcessor);
            content.Include<WildcardRule>("*normalmaps/*.bmp", new TextureImporter(), normalProcessor);

            //exlcudes
            content.Exclude<WildcardRule>("*.git");
            content.Exclude<WildcardRule>("*.svn");

            //include copy
            content.IncludeCopy<WildcardRule>("*.yml");
            

            content.IncludeCopy<WildcardRule>("*.cs");

            //content.IncludeCopy<WildcardRule>("*.lua");

            content.IncludeCopy<WildcardRule>("*.scene");

            content.IncludeCopy<WildcardRule>("*.prefab");

            content.IncludeCopy<WildcardRule>("*.data");
            return content;
        }
    }
    
}
