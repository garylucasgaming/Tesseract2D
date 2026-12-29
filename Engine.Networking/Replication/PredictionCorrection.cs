using System;
using System.Collections.Generic;
using Microsoft.Xna.Framework;

namespace Engine.Networking.Replication;

/// <summary>
/// Client-side prediction bookkeeping for <see cref="NetworkComponentSystem"/>
/// (Networking-Plan Phase 3 item 14): per locally-owned
/// <see cref="NetworkComponent.NetworkOwnership.PlayerOwner"/> object, this
/// state remembers what the client recently told the server and any correction
/// lerp in flight, so the snapshot apply path can tell a genuine server
/// correction apart from the server merely echoing one of the client's own
/// recently-sent values back.
/// </summary>
/// <remarks>
/// All state is per (object, component type, property index) and is created
/// lazily; there is no per-frame reflection (values are read/written through
/// the precompiled <see cref="SyncProperty"/> delegates). The engine has no
/// input-abstraction layer, so full input-replay rewind is out of scope —
/// reconciliation is property-level: divergence beyond
/// <see cref="NetworkComponentSystem.CorrectionEpsilon"/> corrects, values
/// within epsilon leave the local prediction standing, and the
/// echo-baseline ring suppresses corrections whose server value matches
/// something the client itself recently sent.
/// </remarks>
public sealed class ObjectPredictionState
{
    private readonly Dictionary<Type, ComponentPredictionState> _components = new();

    public ComponentPredictionState GetOrCreate(Type componentType)
    {
        if(!_components.TryGetValue(componentType, out var state))
        {
            state = new ComponentPredictionState();
            _components[componentType] = state;
        }
        return state;
    }
}

/// <summary>Per-component prediction state (one per replicated component type on an object).</summary>
public sealed class ComponentPredictionState
{
    private readonly Dictionary<int, PropertyPredictionState> _properties = new();

    public PropertyPredictionState GetOrCreate(int propertyIndex)
    {
        if(!_properties.TryGetValue(propertyIndex, out var state))
        {
            state = new PropertyPredictionState();
            _properties[propertyIndex] = state;
        }
        return state;
    }

    public PropertyPredictionState? Find(int propertyIndex) =>
        _properties.TryGetValue(propertyIndex, out var state) ? state : null;

    /// <summary>True while a correction lerp is in flight for the property (its value is held out of ClientSync sends).</summary>
    public bool IsLerpActive(int propertyIndex) => Find(propertyIndex)?.LerpActive ?? false;

    /// <summary>
    /// Records a value the client actually sent in a ClientSync packet, into a
    /// small ring (<see cref="PropertyPredictionState.RecentSentValues"/>).
    /// The apply path uses it as the echo baseline: a snapshot value matching
    /// any recent send is the server parroting the client's own words, not a
    /// correction.
    /// </summary>
    public void RecordSentValue(int propertyIndex, object? value)
    {
        var state = GetOrCreate(propertyIndex);
        state.RecentSentValues.Add(value);
        if(state.RecentSentValues.Count > PropertyPredictionState.EchoBaselineCapacity)
            state.RecentSentValues.RemoveAt(0);
    }

    /// <summary>True when <paramref name="value"/> matches any recent locally-sent value for the property.</summary>
    public bool IsEcho(int propertyIndex, object? value, float epsilon)
    {
        var state = Find(propertyIndex);
        if(state == null)
            return false;
        foreach(var sent in state.RecentSentValues)
        {
            if(PredictionCorrection.ValuesWithinEpsilon(sent, value, epsilon))
                return true;
        }
        return false;
    }
}

/// <summary>Per-property prediction state: observation baseline, sent-value echo ring and lerp state.</summary>
public sealed class PropertyPredictionState
{
    /// <summary>How many of the most recent ClientSync-sent values count as echo baselines. Depth ≫ the ~1-snapshot in-flight window at 20 Hz.</summary>
    public const int EchoBaselineCapacity = 4;

    /// <summary>True once <see cref="NetworkComponentSystem.UpdateClientPrediction"/> has observed this property at least once.</summary>
    public bool HasObservation;

    /// <summary>The local value observed at the end of the previous update — the fresh-local-write detector.</summary>
    public object? LastObservedValue;

    /// <summary>The most recent values the client sent for this property (echo baseline ring).</summary>
    public readonly List<object?> RecentSentValues = new(EchoBaselineCapacity);

    /// <summary>True while a correction lerp is advancing toward <see cref="LerpTargetValue"/>.</summary>
    public bool LerpActive;

