import { useEffect, useId, useRef, useState } from 'react';
import { sendCommand } from '../bridge.js';
import {
  captureFromPayload,
  colorFromSamplePayload,
  nativeEyeDropperAvailable,
  previewDataUri,
  sampleInputFromPoint,
} from '../eyeDropper.js';
import { hexToHsv, hsvToHex, normalizeHexInput } from '../color.js';
import { themeDefaults } from '../generated/themeDefaults.js';

function clamp(value, min, max) {
  return Math.min(max, Math.max(min, value));
}

function fallbackHsv() {
  return { h: 190, s: 1, v: 1, a: 1 };
}

export default function ColorPicker({ token, value, onChange }) {
  const id = useId();
  const svRef = useRef(null);
  const normalized = normalizeHexInput(value) ?? themeDefaults[token] ?? '#080416';
  const hsv = hexToHsv(normalized) ?? fallbackHsv();
  const [hexDraft, setHexDraft] = useState(normalized);
  const [hexFocused, setHexFocused] = useState(false);
  // EyeDropper fallback state when the WebView lacks the native API:
  // null (closed) or { phase: 'capturing' | 'picking' | 'error', capture, error }.
  const [eyeDropper, setEyeDropper] = useState(null);

  useEffect(() => {
    if (!hexFocused) setHexDraft(normalized);
  }, [hexFocused, normalized]);

  // Escape closes the snapshot modal like a canceled native pick.
  useEffect(() => {
    if (!eyeDropper) return undefined;
    const onKeyDown = (event) => {
      if (event.key === 'Escape') setEyeDropper(null);
    };
    window.addEventListener('keydown', onKeyDown);
    return () => window.removeEventListener('keydown', onKeyDown);
  }, [eyeDropper]);

  function emit(nextHsv) {
    onChange(token, hsvToHex(nextHsv.h, nextHsv.s, nextHsv.v));
  }

  function updateFromSv(clientX, clientY) {
    const rect = svRef.current?.getBoundingClientRect();
    if (!rect) return;
    const s = clamp((clientX - rect.left) / rect.width, 0, 1);
    const v = clamp(1 - (clientY - rect.top) / rect.height, 0, 1);
    emit({ ...hsv, s, v });
  }

  function onSvPointerDown(event) {
    event.preventDefault();
    updateFromSv(event.clientX, event.clientY);
    event.currentTarget.setPointerCapture?.(event.pointerId);
  }

  function onSvPointerMove(event) {
    if (!event.currentTarget.hasPointerCapture?.(event.pointerId)) return;
    updateFromSv(event.clientX, event.clientY);
  }

  function onSvKeyDown(event) {
    const step = event.shiftKey ? 0.05 : 0.01;
    let next = null;
    if (event.key === 'ArrowLeft') next = { ...hsv, s: clamp(hsv.s - step, 0, 1) };
    if (event.key === 'ArrowRight') next = { ...hsv, s: clamp(hsv.s + step, 0, 1) };
    if (event.key === 'ArrowUp') next = { ...hsv, v: clamp(hsv.v + step, 0, 1) };
    if (event.key === 'ArrowDown') next = { ...hsv, v: clamp(hsv.v - step, 0, 1) };
    if (!next) return;
    event.preventDefault();
    emit(next);
  }

  function openEyeDropperFallback() {
    setEyeDropper({ phase: 'capturing', capture: null, error: '' });
    sendCommand('eyedropper.capture')
      .then((payload) => {
        const capture = captureFromPayload(payload);
        if (!capture) throw new Error('The screen snapshot response was invalid.');
        setEyeDropper({ phase: 'picking', capture, error: '' });
      })
      .catch((failure) => {
        setEyeDropper({ phase: 'error', capture: null, error: failure.message || 'Screen capture failed.' });
      });
  }

  async function pickWithEyedropper() {
    if (eyeDropper) return;
    if (hasEyeDropper) {
      try {
        const picker = new window.EyeDropper();
        const result = await picker.open();
        const picked = normalizeHexInput(result?.sRGBHex);
        if (picked) onChange(token, picked);
      } catch {
        // User canceled or browser rejected the request.
      }
      return;
    }

    // No native API: pick from a one-shot frozen screen snapshot instead.
    openEyeDropperFallback();
  }

  async function sampleFromPreview(event) {
    if (!eyeDropper?.capture) return;
    const image = event.currentTarget;
    const input = sampleInputFromPoint(
      eyeDropper.capture,
      image.getBoundingClientRect(),
      image.naturalWidth,
      image.naturalHeight,
      event.clientX,
      event.clientY,
    );
    if (!input) return;

    try {
      const payload = await sendCommand('eyedropper.sampleAt', input);
      const picked = normalizeHexInput(colorFromSamplePayload(payload));
      if (picked) onChange(token, picked);
      setEyeDropper(null);
    } catch (failure) {
      setEyeDropper({
        ...eyeDropper,
        phase: 'error',
        error: failure.message || 'Sampling the snapshot failed.',
      });
    }
  }

  const hueColor = hsvToHex(hsv.h, 1, 1);
  const svStyle = {
    background: `linear-gradient(to top, #000, rgba(0,0,0,0)), linear-gradient(to right, #fff, ${hueColor})`,
  };
  const svThumbStyle = {
    left: `${hsv.s * 100}%`,
    top: `${(1 - hsv.v) * 100}%`,
  };
  const hasEyeDropper = nativeEyeDropperAvailable();

  return (
    <div className="color-picker" aria-label={`${token} color picker`}>
      <div
        ref={svRef}
        className="color-picker-sv"
        style={svStyle}
        role="slider"
        tabIndex={0}
        aria-label={`${token} saturation and value`}
        aria-valuetext={`saturation ${Math.round(hsv.s * 100)} percent, value ${Math.round(hsv.v * 100)} percent`}
        onPointerDown={onSvPointerDown}
        onPointerMove={onSvPointerMove}
        onKeyDown={onSvKeyDown}
      >
        <span className="color-picker-sv-thumb" style={svThumbStyle} />
      </div>

      <div className="color-picker-side">
        <label className="color-picker-slider-label" htmlFor={`${id}-hue`}>
          Hue
          <input
            id={`${id}-hue`}
            className="color-picker-hue"
            type="range"
            min="0"
            max="360"
            value={Math.round(hsv.h)}
            aria-label={`${token} hue`}
            onChange={(event) => emit({ ...hsv, h: Number(event.target.value) })}
          />
        </label>

        <div className="color-picker-controls">
          <label className="color-picker-hex-label" htmlFor={`${id}-hex`}>
            Hex
            <input
              id={`${id}-hex`}
              className="color-picker-hex"
              type="text"
              value={hexDraft}
              spellCheck="false"
              placeholder="#RRGGBB"
              aria-label={`${token} hex value`}
              onFocus={() => setHexFocused(true)}
              onBlur={() => {
                setHexFocused(false);
                setHexDraft(normalized);
              }}
              onChange={(event) => {
                const next = event.target.value;
                setHexDraft(next);
                const normalizedInput = normalizeHexInput(next);
                if (normalizedInput) onChange(token, normalizedInput);
              }}
            />
          </label>
          <button
            type="button"
            className="color-picker-eyedropper"
            aria-label={`${token} eyedropper`}
            disabled={eyeDropper?.phase === 'capturing'}
            title={hasEyeDropper ? 'Pick a color from the screen' : 'Pick a color from a screen snapshot'}
            onClick={pickWithEyedropper}
          >
            {eyeDropper?.phase === 'capturing' ? 'Capturing' : 'Eyedropper'}
          </button>
        </div>
      </div>

      {eyeDropper && (
        <div className="color-picker-eyedropper-overlay">
          <div
            className="color-picker-eyedropper-modal"
            role="dialog"
            aria-label={`${token} eyedropper snapshot`}
          >
            <div className="color-picker-eyedropper-header">
              <span>Click the color to sample</span>
              <button
                type="button"
                className="color-picker-eyedropper-close"
                aria-label="Close eyedropper snapshot"
                onClick={() => setEyeDropper(null)}
              >
                ×
              </button>
            </div>
            {eyeDropper.capture ? (
              <img
                className="color-picker-eyedropper-preview"
                src={previewDataUri(eyeDropper.capture)}
                alt="Frozen screen snapshot to pick a color from"
                onPointerDown={sampleFromPreview}
              />
            ) : (
              <p className="color-picker-eyedropper-note">
                {eyeDropper.error || 'Capturing the screen…'}
              </p>
            )}
            {eyeDropper.phase === 'error' && (
              <button
                type="button"
                className="color-picker-eyedropper-retry"
                onClick={openEyeDropperFallback}
              >
                Capture again
              </button>
            )}
            <p className="color-picker-eyedropper-note">
              The snapshot is frozen when captured; sampling it never moves the
              mouse. Esc cancels.
            </p>
          </div>
        </div>
      )}
    </div>
  );
}
