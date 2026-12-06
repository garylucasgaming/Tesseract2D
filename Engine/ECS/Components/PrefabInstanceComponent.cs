using Engine.Core.ECS.Attributes;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Inert marker on a prefab instance's root: which prefab asset the object
    /// came from and where it lives on disk. Alpha prefabs have no override,
    /// revert, or nesting support — this component is informational, and it is
    /// stripped from imported prefab contents so a re-export never nests markers.
    /// </summary>
    public class PrefabInstanceComponent : GameComponent
    {
        private string _prefabId = string.Empty;
        private string _sourcePath = string.Empty;

        /// <summary>Stable GUID of the prefab asset this root was instantiated from.</summary>
        [ReadOnly]
        [HelpBox("Alpha prefabs have no override or revert support; prefab identity is informational only.", HelpSeverity.Warning)]
        public string PrefabId
        {
            get => _prefabId;
            set => _prefabId = value ?? string.Empty;
        }

        /// <summary>Project-relative path of the <c>.prefab</c> file (absolute when no project is loaded).</summary>
        [ReadOnly]
        public string SourcePath
        {
            get => _sourcePath;
            set => _sourcePath = value ?? string.Empty;
        }
    }
}
