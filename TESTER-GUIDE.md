# Tesseract2D — Beta v1 Tester Guide

Welcome! This is a beta test of **Tesseract2D**, a 2D game engine with an editor. This guide gets you from download to your first packaged game, and tells you what's known to be broken so you don't chase ghosts.

## 1. What this is (and isn't)

Tesseract2D is a complete vertical slice of a 2D game engine: you create a project in the editor, build scenes with entities/sprites/tilemaps, write gameplay C# scripts, simulate physics, play it in-editor, and package a standalone Windows build with one click.

It is deliberately unfinished: Windows + DesktopGL only, and some subsystems are partial. The point of this beta is feedback on the core spine — does the editor work, is the flow understandable, what feels broken or confusing?

## 2. Requirements

- **Windows 10 or 11, 64-bit.**
- Nothing else — the installer bundles the **.NET 8 SDK** and installs it automatically (skipped if you already have it).

## 3. Installing

1. Download `Tesseract2D-Editor-0.1.0-beta.1-Setup.exe` from the release page.
2. Run it. **Windows will show a UAC admin prompt — accept it.** This is expected: the .NET 8 SDK must be installed machine-wide for the editor to compile your game scripts.
3. If you don't already have .NET 8, you'll see a visible ".NET 8 SDK" progress window during setup — that's the official Microsoft installer doing its thing.
4. The editor installs to `C:\Program Files\Tesseract2D` with Start-menu and desktop shortcuts.

To uninstall, use Windows "Apps & features" (the .NET SDK itself is not removed — that's intentional, it's a shared system component).

## 4. First run

1. Launch **Tesseract2D Editor**.
2. Create a new project (pick a folder on your machine — documents/dev folder, anywhere you like).
3. The project ships with an empty `Main` scene. Add entities, import sprites, write scripts, press Play in the editor.

For the deeper authoring walkthrough, see the authoring guide in the repo: https://github.com/garylucasgaming/Tesseract2D/blob/master/docs/06-authoring-guide.md

## 5. Packaging your game

When you're happy with a scene, press **Build** in the editor (target: `desktopgl`). This:

- builds all your content,
- compiles your gameplay scripts,
- publishes a standalone folder under `<yourproject>/Build/desktopgl/` with a `<YourProject>.Desktop.exe`.

You can zip that folder and run it on any Windows machine with .NET 8 installed — no editor needed.

## 6. Known issues (don't report these)

- **Lighting bug:** a scene *with light components* can render **black** in a *packaged* (Build-folder) play run, even though it looks fine in the editor. Scenes without lights are unaffected. This is the top known bug right now.
- **Windows only.** Web/Multiplatform/iOS/Android targets exist as experiments but are not part of this beta.
- Some engine areas are placeholders (notably gameplay-layer subsystems). If a feature seems missing, it may simply not exist yet — that's still useful feedback ("I expected X"), just know it's likely by design at this stage.

## 7. How to give feedback

Open an issue at https://github.com/garylucasgaming/Tesseract2D/issues — or, if you'd rather not use GitHub, write up your notes and send them over.

Please include:

1. **What you did** (steps, or "opened project X, added sprite, pressed Play").
2. **What you expected vs. what happened.**
3. A screenshot or screen recording if it's visual.
4. Anything in the editor log that looks like an error (red text in the output/log window).

Crashes and "this feels confusing" reports are both equally valuable. Thank you for testing!

---
*Tesseract2D Editor 0.1.0-beta.1 — guide version 1, December 2026.*
