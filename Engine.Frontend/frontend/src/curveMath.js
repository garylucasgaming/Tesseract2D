// Shared mirror of Engine's Curve.Evaluate. Used by the CurveEditor tool and
// by the inspector's curve preview so both render exactly what the engine
// samples; the saved round trip re-evaluates authoritatively on the engine
// side.

export function evaluateCurve(keys, time) {
  if (!Array.isArray(keys) || keys.length === 0) return 0;
  const sorted = [...keys].sort((a, b) => a.time - b.time);
  if (sorted.length === 1 || time <= sorted[0].time) return sorted[0].value;
  if (time >= sorted[sorted.length - 1].time) return sorted[sorted.length - 1].value;

  let i = 0;
  while (i < sorted.length - 2 && time >= sorted[i + 1].time) i++;
  const a = sorted[i];
  const b = sorted[i + 1];
  const span = b.time - a.time;
  if (span <= 0) return a.value;

  if (a.interpolation === 'Linear') {
    const t = (time - a.time) / span;
    return a.value + (b.value - a.value) * t;
  }

  const [m0, m1] = a.interpolation === 'MonotoneCubic'
    ? monotoneTangents(sorted, i)
    : smoothTangents(sorted, i);
  return hermite(a.value, b.value, m0 * span, m1 * span, (time - a.time) / span);
}

function monotoneTangents(keys, index) {
  const slopes = [];
  for (let k = 0; k < keys.length - 1; k++) {
    const dx = keys[k + 1].time - keys[k].time;
    slopes.push(dx > 0 ? (keys[k + 1].value - keys[k].value) / dx : 0);
  }

  const tangents = new Array(keys.length).fill(0);
  if (slopes.length > 0) {
    tangents[0] = slopes[0];
    tangents[tangents.length - 1] = slopes[slopes.length - 1];
  }
  for (let k = 1; k < keys.length - 1; k++) {
    tangents[k] = slopes[k - 1] * slopes[k] <= 0 ? 0 : (slopes[k - 1] + slopes[k]) / 2;
  }

  for (let k = 0; k < slopes.length; k++) {
    if (slopes[k] === 0) {
      tangents[k] = 0;
      tangents[k + 1] = 0;
      continue;
    }
    const a = tangents[k] / slopes[k];
    const b = tangents[k + 1] / slopes[k];
    const squareSum = a * a + b * b;
    if (squareSum > 9) {
      const tau = 3 / Math.sqrt(squareSum);
      tangents[k] = tau * a * slopes[k];
      tangents[k + 1] = tau * b * slopes[k];
    }
  }

  return [tangents[index], tangents[index + 1]];
}

function smoothTangents(keys, index) {
  return [neighborSlope(keys, index - 1, index + 1), neighborSlope(keys, index, index + 2)];
}

function neighborSlope(keys, firstIndex, secondIndex) {
  const clamp = (n) => Math.max(0, Math.min(keys.length - 1, n));
  const a = keys[clamp(firstIndex)];
  const b = keys[clamp(secondIndex)];
  const dx = b.time - a.time;
  return dx > 0 ? (b.value - a.value) / dx : 0;
}

function hermite(v0, v1, s0, s1, t) {
  const t2 = t * t;
  const t3 = t2 * t;
  return (2 * t3 - 3 * t2 + 1) * v0
    + (t3 - 2 * t2 + t) * s0
    + (-2 * t3 + 3 * t2) * v1
    + (t3 - t2) * s1;
}
