using Engine.Core.ECS.Components;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.Collections
{
    public class Database
    {
        public string Name = string.Empty;
        public Guid ID = Guid.NewGuid();
        public string DatabaseType = string.Empty;

        public Dictionary<Guid, DataComponent> ComponentDatabase = new Dictionary<Guid, DataComponent>();

        /// <summary>
        /// Registered tag names for this database (the tag palette). Plain
        /// data only: the editor offers these as autocomplete entries and
        /// registers new tags here; nothing interprets their semantics.
        /// </summary>
        public List<string> Tags = new List<string>();

        public DataComponent? GetComponent(Guid assetID)
        {

            if(ComponentDatabase.ContainsKey(assetID))
            {
                return ComponentDatabase[assetID];
            }
            else
            {
                return null;
            }

        }

        public DataComponent? GetComponent(string assetName)
        {
            foreach(var kvp in ComponentDatabase)
            {
                if(kvp.Value.DisplayName == assetName)
                {
                    return kvp.Value;
                }
            }
            return null;
        }

    }
}
