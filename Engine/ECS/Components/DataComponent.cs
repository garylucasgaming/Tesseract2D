using Engine.Core.Collections;
using Engine.Core.ECS.Attributes;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Text;
using System.Threading.Tasks;


namespace Engine.Core.ECS.Components
{
    public abstract class DataComponent : GameComponent, ICloneable
    {

        public abstract string DisplayName
        {
            get; set;
        }

        [HideInInspector]
        public Guid AssetID
        {
            get; set;
        } = Guid.NewGuid();


        // ==========================================
        // DATA LINK REFERENCE FIELDS
        // ==========================================

        
        [DisplayName("Database Reference")]
        [DatabaseIgnore]
        public Database DatabaseReference
        {
            get;
            set;
        }

       
        [DisplayName("Data Reference")]
        [DatabaseIgnore]
        public DataComponent? DataReference
        {
            get; set;
        }



        public virtual object Clone()
        {
            return this.MemberwiseClone();
        }


    }
}
