# Engine.Frontend

**Status:** `Experimental` foundation spike for the new editor host. It is intentionally isolated from `Engine.Core`, `Engine.Content`, and the frozen WinForms editor.

This project launches two coordinated native windows:

1. A Photino webview shell with the themed header bar, mock hierarchy/inspector/console/meter panels, and a reserved center viewport slot.
2. A native MonoGame DesktopGL window that draws a placeholder scene grid and gizmos.

The MonoGame window's client area is measured and placed over the webview's center slot, follows the shell when it moves or resizes, hides when the shell is minimized, and closes with the shell. Ownership and placement interop is Windows-only and lives in this project; nothing is added to `Engine/`.

## Run

```powershell
dotnet run --project Engine.Frontend/Engine.Frontend.csproj
```

The self-contained webview HTML is checked in at `Engine.Frontend/wwwroot/index.html`, so running the host does **not** require Node or npm. Windows/WebView2 must be available, as with the Photino shell.

## Build and test

```powershell
dotnet build Engine.Frontend/Engine.Frontend.csproj
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj
powershell -NoProfile -ExecutionPolicy Bypass -File scripts/build.ps1
```

`scripts/build.ps1` builds `Engine.Frontend` and runs `Engine.Frontend.Tests` alongside the maintained DesktopGL targets.

## Theme

`theme/theme.json` is the single source for the synthwave/vaporwave palette. Generate both outputs with:

```powershell
node Engine.Frontend/tools/generate-theme.mjs
```

That writes:

- `frontend/src/generated/theme.css` — CSS custom properties for the webview.
- `theme/EditorTheme.cs` — MonoGame `Color` constants and layout values for the native viewport.

Regenerate the checked-in webview bundle after changing the theme or React shell:

```powershell
cd Engine.Frontend/frontend
npm install
npm run build
```

The Vite build is inlined into `Engine.Frontend/wwwroot/index.html` so Photino can load it from disk without a local server.

## Layout

| Path | Role |
|---|---|
| `Program.cs` | Starts the Photino shell and the dedicated MonoGame viewport thread. |
| `Shell/PhotinoShell.cs` | Configures the webview and routes resize/move/web messages. |
| `Shell/ViewportSlotMessage.cs` | Parses the center-slot rectangle reported by React. |
| `Shell/ViewportPlacement.cs` | Converts webview-relative slot offsets to screen coordinates using the shell's client origin, not its outer window location. |
| `Viewport/FrontendGame.cs` | The engine-agnostic placeholder MonoGame scene view. |
| `Viewport/ViewportWindowCoordinator.cs` | Hands shell occlusion/placement requests to the viewport thread and sets Win32 ownership. |
| `Viewport/ViewportRenderState.cs` | Thread-safe handle and shutdown handoff. |
| `Interop/Win32Window.cs` | Win32 owner/show/hide calls and client-rectangle placement. |
| `Interop/SdlWindow.cs` | Resolves MonoGame's SDL window to a Win32 HWND and sizes/borders it. |
| `frontend/` | React/Vite mock shell source. |
| `wwwroot/index.html` | Built, self-contained webview content. |

## Non-goals for this spike

- No engine scene loading or rendering.
- No commands, dirty state, transactions, or tool registry.
- No engine→editor coupling.
- No WinForms changes.
- No `MockGame` changes.
- No floating tool windows or real docking.
- No GISM, 3D, networking, Lua, or mobile targets.
