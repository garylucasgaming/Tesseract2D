using System.Runtime.CompilerServices;

// The composition root and the backend test assembly construct the map tool service
// and its paint-mode coordinator; no other assembly needs these implementation types.
// Engine.Frontend.Tests drives the AI-bridge screenshot command via catalog.TryGet.
[assembly: InternalsVisibleTo("Engine.Frontend")]
[assembly: InternalsVisibleTo("Editor.Backend.Tests")]
[assembly: InternalsVisibleTo("Engine.Frontend.Tests")]
