# Frontend Theme Preferences Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development (recommended) or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Add a per-user Preferences modal that edits generated palette and native-viewport color tokens, persists them through existing settings commands, and applies them to both React CSS and the MonoGame viewport.

**Architecture:** Extend `UserSettingsDto` with a normalized `ThemeColors` map; build a thread-safe `FrontendThemeState` that overlays valid overrides on generated `EditorTheme` defaults; inject that state into `FrontendGame`/`FrontendViewportRenderer`; add a React modal that patches the full settings DTO via `settings.load`/`settings.save`. Generated theme files stay generated; `wwwroot/index.html` is rebuilt only by `npm.cmd run build`.

**Tech Stack:** .NET 8, C# 12, xUnit, React/JSX, Vite, Photino WebView, MonoGame DesktopGL, System.Text.Json.

**Spec:** `docs/superpowers/specs/2026-11-29-frontend-theme-preferences-design.md`

## Global Constraints

- DesktopGL, 2D only; Alpha v1; A12 content-pipeline smoke remains open.
- **Do not commit, stage, push, pull, reset, clean, merge, or create worktrees.** HEAD must remain `6ba8da0702bb4733784483ae5142592486ac34be`; staged count must remain `0`.
- Use failing test → observed RED → minimal implementation → observed GREEN for every behavior change.
- Never hand-edit `Engine.Frontend/wwwroot/index.html`; rebuild it only with `npm.cmd run build` from `Engine.Frontend/frontend`.
- Do not change command catalog IDs (currently exactly 59), built-in tool IDs (currently exactly seven), scene/entity DTOs, or project manifest schema.
- Do not touch `GISM/`, `MockGame`, `.mgcb`, `BuildContent.targets`, or content output paths.
- WinForms is frozen; do not add WinForms features or engine→editor coupling.
- Generated `theme.css` and `EditorTheme.cs` remain generated; user overrides never write to them.
- The throwaway hardcoded grid colors currently in `FrontendGame.cs` and `FrontendViewportRenderer.cs` are **not** the final design; Task 3 replaces them with theme-state reads.

## Review Focus

- A settings file written by the current schema-v2 build has no `themeColors` field — Task 1 test `MissingSettingsFileReturnsDefaultsWithSchemaVersionThreeAndEmptyThemeColors` pins load-with-defaults; a saved v2 JSON round-trip is pinned by `SchemaTwoSettingsLoadWithNoThemeColorsUsesEmptyOverrideMap`.
- An override key that is not a known palette/viewport token must be dropped — Task 1 test `UnknownThemeColorKeysAreDroppedDuringNormalization`.
- A malformed hex value must never reach MonoGame or CSS — Task 1 test `MalformedThemeColorValuesAreDroppedDuringNormalization`; Task 2 test `InvalidOverrideValuesFallBackToGeneratedDefaults`.
- Viewport tokens need alpha, e.g. `#24E6FF18` — Task 1 test `EightDigitThemeColorValuesArePreserved`; Task 2 test `EightDigitOverrideParsesAlpha`.
- `settings.save` replaces the whole DTO, so a partial theme save must not erase tools/geometry/recent projects — Task 4 bundle/source contract test `PreferencesSavePatchesFullSettingsDto`.
- A `SettingsChanged` event from another webview must update both React CSS and the native viewport snapshot — Task 3 test `SettingsChangedRefreshesFrontendThemeState`; Task 4 bundle test `PreferencesBundleAppliesSettingsChangedOverrides`.

---

## Task 1: Normalized user theme overrides

**Files:**
- Create: `Editor.Backend/Settings/ThemeTokenCatalog.cs`
- Modify: `Editor.Backend/Settings/UserSettingsDto.cs:5`
- Modify: `Editor.Backend/Settings/UserSettingsService.cs:13`, `:160-177`
- Test: `Editor.Backend.Tests/UserSettingsTests.cs`

