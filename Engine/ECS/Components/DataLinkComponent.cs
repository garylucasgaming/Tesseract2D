using Engine.Core.ECS.Attributes;
using Engine.Core.Runtime;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components
{
    public class DataLinkComponent : GameComponent
    {

        [HideInInspector]
        public Guid AssetID
        {
            get;
            set;
        }

        public string DatabaseName { get; set; }

        [HideInInspector]
        public DataComponent CachedData
        {
            get
            {
                if(_cachedData == null)
                {
                    _cachedData = gameObject.ContextScene.Database.GetDatabaseByName(DatabaseName)?.GetComponent(AssetID);
                }
                return _cachedData;
            }
            
        }

        private DataComponent _cachedData;
    }
}
