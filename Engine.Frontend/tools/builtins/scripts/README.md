# Scripts tool (built-in)

Dedicated window for creating new project scripts and MonoGame font assets —
the tool-window counterpart of the Assets browser's "New C#" context actions.
Copy this folder with its `tool.json` into a project's `Tools/` directory and
change `id` and `title` to make a project-local variant.

## Behavior

- **Kind picker**: Script, Component, Data Component, System, Manager, Font.
- **Class / asset name input**: becomes both the `{ClassName}` substitution in
  the template and the file name (`<Name>.cs` or `<Name>.spritefont`).
- **Target folder input**: defaults to `Content/Assets/Scripts` (the folder the
  project scaffold creates). Any existing project folder is allowed.
- **Create** dispatches `files.createScript` and shows the created path. The
  backend emits `ProjectFilesChanged`, so the Assets browser tree refreshes
  automatically.

## Commands used

- `files.list` — validate the target folder exists and list it after creation.
- `files.createScript` — create one file from the repository templates under
  `Editor.Backend/Templates/.cs/*.tmpl` (C# kinds) or
  `Editor.Backend/Templates/.spritefont/Font.spritefont` (New Font). Lua is not offered:
  it was never active in the frozen WinForms editor and stays out of Alpha scope.
- `assets.navigate` — after creation (and via each "Created at" entry button),
  asks the Assets browser to navigate to the containing folder and select the
  file; the command also lets this tool raise the Assets window.
- `project.openCode` — opens the project's `.sln` (or gameplay `.csproj`) in the
  system-associated IDE, the "Open code project" button; files with no shell
  association are revealed in Explorer with an honest message.
- `tools.open` — raises the Assets browser window when it is closed or behind.

## Events

- `ProjectFilesChanged` — emitted by the backend after a creation, so the
  Assets browser tree refreshes and auto-navigates to the created file.
- `CommandFailed` — reported inline when a creation is rejected.

Copy of the created path is shown as a button that jumps to the file in the
Assets browser. This tool does not compile scripts or edit `.mgcb` itself —
creating a script writes the file only. The landed hot-reload path lives in the
Managers & Systems tool (`scripts.reloadTypes`), which builds the gameplay
project and hot-swaps the collectible assembly; your external dev-branch
pipeline remains free to build the same project independently.
