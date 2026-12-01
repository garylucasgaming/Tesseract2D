# React Tool UX Track 3 — Entity Icons Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add persistent editor-only entity icons to the React Hierarchy using authored SVG shapes, a color picker, and validated project-local custom images.

**Architecture:** A new `EntityIconService` in `Editor.Backend/Settings` owns assignment normalization, settings persistence, and image-file validation. Two DTO commands expose the scene-wide icon map and full-replacement writes over the existing command bridge; React reads the map once per scene and renders icons per row. No engine type or scene DTO changes cross the boundary.

**Tech Stack:** .NET 8, C#, xUnit, React/Vite, Photino host, MonoGame DesktopGL, YamlDotNet-backed editor user settings.

**Spec:** `docs/superpowers/specs/2026-11-28-react-tool-ux-track3-icons-design.md`

## Global Constraints

- DesktopGL, Alpha v1, 2D only.
- Base HEAD is `6ba8da0702bb4733784483ae5142592486ac34be`; do not commit, stage, push, pull, merge, reset, clean, or open a PR.
- Rebuild frontend only with `npm.cmd run build`; never hand-edit `Engine.Frontend/wwwroot/index.html`.
- Full verification is `powershell -ExecutionPolicy Bypass -File scripts/build.ps1` and `git -c core.safecrlf=false diff --check`.
- TDD for each implementation task: write the failing test, observe RED, implement minimally, observe GREEN.
- No `Engine.Core`/`Engine/` behavior change, new engine→editor coupling, WinForms edit, GISM, `MockGame`, `.mgcb`, `BuildContent.targets`, content output-path change, 3D, networking, Lua, Vulkan, or new localization feature.
- No JS DOM runner exists; React behavior is proven by C# source-contract tests against source and the generated bundle.
- Custom images are top-level files in `<projectRoot>/Editor/Icons`, allowed extensions `.png`, `.jpg`, `.jpeg`, `.gif`, `.webp`, magic-byte checked, max 256 KiB, returned as a validated data URL.
- Icon metadata stays in editor user settings; schema version remains 2; no engine manifest or scene serialization change.

## Review Focus

- **Escaping image path or symlink escape** must be rejected: `EntityIconCommandsTests.EntityIconSetRejectsEscapingImagePath`.
- **Non-image content or oversized file** must be rejected before a data URL is produced: `EntityIconCommandsTests.EntityIconSetRejectsNonImageAndOversizeFiles`.
- **Stale or deleted custom image** must fall back to a default icon without mutating settings: `EntityIconServiceTests.GetAsyncKeepsStaleAssignmentAndReturnsIssue`.
- **Full-replacement semantics** must not leave an old custom image attached when a shape/color is chosen: `EntityIconServiceTests.SetAsyncFullReplacementClearsImage`.
- **Stale React responses** must not overwrite a newer scene's icons: `EntityIconBundleTests.HierarchySourceReadsSceneWideIconMapWithRequestToken`.

---

## File Structure

- `Editor.Backend/Settings/EntityIconDto.cs` (create): stored assignment, icon view, and scene-wide catalog records.
- `Editor.Backend/Settings/UserSettingsDto.cs` (modify): add optional `EntityIconsByScene` nested map.
- `Editor.Backend/Settings/UserSettingsService.cs` (modify): normalize icon-map syntax on load/save.
- `Editor.Backend/Settings/EntityIconService.cs` (create): key normalization, image validation/data URLs, settings read/write.
- `Editor.Backend/Settings/EntityIconCommands.cs` (create): register `entity.icon.get`/`entity.icon.set`.
- `Editor.Backend/Scenes/EditorSceneSession.cs` (modify): expose `ActiveScenePath`.
- `Engine.Frontend/Host/EditorBackendHost.cs` (modify): register icon commands and instantiate the service.
- `Engine.Frontend/tools/builtins/hierarchy/tool.json` and `README.md` (modify): declare the two commands and `SettingsChanged`.
- `Engine.Frontend/frontend/src/components/HierarchyTool.jsx` (modify): authored SVG icon helper, scene-wide icon map, compact selected-entity picker.
- `Engine.Frontend/frontend/src/styles.css` (modify): scoped icon picker styles.
- `Engine.Frontend/wwwroot/index.html` (regenerate via `npm.cmd run build` only).
- `Editor.Backend.Tests/UserSettingsTests.cs` (modify): icon-map normalization and round-trip.
- `Editor.Backend.Tests/EntityIconServiceTests.cs` (create): service persistence and validation.
- `Editor.Backend.Tests/EntityIconCommandsTests.cs` (create): command contract, DTO shape, no scene mutation.
- `Engine.Frontend.Tests/EditorBackendHostTests.cs` (modify): 57 registered ids.
- `Engine.Frontend.Tests/EntityIconBundleTests.cs` (create): shipped hierarchy source/bundle contracts.
- `docs/14-alpha-todo.md`, `docs/08-react-editor-boundary.md`, `Engine.Frontend/README.md` (modify): current status and counts.
- `.superpowers/sdd/2026-11-28-react-tool-ux-track3-icons/progress.md` (create via ledger): authoritative progress/rulings.

