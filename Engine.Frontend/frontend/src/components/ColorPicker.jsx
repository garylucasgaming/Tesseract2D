import { useEffect, useId, useRef, useState } from 'react';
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

  useEffect(() => {
    if (!hexFocused) setHexDraft(normalized);
  }, [hexFocused, normalized]);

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

  async function pickWithEyedropper() {
    if (typeof window === 'undefined' || !window.EyeDropper) return;
    try {
      const picker = new window.EyeDropper();
      const result = await picker.open();
      const picked = normalizeHexInput(result?.sRGBHex);
      if (picked) onChange(token, picked);
    } catch {
      // User canceled or browser rejected the request.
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
  const hasEyeDropper = typeof window !== 'undefined' && typeof window.EyeDropper === 'function';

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
            disabled={!hasEyeDropper}
            title={hasEyeDropper ? 'Pick a color from the screen' : 'EyeDropper unavailable in this environment'}
            onClick={pickWithEyedropper}
          >
            Eyedropper
          </button>
        </div>
      </div>
    </div>
  );
}
