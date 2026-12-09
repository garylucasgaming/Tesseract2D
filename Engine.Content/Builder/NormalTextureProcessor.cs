using Microsoft.Xna.Framework.Content.Pipeline.Processors;

namespace Engine.Content.Builder
{
    /// <summary>
    /// TextureProcessor with alpha premultiplication disabled, for normal-map
    /// imports (lighting plan decision 13): RGB channels keep the raw
    /// tangent-space directions the lighting shader unpacks directly, so
    /// semi-transparent normal maps survive the content pipeline intact and
    /// match the preview's raw-pixel loads (Texture2D.FromStream).
    /// </summary>
    public sealed class NormalTextureProcessor : TextureProcessor
    {
        public NormalTextureProcessor()
        {
            PremultiplyAlpha = false;
        }
    }
}
