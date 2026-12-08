using Engine.Core.Utilities;
using System;

namespace Engine.Core.Runtime
{
    /// <summary>
    /// Evaluators for the <c>math.*</c> graph node types: the arithmetic
    /// combines the graph needs. All are pure functions of the resolved
    /// inputs, so evaluation is deterministic by construction. Registered via
    /// <see cref="RegisterInto"/> like every other consumer evaluator set.
    /// </summary>
    public static class MathNodeEvaluators
    {
        public const string AddType = "math.add";

        public const string SubtractType = "math.subtract";

        public const string MultiplyType = "math.multiply";

        public const string DivideType = "math.divide";

        public const string MinType = "math.min";

        public const string MaxType = "math.max";

        public const string LerpType = "math.lerp";

        public static void RegisterInto(NodeEvaluatorRegistry registry)
        {
            registry.Register(new BinaryEvaluator(AddType, static (a, b) => a + b));
            registry.Register(new BinaryEvaluator(SubtractType, static (a, b) => a - b));
            registry.Register(new BinaryEvaluator(MultiplyType, static (a, b) => a * b));
            registry.Register(new DivideEvaluator());
            registry.Register(new BinaryEvaluator(MinType, MathF.Min));
            registry.Register(new BinaryEvaluator(MaxType, MathF.Max));
            registry.Register(new LerpEvaluator());
        }

        /// <summary>Shared shape for the two-input combines; inputs read as 0 when unconnected.</summary>
        private sealed class BinaryEvaluator : INodeEvaluator
        {
            private readonly string _nodeType;
            private readonly Func<float, float, float> _operation;

            public BinaryEvaluator(string nodeType, Func<float, float, float> operation)
            {
                _nodeType = nodeType;
                _operation = operation;
            }

            public string NodeType => _nodeType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var a = NodePortValues.AsFloat(context.Inputs, "a", 0f);
                var b = NodePortValues.AsFloat(context.Inputs, "b", 0f);
                context.Outputs["value"] = _operation(a, b);
            }
        }

        /// <summary>Divides A by B; a zero divisor yields 0 with a warning instead of infinity.</summary>
        private sealed class DivideEvaluator : INodeEvaluator
        {
            public string NodeType => DivideType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var a = NodePortValues.AsFloat(context.Inputs, "a", 0f);
                var b = NodePortValues.AsFloat(context.Inputs, "b", 0f);

                if (MathF.Abs(b) < 1e-6f)
                {
                    Log.Warning($"[NodeGraph] Division by zero at node '{context.Node.Id}' (math.divide); outputting 0.");
                    context.Outputs["value"] = 0f;
                    return;
                }

                context.Outputs["value"] = a / b;
            }
        }

        /// <summary>Linear interpolation A..B by T; reads as 0.5 so an unconnected T sits mid-range.</summary>
        private sealed class LerpEvaluator : INodeEvaluator
        {
            public string NodeType => LerpType;

            public void Evaluate(NodeEvaluationContext context)
            {
                var a = NodePortValues.AsFloat(context.Inputs, "a", 0f);
                var b = NodePortValues.AsFloat(context.Inputs, "b", 0f);
                var t = NodePortValues.AsFloat(context.Inputs, "t", 0.5f);
                context.Outputs["value"] = a + (b - a) * t;
            }
        }
    }
}
