import { useEffect, useState } from 'react';
import { sendMessage, subscribeMessages } from './bridge.js';

// MouseEvent.screenX/Y are reported in CSS pixels; Win32 window coordinates are
// physical pixels, so scaled displays need the devicePixelRatio correction.
function screenPoint(event) {
  const scale = window.devicePixelRatio || 1;
  return {
    x: Math.round(event.screenX * scale),
    y: Math.round(event.screenY * scale),
  };
}

function sendWindowControl(action, extra = {}) {
  sendMessage({ type: 'window-control', action, ...extra });
}

/**
 * Header drag surface. Photino's message loop hands the pointer to the native
 * HTCAPTION move loop, so no pointermove tracking is needed on the web side.
 */
export function beginWindowDrag(event) {
  if (event.button !== 0) return;
  if (event.target.closest('button, input, select, textarea, a, [data-window-no-drag]')) return;

  event.preventDefault();
  sendWindowControl('drag');
}

/**
 * Tool-window header drag driven by pointer capture instead of the OS move
 * loop. The page keeps receiving pointer events across native windows, so
 * releasing over the editor shell can report the drop point back to the host
 * (window-drag-end) and switch the tool into its docked DOM host.
 */
export function beginToolWindowDrag(event) {
  if (event.button !== 0) return;
  if (event.target.closest('button, input, select, textarea, a, [data-window-no-drag]')) return;

  event.preventDefault();
  event.stopPropagation();

  const surface = event.currentTarget;
  const pointerId = event.pointerId;
  const start = screenPoint(event);
  sendWindowControl('move-drag', { phase: 'start', x: start.x, y: start.y });

  let frame = 0;
  let latest = start;

  const flush = () => {
    frame = 0;
    sendWindowControl('move-drag', { phase: 'move', x: latest.x, y: latest.y });
  };

  const onMove = (moveEvent) => {
    latest = screenPoint(moveEvent);
    if (!frame) frame = requestAnimationFrame(flush);
  };

  const finish = (upEvent, applyFinal) => {
    if (frame) {
      cancelAnimationFrame(frame);
      frame = 0;
    }

    if (applyFinal) {
      const final = screenPoint(upEvent);
      sendWindowControl('move-drag', { phase: 'move', x: final.x, y: final.y });
      sendWindowControl('move-drag', { phase: 'end', x: final.x, y: final.y });
    } else {
      sendWindowControl('move-drag', { phase: 'end', x: start.x, y: start.y });
    }

    surface.removeEventListener('pointermove', onMove);
    surface.removeEventListener('pointerup', onUp);
    surface.removeEventListener('pointercancel', onCancel);

    if (surface.hasPointerCapture?.(pointerId)) {
      surface.releasePointerCapture(pointerId);
    }
  };

  const onUp = (upEvent) => finish(upEvent, true);
  const onCancel = () => finish(event, false);

  surface.setPointerCapture?.(pointerId);
  surface.addEventListener('pointermove', onMove);
  surface.addEventListener('pointerup', onUp);
  surface.addEventListener('pointercancel', onCancel);
}

export function minimizeWindow() {
  sendWindowControl('minimize');
}

export function toggleMaximizeWindow() {
  sendWindowControl('maximize');
}

export function closeWindow() {
  sendWindowControl('close');
}

/**
 * Lift the window above its sibling tool windows without moving or resizing
 * it. Wired on tool-window headers: clicking a partly covered tool raises it
 * deterministically instead of relying on the webview's native activation.
 * DOM content still can never overlay a native window.
 */
export function raiseWindow(event) {
  if (event?.button !== 0) return;
  sendWindowControl('raise');
}

/**
 * Edge/corner resize driven by absolute screen coordinates. The native side
 * snapshots the start rectangle, so only pointer positions cross the bridge.
 * requestAnimationFrame coalesces bursts of pointermove events.
 */
export function startEdgeResize(event, edge) {
  if (event.button !== 0) return;

  event.preventDefault();
  event.stopPropagation();

  const grip = event.currentTarget;
  const pointerId = event.pointerId;
  const start = screenPoint(event);
  sendWindowControl('resize', { phase: 'start', edge, x: start.x, y: start.y });

  let frame = 0;
  let latest = start;

  const flush = () => {
    frame = 0;
    sendWindowControl('resize', { phase: 'move', x: latest.x, y: latest.y });
  };

  const onMove = (moveEvent) => {
    latest = screenPoint(moveEvent);
    if (!frame) frame = requestAnimationFrame(flush);
  };

  const finish = (upEvent, applyFinal) => {
    if (frame) {
      cancelAnimationFrame(frame);
      frame = 0;
    }

    if (applyFinal) {
      const final = screenPoint(upEvent);
      sendWindowControl('resize', { phase: 'move', x: final.x, y: final.y });
    }

    sendWindowControl('resize', { phase: 'end' });

    grip.removeEventListener('pointermove', onMove);
    grip.removeEventListener('pointerup', onUp);
    grip.removeEventListener('pointercancel', onCancel);

    if (grip.hasPointerCapture?.(pointerId)) {
      grip.releasePointerCapture(pointerId);
    }
  };

  const onUp = (upEvent) => finish(upEvent, true);
  const onCancel = () => finish(event, false);

  grip.setPointerCapture?.(pointerId);
  grip.addEventListener('pointermove', onMove);
  grip.addEventListener('pointerup', onUp);
  grip.addEventListener('pointercancel', onCancel);
}

/**
 * Tracks the maximized state reported by the native window so the maximize
 * button can swap between the maximize and restore glyphs.
 */
export function useWindowMaximized() {
  const [maximized, setMaximized] = useState(false);

  useEffect(() => {
    let active = true;
    const stop = subscribeMessages((envelope) => {
      if (!active || envelope?.type !== 'window-state') return;
      setMaximized(Boolean(envelope.maximized));
    });

    sendWindowControl('state');
    return () => {
      active = false;
      stop();
    };
  }, []);

  return maximized;
}