---

### Task 1: Settings persistence and image validation service

**Files:**
- Create: `Editor.Backend/Settings/EntityIconDto.cs`
- Create: `Editor.Backend/Settings/EntityIconService.cs`
- Modify: `Editor.Backend/Settings/UserSettingsDto.cs`
- Modify: `Editor.Backend/Settings/UserSettingsService.cs`
- Test: `Editor.Backend.Tests/UserSettingsTests.cs`
- Test: `Editor.Backend.Tests/EntityIconServiceTests.cs`

**Interfaces:**
- Consumes: `UserSettingsService.LoadAsync()`, `SaveAsync(UserSettingsDto)`.
- Produces: `EntityIconAssignmentDto(string Shape, string? Color, string? ImageRelativePath)`, `EntityIconViewDto(string Shape, string? Color, string? ImageRelativePath, string? ImageDataUrl, string? ImageIssue)`, `EntityIconCatalogDto(string ScenePath, IReadOnlyDictionary<string, EntityIconViewDto> Icons, IReadOnlyList<string> Images)`, `EntityIconSetRequest(string? Shape, string? Color, string? ImageRelativePath)`, and `EntityIconService(UserSettingsService settings)` with `Task<EntityIconCatalogDto> GetAsync(string projectRoot, string scenePath, IEnumerable<string> entityIds, string? entityId = null)` and `Task<EntityIconViewDto> SetAsync(string projectRoot, string scenePath, string entityId, EntityIconSetRequest request)`.

- [x] **Step 1: Write the failing service tests**

Add tests with a temp settings path and temp project root. `CreateService` returns a new `EntityIconService(new UserSettingsService(tempSettingsPath))`; `PngBytes()` returns bytes beginning with the PNG signature.

```csharp
[Fact]
public async Task GetAsyncReturnsDefaultIconCatalogAndListsTopLevelImages()
{
    var service = CreateService(out var projectRoot, out var scenePath);
    Directory.CreateDirectory(Path.Combine(projectRoot, "Editor", "Icons"));
    File.WriteAllBytes(Path.Combine(projectRoot, "Editor", "Icons", "hero.png"), PngBytes());
    Directory.CreateDirectory(Path.Combine(projectRoot, "Editor", "Icons", "nested"));
    File.WriteAllBytes(Path.Combine(projectRoot, "Editor", "Icons", "nested", "ignored.png"), PngBytes());

    var result = await service.GetAsync(projectRoot, scenePath, new[] { "e1" });

    Assert.Equal(scenePath, result.ScenePath);
    Assert.Equal("default", result.Icons["e1"].Shape);
    Assert.Null(result.Icons["e1"].ImageDataUrl);
    Assert.Equal(new[] { "hero.png" }, result.Images);
}

[Fact]
public async Task SetAsyncFullReplacementClearsImage()
{
    var service = CreateService(out var projectRoot, out var scenePath);
    File.WriteAllBytes(Path.Combine(projectRoot, "Editor", "Icons", "hero.png"), PngBytes());
    await service.SetAsync(projectRoot, scenePath, "e1", new EntityIconSetRequest("default", null, "hero.png"));

    var result = await service.SetAsync(projectRoot, scenePath, "e1", new EntityIconSetRequest("circle", "#24e6ff", null));

    Assert.Equal("circle", result.Shape);
    Assert.Equal("#24e6ff", result.Color);
    Assert.Null(result.ImageRelativePath);
    Assert.Null(result.ImageDataUrl);
}

[Fact]
public async Task GetAsyncKeepsStaleAssignmentAndReturnsIssue()
{
    var service = CreateService(out var projectRoot, out var scenePath);
    await service.SetAsync(projectRoot, scenePath, "e1", new EntityIconSetRequest("default", null, "missing.png"));

    var result = await service.GetAsync(projectRoot, scenePath, new[] { "e1" });

    Assert.Equal("missing.png", result.Icons["e1"].ImageRelativePath);
    Assert.Equal("missing", result.Icons["e1"].ImageIssue);
    Assert.Equal("default", result.Icons["e1"].Shape);
}
```

