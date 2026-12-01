import { useEffect, useState } from 'react';

export default function FpsCounter() {
  const [fps, setFps] = useState(0);

  useEffect(() => {
    let frame = 0;
    let frames = 0;
    let last = performance.now();

    const tick = (now) => {
      frames += 1;
      const elapsed = now - last;
      if (elapsed >= 500) {
        setFps(Math.round((frames * 1000) / elapsed));
        frames = 0;
        last = now;
      }
      frame = requestAnimationFrame(tick);
    };

    frame = requestAnimationFrame(tick);
    return () => cancelAnimationFrame(frame);
  }, []);

  return (
    <div className="fps-counter" aria-live="polite" aria-label="Frames per second">
      <strong>{fps}</strong>
      <span>FPS</span>
    </div>
  );
}
