using Engine.Core.ECS.Attributes;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Engine.Core.ECS.Components
{

    public enum TileType
    {
        Water, Air, Grass, Stone

    }
    public class TileDataComponent : DataComponent
    {
       
        public override string DisplayName
        {
            get;
            set;
        }


        [Min(1)]
        [Step(1)]
        [Unit("px")]
        public int TileSize
        {
            get;set;
        }

        [AssetRef(typeof(Texture2D))]
        public string SpritePath
        {
            get; set;
        }

        [EnumButtons]
        public TileType TileType {
            get; set;
        }

        public bool hasCollider { get; set; }

       

        
    }
}