Add `UserSettingsTests.UserSettingsNormalizeDropsInvalidEntityIcons` asserting a crafted `settings.save` payload with shape `"bogus"`, color `"red"`, and path `"../evil.png"` normalizes to no icon entry while valid `#24e6ff` and `"hero.png"` survive.

- [x] **Step 2: Run tests to verify they fail**

Run:

```bash
dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~EntityIconServiceTests
dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~UserSettingsTests
```

Expected: FAIL because the DTO/service and normalization do not exist.

- [x] **Step 3: Implement the DTOs, normalization, and service**

Define the records and service signatures from Interfaces. Normalize shape to one of `default`, `circle`, `square`, `rhombus`, `triangle`; color must match `#` plus six hex digits; image path must be a non-rooted single file name with an allowed extension. Store assignments in `UserSettingsDto.EntityIconsByScene` keyed by scene path with `/` separators and then entity ID. `SetAsync` fully replaces the assignment and rejects missing/invalid image files before saving. `GetAsync` never saves, filters to supplied entity IDs, and returns `imageIssue = "missing"` or `"invalid"` for stale images without changing stored data. Magic-byte validation covers PNG, JPEG, GIF, and WebP; cap at 256 KiB; produce `data:<mime>;base64,<bytes>`.

- [x] **Step 4: Run tests to verify they pass**

Run the two commands from Step 2.

Expected: PASS, including `UserSettingsTests`.

- [x] **Step 5: Record Task 1 in the ledger without committing**

Create `.superpowers/sdd/2026-11-28-react-tool-ux-track3-icons/progress.md` with the task ruling and run:

```bash
bash "D:/GameDevelopment/Tesseract2D/.opencode/skills/superpowers/executing-plans/scripts/task-done" "docs/superpowers/plans/2026-11-28-react-tool-ux-track3-icons.md" 1 6ba8da0702bb4733784483ae5142592486ac34be -- dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~EntityIconServiceTests
```

Expected: ledger line appended; no commit created.

---

### Task 2: Backend commands, host wiring, and hierarchy manifest

**Files:**
- Create: `Editor.Backend/Settings/EntityIconCommands.cs`
- Modify: `Editor.Backend/Scenes/EditorSceneSession.cs`
- Modify: `Engine.Frontend/Host/EditorBackendHost.cs`
- Modify: `Engine.Frontend/tools/builtins/hierarchy/tool.json`
- Modify: `Engine.Frontend/tools/builtins/hierarchy/README.md`
- Test: `Editor.Backend.Tests/EntityIconCommandsTests.cs`
- Test: `Engine.Frontend.Tests/EditorBackendHostTests.cs`

**Interfaces:**
- Consumes: `EntityIconService` and DTOs from Task 1; `EditorSceneSession.GetHierarchy()`, `TryGetEntity`, `RequireProjectRootPath()`, and new `ActiveScenePath`.
- Produces: command ids `entity.icon.get` and `entity.icon.set`; `SettingsChanged` emission from `set`; 57 total registered ids.

- [x] **Step 1: Write the failing command and host tests**

`CreateHostWithProject` uses `EditorBackendHost(tempSettingsPath)` then `project.open`, `scene.activate`, and `entity.add` to produce one active entity in a temp project.

