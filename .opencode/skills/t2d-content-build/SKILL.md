---
name: Tesseract2D content and build
description: Use when building projects, adding content/assets, touching MonoGame .mgcb, MockGame, or platform targets in Tesseract2D
---

# Tesseract2D content and build

Read `docs/09-build-and-content.md` only if you need specific build or content-pipeline details not covered below.

## Build & target rules

- .NET 8 SDK (`global.json`) is used for main projects. The WinForms editor was removed 2026-12-11 (BF32); the editor is the Photino/React host (`Engine.Frontend` + `Editor.Backend`).
- DesktopGL is the only Alpha target. Build individual `.csproj` files—do not run `dotnet build Tesseract2D.sln` on Windows if .NET 9 iOS/Android workloads are absent.
- `Engine.Web` and `Engine.Multiplatform` are isolated KNI/nkast experiments with no `Engine.Core` reference.

## Content pipeline & `MockGame`

- **Dev-branch content pipeline is authoritative:** It auto-registers new files into `.mgcb` and hot-reloads assets. Do not "repair" checked-in `.mgcb` files unless explicitly asked.
- **`MockGame` is a sentinel:** It satisfies the external content builder (`MonoGame.Forms` cannot substitute for it). Never delete `MockGame` or wire gameplay into it.
- **Path checks:** `Engine.Content` builds content at editor startup (`Editor/Form1.cs:388-420`); verify resolved paths before changing asset-loading logic.