    public object? LerpStartValue;
    public object? LerpTargetValue;
    public float LerpStartedAt;

    public void CancelLerp()
    {
        LerpActive = false;
        LerpStartValue = null;
        LerpTargetValue = null;
    }
}

/// <summary>Value comparison / lerp helpers for the prediction apply path. Numeric wire types compare per-component against an epsilon; everything else compares by value.</summary>
public static class PredictionCorrection
{
    /// <summary>
    /// Tolerance used to tell a fresh local write apart from the value the
    /// prediction system itself last wrote/observed. Far tighter than
    /// <see cref="NetworkComponentSystem.CorrectionEpsilon"/>: only a genuine
    /// external write (user input) moves the value beyond it.
    /// </summary>
    public const float ObservationTolerance = 1e-6f;

    /// <summary>
    /// True when the two values agree within <paramref name="epsilon"/>. Float
    /// and vector wire types compare component-wise (epsilon is
    /// quantization-aware — the Q16.16 fixed-point snapshot encoding loses at
    /// most ~1.5e-5 per unit, well inside the default 0.05); every other wire
    /// type compares by exact value.
    /// </summary>
    public static bool ValuesWithinEpsilon(object? a, object? b, float epsilon)
    {
        if(ReferenceEquals(a, b))
            return true;
        if(a == null || b == null)
            return false;
        switch(a)
        {
            case float fa when b is float fb:
                return MathF.Abs(fa - fb) <= epsilon;
            case double da when b is double db:
                return Math.Abs(da - db) <= epsilon;
            case Vector2 va when b is Vector2 vb:
                return MathF.Abs(va.X - vb.X) <= epsilon && MathF.Abs(va.Y - vb.Y) <= epsilon;
            case Vector3 va3 when b is Vector3 vb3:
                return MathF.Abs(va3.X - vb3.X) <= epsilon && MathF.Abs(va3.Y - vb3.Y) <= epsilon
                    && MathF.Abs(va3.Z - vb3.Z) <= epsilon;
            case Vector4 va4 when b is Vector4 vb4:
                return MathF.Abs(va4.X - vb4.X) <= epsilon && MathF.Abs(va4.Y - vb4.Y) <= epsilon
                    && MathF.Abs(va4.Z - vb4.Z) <= epsilon && MathF.Abs(va4.W - vb4.W) <= epsilon;
            default:
                return Equals(a, b);
        }
    }

    /// <summary>True when a fresh local write is detected (current value moved beyond <see cref="ObservationTolerance"/> since the last observation).</summary>
    public static bool IsFreshLocalWrite(object? current, PropertyPredictionState state) =>
        state.HasObservation
        && !ValuesWithinEpsilon(current, state.LastObservedValue, ObservationTolerance);

    /// <summary>
    /// Starts a correction lerp toward <paramref name="to"/> and returns true,
    /// or returns false when the value type is not lerpable (only the numeric
    /// wire types interpolate; bool/int/string/color corrections snap).
    /// </summary>
    public static bool TryBeginLerp(PropertyPredictionState state, object? from, object? to, float now, float lerpSeconds)
    {
        if(!IsLerpable(from) || !IsLerpable(to))
            return false;
        state.LerpActive = true;
        state.LerpStartValue = from;
        state.LerpTargetValue = to;
        state.LerpStartedAt = now;
        return true;
    }

    /// <summary>
    /// Advances an in-flight lerp and returns the value to write through the
    /// property setter (null when there is nothing to write). A lerp that
    /// reached its window completes and deactivates.
    /// </summary>
    public static object? AdvanceLerp(PropertyPredictionState state, float now, float lerpSeconds)
    {
        float t = lerpSeconds <= 0f ? 1f : (now - state.LerpStartedAt) / lerpSeconds;
        if(t >= 1f)
        {
            state.LerpActive = false;
            return state.LerpTargetValue;
        }
        return Lerp(state.LerpStartValue, state.LerpTargetValue, t);
    }

    private static bool IsLerpable(object? value) => value is float or double or Vector2 or Vector3 or Vector4;

    private static object? Lerp(object? a, object? b, float t) => a switch
    {
        float fa when b is float fb => fa + (fb - fa) * t,
        double da when b is double db => da + (db - da) * t,
        Vector2 va when b is Vector2 vb => Vector2.Lerp(va, vb, t),
        Vector3 va3 when b is Vector3 vb3 => Vector3.Lerp(va3, vb3, t),
        Vector4 va4 when b is Vector4 vb4 => Vector4.Lerp(va4, vb4, t),
        _ => b, // unreachable via TryBeginLerp; snap as a safe fallback
    };
}
