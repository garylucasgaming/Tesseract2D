using Engine.Core.ECS.Attributes;
using System.Collections.Generic;

namespace Engine.Core.ECS.Components
{
    /// <summary>
    /// Default row type for dialogue databases. A dialogue graph stores only a
    /// row's <see cref="DataComponent.AssetID"/>; the text, speaker and timing
    /// live here so the database tool, the dialogue tool's schema panel and the
    /// runtime runner all read the same row data. Games may substitute their
    /// own <see cref="DataComponent"/> row type — the runtime exposes the raw
    /// <see cref="DataComponent"/> as well as these convenience accessors.
    /// </summary>
    public class DialogueLineDataComponent : DataComponent
    {
        public override string DisplayName { get; set; } = "New Line";

        [TextArea(2, 6)]
        public string Text { get; set; } = string.Empty;

        /// <summary>
        /// Choice labels offered after this line. A dialogue graph node bound to
        /// this row renders one flow output per entry (ids <c>choice0..choiceN-1</c>,
        /// index-stable) and the runtime waits for <c>Choose(index)</c> before
        /// continuing; an empty list keeps the plain single-exit line.
        /// </summary>
        public List<string> Choices { get; set; } = new List<string>();

        public string SpeakerName { get; set; } = string.Empty;

        [Min(0)]
        [Step(0.1)]
        [Unit("s")]
        public float DisplayDuration { get; set; } = 2f;
    }
}
