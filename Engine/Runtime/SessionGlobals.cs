using Engine.Core.Serialization;
using Engine.Core.Utilities;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.IO;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Per-session input and view state. Hosts create one of these for a window
    /// or a headless test; scenes and systems read the instance they were given
    /// instead of a process-wide singleton.
    /// </summary>
    public sealed class SessionGlobals
    {
        private string? _inputMapProjectRoot;
        private bool? _lastPlayState;

        /// <summary>
        /// Compatibility session for callers that have not been given one yet.
        /// New hosts should construct and inject their own instance.
        /// </summary>
        public static SessionGlobals Current { get; set; } = new();

        public SessionGlobals(IEngineContext? context = null, IInputSource? inputSource = null)
        {
            Context = context ?? EngineContext.Current;
            InputSource = inputSource ?? new MonoGameInputSource();
            InputManager = new InputManager(InputSource);
            EditorCamera = new Camera2D();
            Viewport = new Viewport(0, 0, 1, 1);
        }

        public IEngineContext Context { get; }
        public IInputSource InputSource { get; }
        public InputManager InputManager { get; set; }
        public Camera2D EditorCamera { get; set; }
        public Viewport Viewport { get; set; }

        public void SetViewport(Viewport viewport)
        {
            Viewport = viewport;
        }

        public void UpdateInput()
        {
            EnsureActionMap();

            if(_lastPlayState != Context.PlayState)
            {
                InputManager.FlushActions();
                _lastPlayState = Context.PlayState;
            }

            InputManager.Update();
        }

        /// <summary>
        /// Loads <c>&lt;content&gt;/GameplayInput.inputactions</c> once per project root.
        /// A missing file means "no actions"; a malformed file logs once and disables
        /// gameplay actions for this session instead of breaking the frame loop.
        /// </summary>
        private void EnsureActionMap()
        {
            var root = Context.CurrentProjectRoot;
            if(string.Equals(_inputMapProjectRoot, root, StringComparison.Ordinal))
                return;

            _inputMapProjectRoot = root;
            if(string.IsNullOrWhiteSpace(root))
            {
                InputManager.SetActionMap(null);
                return;
            }

            var path = ProjectLayout.GetInputActionsPath(root, Context.CurrentProjectManifest);
            if(!File.Exists(path))
            {
                InputManager.SetActionMap(null);
                return;
            }

            try
            {
                InputManager.SetActionMap(GameplayInputActionMapSerializer.Load(path));
                Log.Info($"[Input] Loaded gameplay actions from {path}");
            }
            catch(Exception exception)
            {
                InputManager.SetActionMap(null);
                Log.Error($"[Input] Failed to load gameplay actions from {path}: {exception.Message}");
            }
        }
    }
}
