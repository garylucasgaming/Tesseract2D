using Engine_Web.Runtime;
using Microsoft.JSInterop;
using Microsoft.Xna.Framework;
using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace Engine_Web.Pages
{
    public partial class Index
    {
        private WebGame? _game;
        private bool _booting;

        protected override void OnAfterRender(bool firstRender)
        {
            base.OnAfterRender(firstRender);

            if(firstRender)
            {
                JsRuntime.InvokeAsync<object>("initRenderJS", DotNetObjectReference.Create(this));
            }
        }

        [JSInvokable]
        public void TickDotNet()
        {
            // Boot once: fetch the bundled project over HTTP, then start the game.
            // Frames before the boot completes are dropped; the browser rAF loop
            // keeps calling until _game is live.
            if(_game == null)
            {
                if(!_booting)
                {
                    _booting = true;
                    _ = BootAsync();
                }
                return;
            }

            // run gameloop
            _game.Tick();
        }

        private async Task BootAsync()
        {
            try
            {
                var store = await WebProjectStore.TryLoadAsync(Http, "project");
                _game = new WebGame(store);
                _game.Run();
            }
            catch(Exception ex)
            {
                Console.Error.WriteLine($"[Web] Boot failed: {ex}");
            }
        }
    }
}