```csharp
[Fact]
public async Task EntityIconGetReturnsSceneWideMap()
{
    var fixture = CreateHostWithProject(out var entityId);
    var result = await fixture.Host.Dispatcher.DispatchAsync(
        new CommandRequest(
            "entity.icon.get",
            JsonSerializer.SerializeToElement(new { })));
    var dto = result.Output.Deserialize<EntityIconCatalogDto>()!;

    Assert.True(dto.Icons.ContainsKey(entityId));
    Assert.Equal("default", dto.Icons[entityId].Shape);
}

[Fact]
public async Task EntityIconSetWritesSettingsWithoutSceneMutation()
{
    var fixture = CreateHostWithProject(out var entityId);
    var dirtyBefore = fixture.Host.Dirty.IsDirty;

    await fixture.Host.Dispatcher.DispatchAsync(
        new CommandRequest(
            "entity.icon.set",
            JsonSerializer.SerializeToElement(new { entityId, shape = "square", color = "#58e6a0" })));

    Assert.Equal(dirtyBefore, fixture.Host.Dirty.IsDirty);
    Assert.False(fixture.Host.Undo.CanUndo);
}
```

Add `EntityIconCommandsTests.EntityIconSetRejectsUnknownEntity`, `EntityIconSetRejectsEscapingImagePath`, and `EntityIconSetRejectsNonImageAndOversizeFiles`. In `EditorBackendHostTests.HostRegistersEveryRequiredCommand`, add both ids and change the assertion to 57 total ids.

- [x] **Step 2: Run tests to verify they fail**

Run:

```bash
dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj -c Debug --filter FullyQualifiedName~EntityIconCommandsTests
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~EditorBackendHostTests
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~BuiltInToolManifestTests
```

Expected: FAIL for unknown commands, missing `ActiveScenePath`, stale expected list, and manifest/README mismatch.

- [x] **Step 3: Implement commands and wiring**

Add `public string? ActiveScenePath => _activeScenePath;` to `EditorSceneSession`. Implement `EntityIconCommands.Register(CommandCatalog catalog, EntityIconService icons, EditorSceneSession session)` with DTO-only JSON input/output: `get` is read-only and passes `GetHierarchy().Entities` ids; `set` requires an existing entity via `TryGetEntity`, calls `SetAsync`, emits `SettingsChanged`, and declares `Undoable=false`/`MutatesScene=false`. Register it in `EditorBackendHost` after `SettingsCommands.Register`, sharing the same `UserSettingsService`. Add both ids and `SettingsChanged` to the Hierarchy manifest and README.

- [x] **Step 4: Run tests to verify they pass**

Run the three commands from Step 2.

Expected: PASS.

- [x] **Step 5: Record Task 2 in the ledger without committing**

Append the task ruling and run `task-done` for plan task `2` with the `EntityIconCommandsTests` command above. Expected: ledger appended; no commit created.

---

### Task 3: React hierarchy icons and picker

**Files:**
- Modify: `Engine.Frontend/frontend/src/components/HierarchyTool.jsx`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Regenerate: `Engine.Frontend/wwwroot/index.html` via `npm.cmd run build`
- Test: `Engine.Frontend.Tests/EntityIconBundleTests.cs`

**Interfaces:**
- Consumes: `entity.icon.get` output `{ scenePath, icons, images }` and `entity.icon.set` output `EntityIconViewDto`.
- Produces: `.hierarchy-icon-picker`, `entityIcon(entityId, icon)`, scene-wide `icons` state, and scoped CSS in source plus generated bundle.

- [x] **Step 1: Write the failing bundle tests**

