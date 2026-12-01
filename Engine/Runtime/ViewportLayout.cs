using Microsoft.Xna.Framework;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Pure letterbox math for a project's authored target resolution inside a host
    /// rectangle (the editor viewport window or the DesktopGL back buffer).
    /// Rendering stays viewport-relative: callers set the GPU viewport to the fit
    /// rectangle and pass it to <c>Camera2D</c>, whose screen conversions apply the
    /// origin offset.
    /// </summary>
    public static class ViewportLayout
    {
        /// <summary>
        /// Returns the largest centered rectangle with the target aspect that fits
        /// inside <paramref name="hostWidth"/> x <paramref name="hostHeight"/>.
        /// A non-positive target dimension means "no authored resolution": the full
        /// host rectangle is returned so hosts keep today's free-aspect behavior.
        /// The result never exceeds the host bounds.
        /// </summary>
        public static Rectangle Fit(int hostWidth, int hostHeight, int targetWidth, int targetHeight)
        {
            var host = new Rectangle(0, 0, Math.Max(0, hostWidth), Math.Max(0, hostHeight));
            if(targetWidth <= 0 || targetHeight <= 0 || host.Width <= 0 || host.Height <= 0)
                return host;

            var scale = Math.Min(
                host.Width / (float)targetWidth,
                host.Height / (float)targetHeight);

            var width = Math.Min(host.Width, (int)MathF.Round(targetWidth * scale));
            var height = Math.Min(host.Height, (int)MathF.Round(targetHeight * scale));

            return new Rectangle(
                (host.Width - width) / 2,
                (host.Height - height) / 2,
                width,
                height);
        }

        /// <summary>
        /// Reads the authored target resolution from a manifest. Missing rendering
        /// settings yield zeros so hosts fall back to the full host rectangle.
        /// </summary>
        public static (int TargetWidth, int TargetHeight) GetTargetResolution(
            Serialization.ProjectManifest? manifest)
        {
            var rendering = manifest?.Rendering;
            if(rendering is null)
                return (0, 0);

            return (rendering.TargetWidth, rendering.TargetHeight);
        }
    }
}
