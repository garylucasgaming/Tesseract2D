using Microsoft.Xna.Framework.Content.Pipeline;
using Microsoft.Xna.Framework.Content.Pipeline.Processors;
using Engine.Core.Runtime;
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

            // TrueType fonts: MonoGame's FontImporter defaults UseKerning=false,
            // which makes FontDescriptionProcessor write each glyph's advance as
            // its *ink bounds* width (kerning = (0, subrect.Width, 0)) instead of
            // the font's horizontal advance. Side bearings and whitespace advances
            // are lost, so glyphs touch/overlap and spaces collapse ("ARENA
            // SHOOTER" fuses to "ARENASHOOTER"; Kenney Future 'A' advances 10px
            // instead of 13px and ' ' 1px instead of 4px at the default 12pt).
            // UseKerning=true emits the TrueType ABC widths (A + B + C equals the
            // real XAdvance), restoring natural letter/word spacing.
            content.Include<WildcardRule>("*.ttf", new FontImporter { UseKerning = true }, new FontDescriptionProcessor());
            content.Include<WildcardRule>("*.otf", new FontImporter { UseKerning = true }, new FontDescriptionProcessor());

            //exlcudes
            content.Exclude<WildcardRule>("*.git");
            content.Exclude<WildcardRule>("*.svn");

            //include copy
            // Raw data-asset copies (BF20) come from the central engine-side list
            // (RawAssetExtensions): the runtime loads these by folder-scan or
            // direct file reads, so a built game needs them verbatim in its
            // content root. Raw copy only — never compiled to XNB. New
            // extensions are added once, in Engine/Runtime/RawAssetExtensions.cs.
            foreach (var pattern in RawAssetExtensions.GetIncludeCopyPatterns())
            {
                content.IncludeCopy<WildcardRule>(pattern);
            }

            content.IncludeCopy<WildcardRule>("*.cs");

            //content.IncludeCopy<WildcardRule>("*.lua");

            return content;
        }
    }
    
}