**Interfaces:**
- Consumes: existing `UserSettingsDto`, `UserSettingsService.LoadAsync/SaveAsync`.
- Produces:
  - `ThemeTokenCatalog.KnownColors` — `IReadOnlySet<string>` containing the 13 primitive keys, 10 semantic keys, and `gridMinor`, `gridMajor`, `axisX`, `axisY`.
  - `ThemeTokenCatalog.NormalizeHex(string? value)` — returns uppercase `#RRGGBB` / `#RRGGBBAA`, or `null` for invalid input.
  - `UserSettingsDto.ThemeColors` — `Dictionary<string, string>` with `StringComparer.OrdinalIgnoreCase`.
  - `UserSettingsService` schema version `3`, normalizing theme keys/values on load and save.

- [x] **Step 1: Write the failing tests**

Add these `[Fact]` tests to `Editor.Backend.Tests/UserSettingsTests.cs`:

```csharp
MissingSettingsFileReturnsDefaultsWithSchemaVersionThreeAndEmptyThemeColors
SchemaTwoSettingsLoadWithNoThemeColorsUsesEmptyOverrideMap
ThemeColorOverridesRoundTripWithCanonicalKeysAndUppercaseHex
UnknownThemeColorKeysAreDroppedDuringNormalization
MalformedThemeColorValuesAreDroppedDuringNormalization
EightDigitThemeColorValuesArePreserved
```

Assertions:
- rename the existing `MissingSettingsFileReturnsDefaultsWithSchemaVersionTwo` to `MissingSettingsFileReturnsDefaultsWithSchemaVersionThreeAndEmptyThemeColors`, change its assertion to `3`, and add `Assert.Empty(settings.ThemeColors)`;
- update every other existing `Assert.Equal(2, ...SchemaVersion)` in this file to `3`;
- add one new test named `SchemaTwoSettingsLoadWithNoThemeColorsUsesEmptyOverrideMap` using JSON with `"schemaVersion": 2` and no `themeColors`; it must assert `Assert.Empty(settings.ThemeColors)` and existing fields still round-trip;
- round-trip: keys `cyan`, `canvas`, `gridMinor`, `gridMajor`, `axisX`, `axisY` survive with uppercase values;
- unknown key `notAToken` is absent after save/load;
- malformed values `24E6FF`, `#24E6F`, `#GGGGGG`, `#24E6FF00FF` are absent;
- `#24e6ff18` becomes `#24E6FF18`.

- [x] **Step 2: Run the tests to verify RED**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter FullyQualifiedName~UserSettingsTests`

Expected: FAIL because `ThemeColors` and schema `3` do not exist.

- [x] **Step 3: Implement `ThemeTokenCatalog`**

In `Editor.Backend/Settings/ThemeTokenCatalog.cs`, expose `KnownColors` as an ordinal-ignore-case set containing:
`void`, `ambient`, `panel0`, `panel1`, `cyan`, `violet`, `pink`, `text`, `muted`, `meterPurple`, `meterMagenta`, `meterRed`, `meterHot`, `canvas`, `ambientGlow`, `surfaceStart`, `surfaceEnd`, `borderActive`, `borderPanel`, `accent`, `textPrimary`, `textMuted`, `waveform`, `gridMinor`, `gridMajor`, `axisX`, `axisY`.

Also expose `NormalizeHex(string? value)`, which returns uppercase `#RRGGBB` or `#RRGGBBAA` for valid input and `null` otherwise.

- [x] **Step 4: Add the DTO field and bump the schema**

In `UserSettingsDto.cs`, add `ThemeColors` as a `Dictionary<string, string>` initialized with `StringComparer.OrdinalIgnoreCase`, and change `SchemaVersion` default to `3`.

- [x] **Step 5: Implement normalization**

