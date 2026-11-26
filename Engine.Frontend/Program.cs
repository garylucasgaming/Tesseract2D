using Engine.Frontend.Shell;
using Engine.Frontend.Viewport;

namespace Engine.Frontend;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var options = ShellOptions.CreateDefault();
        var state = new ViewportRenderState();

        var coordinator = new ViewportWindowCoordinator(state);
        Thread? viewportThread = null;

        void StartViewport()
        {
            if (viewportThread is not null)
                return;

            viewportThread = new Thread(() =>
            {
                var game = new FrontendGame(state, coordinator, coordinator.SetViewportHandle);
                game.Run();
            })
            {
                IsBackground = true,
                Name = "T2D.Frontend.Viewport",
            };

            viewportThread.Start();
        }

        var shell = new PhotinoShell(
            options,
            coordinator,
            coordinator.SetShellHandle,
            StartViewport,
            state.RequestShutdown);

        try
        {
            shell.Run();
        }
        finally
        {
            state.RequestShutdown();
            viewportThread?.Join(TimeSpan.FromSeconds(2));
        }
    }
}
