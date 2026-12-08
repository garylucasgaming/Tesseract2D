using Engine.Core.Utilities;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Reference-pattern sample evaluators proving the consumer-extension seam:
    /// a <c>sample.echo</c> exec node (logs a message, echoes its data input)
    /// and a <c>sample.number</c> property-only source node. Real consumers
    /// (Dialogue, Noise, Animation Tree, Shader Forge) register their own
    /// evaluators the same way — <c>SampleNodeEvaluators.RegisterInto</c> —
    /// and are not hardcoded anywhere in the framework.
    /// </summary>
    public static class SampleNodeEvaluators
    {
        public const string EchoType = "sample.echo";

        public const string NumberType = "sample.number";

        public static void RegisterInto(NodeEvaluatorRegistry registry)
        {
            registry.Register(new EchoEvaluator());
            registry.Register(new NumberEvaluator());
        }

        private sealed class EchoEvaluator : INodeEvaluator
        {
            public string NodeType => EchoType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var message = context.GetProperty("message", "Hello");
                var value = context.Inputs.TryGetValue("value", out var input) ? input : null;

                Log.Info(
                    $"[NodeGraph] {message} {value}",
                    source: "nodegraph",
                    category: "sample");

                context.Outputs["out"] = value;
                context.ContinueThrough("exec");
            }
        }

        private sealed class NumberEvaluator : INodeEvaluator
        {
            public string NodeType => NumberType;

            public void Evaluate(NodeEvaluationContext context)
            {
                context.Outputs["value"] = context.GetProperty("value", 0f);
            }
        }
    }
}