Change `CurrentSchemaVersion` in `UserSettingsService.cs` to `3`. Add a private static `NormalizeThemeColors(Dictionary<string, string>? source)` called from `Normalize`. It must:
- return an empty ordinal-ignore-case dictionary for null;
- keep only keys in `ThemeTokenCatalog.KnownColors`;
- keep only values where `ThemeTokenCatalog.NormalizeHex(value)` is non-null;
- store the normalized uppercase value returned by `NormalizeHex`;
- never throw on null/empty source.

- [x] **Step 6: Run the tests to verify GREEN**

Run: `dotnet test Editor.Backend.Tests/Editor.Backend.Tests.csproj --filter FullyQualifiedName~UserSettingsTests`

Expected: PASS with all `UserSettingsTests` green.

## Task 2: Runtime frontend theme snapshot

**Files:**
- Create: `Engine.Frontend/Theme/FrontendThemeState.cs`
- Test: `Engine.Frontend.Tests/FrontendThemeStateTests.cs`

**Interfaces:**
- Consumes: `UserSettingsDto.ThemeColors`, `ThemeTokenCatalog.KnownColors`, generated `EditorTheme` constants.
- Produces:
  - `FrontendThemeState(UserSettingsDto? settings = null)`
  - `FrontendThemeSnapshot Current { get; }`
  - `Color GetColor(string token)`
  - `string GetCssValue(string token)`
  - `void Apply(UserSettingsDto? settings)`
  - `FrontendThemeSnapshot(IReadOnlyDictionary<string, Color> Colors, IReadOnlyDictionary<string, string> CssValues)`

- [x] **Step 1: Write the failing tests**

Create `Engine.Frontend.Tests/FrontendThemeStateTests.cs` with:

```csharp
DefaultsMatchGeneratedEditorTheme
OverrideReplacesGeneratedColorAndCssValue
EightDigitOverrideParsesAlpha
UnknownTokensAreIgnored
InvalidOverrideValuesFallBackToGeneratedDefaults
ApplyReplacesTheWholeSnapshot
```

Assertions:
- defaults: `GetColor("canvas")` equals `EditorTheme.Canvas`; `GetColor("gridMinor")` is `#24E6FF` with alpha `24`; `GetColor("gridMajor")` is the same; `GetColor("axisX")` is `EditorTheme.Violet` alpha `72`; `GetColor("axisY")` is `EditorTheme.Pink` alpha `56`.
- override `cyan` = `#123456` changes both `GetColor("cyan")` and `GetCssValue("cyan")`.
- override `gridMinor` = `#24e6ff18` yields alpha `24`; `GetCssValue("gridMinor")` is `#24E6FF18`.
- unknown key `bogus` and malformed value `#GGGGGG` leave defaults unchanged.
- after `Apply(new UserSettingsDto { ThemeColors = { ["cyan"] = "#123456" } })`, `Current` is a different snapshot object and no stale override remains after `Apply(null)`.

- [x] **Step 2: Run the tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~FrontendThemeStateTests`

Expected: FAIL because `FrontendThemeState` does not exist.

- [x] **Step 3: Implement `FrontendThemeState`**

Create defaults from generated `EditorTheme`:
- primitives and semantic aliases from `EditorTheme` constants;
- `gridMinor` and `gridMajor` = `EditorTheme.WithAlpha(EditorTheme.Cyan, 24)`;
- `axisX` = `EditorTheme.WithAlpha(EditorTheme.Violet, 72)`;
- `axisY` = `EditorTheme.WithAlpha(EditorTheme.Pink, 56)`.

Implement `Apply` by validating entries with `ThemeTokenCatalog.KnownColors` and `ThemeTokenCatalog.NormalizeHex`, parsing both `#RRGGBB` and `#RRGGBBAA`, then publishing a new immutable snapshot under a lock. `GetColor` throws `KeyNotFoundException` for an unknown token; `GetCssValue` returns the normalized hex string.