```csharp
[Fact]
public void HierarchySourceUsesAuthoredEntityIcons()
{
    var source = ReadHierarchySource();

    Assert.Contains("function entityIcon(", source, StringComparison.Ordinal);
    foreach (var shape in new[] { "circle", "square", "rhombus", "triangle" })
        Assert.Contains(shape, source, StringComparison.Ordinal);
    Assert.Contains("aria-label=\"Icon shape\"", source, StringComparison.Ordinal);
    Assert.Contains("type=\"color\"", source, StringComparison.Ordinal);
    Assert.Contains("entity.icon.get", source, StringComparison.Ordinal);
    Assert.Contains("entity.icon.set", source, StringComparison.Ordinal);
    Assert.DoesNotContain("◆", source, StringComparison.Ordinal);
}

[Fact]
public void HierarchySourceReadsSceneWideIconMapWithRequestToken()
{
    var source = ReadHierarchySource();

    Assert.Contains("iconRequestRef", source, StringComparison.Ordinal);
    Assert.Contains("dto.icons", source, StringComparison.Ordinal);
    Assert.Contains("dto.images", source, StringComparison.Ordinal);
}

[Fact]
public void ShippedBundleContainsEntityIconControls()
{
    var bundle = ReadGeneratedBundle();

    Assert.Contains(".hierarchy-icon-picker", bundle, StringComparison.Ordinal);
    Assert.Contains("Use default icon", bundle, StringComparison.Ordinal);
    Assert.Contains("Editor/Icons", bundle, StringComparison.Ordinal);
}
```

- [x] **Step 2: Run tests to verify they fail**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~EntityIconBundleTests`

Expected: FAIL because the source and bundle have no icon picker.

- [x] **Step 3: Implement the React icon map and picker**

Add `entityIcon(entityId, icon)` returning inline SVG for default/shape icons (default renders a rhombus) or `<img src={validatedDataUrl}>` for custom images. Add `icons`/`images` state plus `iconRequestRef`; call `entity.icon.get` on mount and scene change, filter stale tokens, and update the map from `dto.icons`. Replace the hierarchy row `◆` span with `entityIcon`. Add a selected-row icon button that toggles `.hierarchy-icon-picker` with shape buttons, `aria-label="Icon shape"`, `type="color"`, an image `<select>` populated from `images`, and "Use default icon"; writes use full-replacement `entity.icon.set` input. Add scoped CSS under `.hierarchy-tool`. Do not restore the removed rename/parent panel.

- [x] **Step 4: Rebuild and verify**

Run:

```bash
npm.cmd run build
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~EntityIconBundleTests
dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj -c Debug --filter FullyQualifiedName~HierarchyEditBundleTests
```

Expected: bundle regenerated by npm; both suites PASS.

- [x] **Step 5: Record Task 3 in the ledger without committing**

Append the task ruling and run `task-done` for plan task `3` with the `EntityIconBundleTests` command above. Expected: ledger appended; no commit created.

---

### Task 4: Full verification, docs sync, and final ledger

**Files:**
- Modify: `docs/14-alpha-todo.md`
- Modify: `docs/08-react-editor-boundary.md`
- Modify: `Engine.Frontend/README.md`
- Modify: `.superpowers/sdd/2026-11-28-react-tool-ux-track3-icons/progress.md`

**Interfaces:**
- Consumes: all task results.
- Produces: honest status, exact counts, source-linked evidence, and deferred findings.

- [x] **Step 1: Run full build**

Run: `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`

Expected: all eight projects build; Engine.Tests, Engine.Frontend.Tests, and Editor.Backend.Tests pass. Record exact counts.

- [x] **Step 2: Run diff check and Markdown link check**

Run: `git -c core.safecrlf=false diff --check`

Expected: no output and exit code 0. Also check changed Markdown links resolve.

- [x] **Step 3: Run Impeccable detector**

Run: `D:\GameDevelopment\Tesseract2D\.opencode\skills\impeccable\scripts\impeccable.cmd detect --json --changed`

Expected: no new Blocker/High/Medium findings from this track; log pre-existing theme findings.

- [x] **Step 4: Update docs and ledger**

Update docs from 55 to 57 registered ids (`56` catalog plus `command.describe`), add the two icon commands and `SettingsChanged`, describe editor-only persistence and custom-image limits, and record exact test counts. Keep A12, icon custom-image limits, and live engine-scene rendering caveats explicit. Append the final ledger ruling.

- [x] **Step 5: Record Task 4 in the ledger without committing**

Run:

```bash
bash "D:/GameDevelopment/Tesseract2D/.opencode/skills/superpowers/executing-plans/scripts/task-done" "docs/superpowers/plans/2026-11-28-react-tool-ux-track3-icons.md" 4 6ba8da0702bb4733784483ae5142592486ac34be -- powershell -ExecutionPolicy Bypass -File scripts/build.ps1
```

Expected: ledger appended; no commit created.
