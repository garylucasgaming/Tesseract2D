import { useEffect, useRef } from 'react';
import HeaderBar from './components/HeaderBar.jsx';
import MockHierarchy from './components/MockHierarchy.jsx';
import MockInspector from './components/MockInspector.jsx';
import MockConsole from './components/MockConsole.jsx';
import MockMeters from './components/MockMeters.jsx';

export default function App() {
  const slotRef = useRef(null);

  useEffect(() => {
    const slot = slotRef.current;
    if (!slot) return undefined;

    let lastPayload = '';

    const reportSlot = () => {
      const rect = slot.getBoundingClientRect();
      const payload = JSON.stringify({
        type: 'viewport-slot',
        x: Math.round(rect.left),
        y: Math.round(rect.top),
        width: Math.round(rect.width),
        height: Math.round(rect.height),
      });

      if (payload !== lastPayload) {
        lastPayload = payload;
        window.external?.sendMessage?.(payload);
      }
    };

    const receiveFromHost = (message) => {
      try {
        const payload = JSON.parse(message);
        if (payload?.type === 'request-viewport-slot') reportSlot();
      } catch {
        // Ignore host messages that are not JSON commands.
      }
    };

    window.addEventListener('load', reportSlot);
    window.addEventListener('resize', reportSlot);
    window.external?.receiveMessage?.(receiveFromHost);
    const observer = new ResizeObserver(reportSlot);
    observer.observe(slot);
    reportSlot();

    return () => {
      window.removeEventListener('load', reportSlot);
      window.removeEventListener('resize', reportSlot);
      observer.disconnect();
    };
  }, []);

  return (
    <div className="app-shell">
      <HeaderBar />

      <main className="workspace">
        <MockHierarchy />

        <section className="viewport-slot panel-edge" ref={slotRef} id="viewport-slot">
          <div className="viewport-crosshair" aria-hidden="true" />
          <div className="viewport-placeholder">
            <span className="micro-label cyan">NATIVE VIEWPORT SLOT</span>
            <strong>MONOGAME DESKTOPGL</strong>
            <span className="muted">Owned window follows this panel</span>
          </div>
          <div className="viewport-corner top-left" />
          <div className="viewport-corner top-right" />
          <div className="viewport-corner bottom-left" />
          <div className="viewport-corner bottom-right" />
        </section>

        <MockInspector />
      </main>

      <footer className="bottom-strip">
        <MockConsole />
        <MockMeters />
      </footer>
    </div>
  );
}
