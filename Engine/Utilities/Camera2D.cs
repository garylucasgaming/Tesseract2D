using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.Utilities
{
    public class Camera2D
    {

        public Vector2 Position { get; set; } = Vector2.Zero;
        public float Zoom { get; set; } = 1.0f;
        public float Rotation { get; set; } = 0.0f;

        /// <summary>
        /// Game-area background fill used by frame renderers while this camera is
        /// active (RGBA 0–1). Alpha composites over the black-cleared back buffer.
        /// </summary>
        public Vector4 BackgroundColor { get; set; } = new Vector4(0f, 0f, 0f, 1f);

        public float MinZoom { get; set; } = 0.1f;
        public float MaxZoom { get; set; } = 10.0f;

        /// <summary>
        /// Generates the View Matrix centering the camera on Position.
        /// </summary>
        public Matrix GetViewMatrix(Viewport viewport)
        {
            return Matrix.CreateTranslation(new Vector3(-Position, 0f)) *
                   Matrix.CreateRotationZ(Rotation) *
                   Matrix.CreateScale(new Vector3(Zoom, Zoom, 1f)) *
                   Matrix.CreateTranslation(new Vector3(viewport.Width * 0.5f, viewport.Height * 0.5f, 0f));
        }



        /// <summary>
        /// Converts Screen/Viewport coordinates (e.g. raw Mouse position) into World space coordinates.
        /// Screen coordinates are absolute device pixels, so the viewport origin
        /// (letterbox offset) is subtracted before the inverse view transform.
        /// </summary>
        public Vector2 ScreenToWorld(Vector2 screenPos, Viewport viewport)
        {
            var local = new Vector2(screenPos.X - viewport.X, screenPos.Y - viewport.Y);
            return Vector2.Transform(local, Matrix.Invert(GetViewMatrix(viewport)));
        }

        /// <summary>
        /// Converts World space coordinates into absolute Screen/Viewport coordinates,
        /// adding the viewport origin (letterbox offset) after the view transform.
        /// </summary>
        public Vector2 WorldToScreen(Vector2 worldPos, Viewport viewport)
        {
            var local = Vector2.Transform(worldPos, GetViewMatrix(viewport));
            return new Vector2(local.X + viewport.X, local.Y + viewport.Y);
        }
    }
}
