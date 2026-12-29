using System;

namespace Engine.Core.ECS.Components
{
    [AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
    public class SyncAttribute : Attribute
    {
        public bool OwnerWritable { get; set; } = false;

        public bool Interpolate { get; set; } = false;
    }
}
