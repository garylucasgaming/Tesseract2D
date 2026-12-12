using Engine.Core.Collections;
using Engine.Core.ECS.Attributes;
using Engine.Core.Serialization;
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
            // BF14-consistent deep copy: Database.Clone() deep-copies rows via
            // a serializer round-trip; row-level clones use the same trick so
            // mutable collection members (tag lists, GameEvent payloads) are
            // independent copies instead of references shared with the
            // original. Identity survives on purpose: AssetID keeps the row's
            // identity (the old MemberwiseClone carried it too), and
            // DatabaseReference / DataReference stay pointing at the same
            // shared database/row — they are identity links, not owned state
            // (deep-cloning the referenced database here would be wrong).
            var exported = ComponentSerializer.ExportComponent(this);
            var copy = (DataComponent)Activator.CreateInstance(GetType())!;
            ComponentSerializer.ImportComponent(copy, exported);
            copy.AssetID = AssetID;
            copy.DatabaseReference = DatabaseReference;
            copy.DataReference = DataReference;
            return copy;
        }


    }
}