- [x] **Step 4: Run the tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~FrontendThemeStateTests`

Expected: PASS.

## Task 3: Drive the native viewport from theme state

**Files:**
- Modify: `Engine.Frontend/Viewport/FrontendGame.cs:31-50`, `:255-283`, `:326-330`
- Modify: `Engine.Frontend/Viewport/FrontendViewportRenderer.cs:17-40`, `:41-78`, `:83-107`
- Modify: `Engine.Frontend/Program.cs:23-29`, `:49-71`
- Test: `Engine.Frontend.Tests/LiveViewportContractTests.cs`

**Interfaces:**
- Consumes: `FrontendThemeState` from Task 2; `EditorEventTypes.SettingsChanged`.
- Produces:
  - `FrontendGame(..., FrontendThemeState? theme = null)` with `theme` as the last optional parameter.
  - `FrontendViewportRenderer(..., ViewportSimulationState simulationState, FrontendThemeState? theme = null)`.
  - `Program` creates one `FrontendThemeState`, refreshes it on `SettingsChanged`, and passes it to `FrontendGame`.

- [x] **Step 1: Write the failing contract tests**

Add to `Engine.Frontend.Tests/LiveViewportContractTests.cs`:

```csharp
LiveRendererReadsGridAndAxisColorsFromThemeState
PlaceholderGridReadsColorsFromThemeState
SettingsChangedRefreshesFrontendThemeState
```

Assertions using the existing source-string helper style:
- `FrontendViewportRenderer.cs` contains `theme.Current.Colors["canvas"]`, `["gridMinor"]`, `["gridMajor"]`, `["axisX"]`, `["axisY"]`, and no `EditorTheme.WithAlpha(EditorTheme.Cyan, 24)`;
- `FrontendGame.cs` placeholder `DrawGrid` uses `theme.Current.Colors["gridMinor"]` / `["gridMajor"]`;
- `Program.cs` contains `new FrontendThemeState(`, `EditorEventTypes.SettingsChanged`, and `themeState.Apply(`.

Do not remove or weaken existing render-order and batch-lifetime assertions.

- [x] **Step 2: Run the tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~LiveViewportContractTests`

Expected: FAIL on the three new assertions.

- [x] **Step 3: Inject and consume the state**

Add the optional `FrontendThemeState? theme = null` parameter to both constructors, defaulting to `new FrontendThemeState()`. Replace direct `EditorTheme` color reads in `DrawGrid`, `DrawAmbientGlow`, `DrawAxes`, `DrawSelectionBox`, `DrawTelemetryStrip`, and `FrontendViewportRenderer.DrawEditorGridAndAxes` with `theme.Current.Colors[...]` reads. Keep all draw order, camera batching, `finally { End(); }`, and no-frame fallback behavior unchanged.

- [x] **Step 4: Wire refresh in `Program.cs`**

After creating `simulationState`, load settings once with `host.Settings.LoadAsync().GetAwaiter().GetResult()`, construct `themeState`, and subscribe with `host.EventBus.Subscribe(...)` to refresh `themeState.Apply(...)` when `EditorEventTypes.SettingsChanged` arrives. Dispose the subscription with the existing `using` pattern. Pass `themeState` as the final `FrontendGame` argument.

- [x] **Step 5: Run the tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~LiveViewportContractTests`

Expected: PASS, including all prior render-order and batch-lifetime tests.

## Task 4: React Preferences modal

**Files:**
- Create: `Engine.Frontend/frontend/src/components/PreferencesModal.jsx`
- Modify: `Engine.Frontend/frontend/src/components/EditorShell.jsx:13-56`, `:96-232`
- Modify: `Engine.Frontend/frontend/src/styles.css`
- Create: `Engine.Frontend.Tests/PreferencesBundleTests.cs`
- Rebuild: `Engine.Frontend/wwwroot/index.html` via `npm.cmd run build`

**Interfaces:**
- Consumes: `sendCommand`, `subscribe` from `frontend/src/bridge.js`; `settings.load`, `settings.save`; `SettingsChanged` event.
- Produces: a `PreferencesModal` component mounted by `EditorShell`, applying CSS overrides to `document.documentElement`.

- [x] **Step 1: Write the failing bundle tests**

Create `Engine.Frontend.Tests/PreferencesBundleTests.cs` with:

```csharp
PreferencesBundleContainsModalAndTokenGroups
PreferencesSavePatchesFullSettingsDto
PreferencesBundleAppliesSettingsChangedOverrides
```

Assertions against `AppContext.BaseDirectory/wwwroot/index.html`:
- contains `data-testid="preferences-modal"`, `Primitives`, `Semantic aliases`, `Viewport`, and `data-testid="preferences-open"`;
- contains source markers `themeColors` and `settings.save` in the same modal code path;
- contains `SettingsChanged`.

- [x] **Step 2: Run the tests to verify RED**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter FullyQualifiedName~PreferencesBundleTests`

Expected: FAIL because the shipped bundle has no Preferences modal.

- [x] **Step 3: Implement `PreferencesModal.jsx`**

The component must:
- call `sendCommand('settings.load')` and keep the full returned DTO in state/ref;
- build a draft map from `settings.themeColors ?? {}`;
- render grouped color rows for primitives, semantic aliases, and viewport tokens with a native `<input type="color">`, a hex text input, and a Reset control;
- convert token names to CSS variables with the same kebab rule as `generate-theme.mjs:17-22`;
- apply preview overrides with `document.documentElement.style.setProperty('--t2d-<token>', value)`;
- on Reset, call `removeProperty` so the generated CSS default applies;
- on Save, call `sendCommand('settings.save', { settings: { ...settings, themeColors: draft } })` and close only after success;
- subscribe to `SettingsChanged` and re-apply overrides from the event payload.

- [x] **Step 4: Mount the modal in `EditorShell`**

Add a `Preferences` button with `data-testid="preferences-open"` beside the existing shell controls and render `<PreferencesModal />` when open. Add minimal CSS for the modal; do not introduce a new tool ID or route.

- [x] **Step 5: Rebuild the shipped bundle**

Run from `Engine.Frontend/frontend`: `npm.cmd run build`

Expected: generator, Vite, and inline build complete; `wwwroot/index.html` is updated by the build only.

- [x] **Step 6: Run the tests to verify GREEN**

Run: `dotnet test Engine.Frontend.Tests/Engine.Frontend.Tests.csproj --filter "FullyQualifiedName~PreferencesBundleTests|FullyQualifiedName~EditorBackendHostTests"`

Expected: PASS with command catalog still exactly 59 IDs and built-in tools still exactly seven.

## Task 5: Documentation sync and full verification

**Files:**
- Modify: `docs/00-status-and-scope.md`, `docs/08-react-editor-boundary.md`, `docs/14-alpha-todo.md`
- Modify: `.superpowers/sdd/2026-11-29-live-viewport-and-content-build/progress.md`

**Interfaces:**
- Consumes: final line numbers and verified test counts from Tasks 1–4.
- Produces: docs that describe Preferences as Working with exact `path:line` citations.

- [x] **Step 1: Update status docs**

Add a Preferences entry with a `Working` badge, exact paths/lines for `ThemeTokenCatalog`, `FrontendThemeState`, `PreferencesModal`, and the viewport theme reads. Correct the stale `1 Hz throttling` wording to quiet-gap dedupe and the frontend test count to the observed total.

- [x] **Step 2: Run Markdown link check**

Run the repository's Markdown link checker used in prior verification.

Expected: PASS with no broken links.

- [x] **Step 3: Run full verification**

Run:
- `powershell -ExecutionPolicy Bypass -File scripts/build.ps1`
- `git -c core.safecrlf=false diff --check`
- Markdown link check
- Impeccable changed-code detector

Expected: build succeeds, `diff --check` clean, links pass, Impeccable reports no new findings attributable to this change.

- [x] **Step 4: Confirm repository state**

Run: `git rev-parse HEAD` and `git diff --cached --name-only`

Expected: HEAD `6ba8da0702bb4733784483ae5142592486ac34be`; staged list empty.
