const BARS = [38, 64, 82, 46, 91, 55, 73, 29, 86, 68, 44, 78, 52, 94, 61, 35];

export default function MockMeters() {
  return (
    <section className="panel meters-panel">
      <div className="panel-header inline">
        <div>
          <span className="panel-kicker">TELEMETRY</span>
          <h2>METERS</h2>
        </div>
        <span className="meter-rate cyan">60 FPS</span>
      </div>
      <div className="meter-bars">
        {BARS.map((height, index) => (
          <span className="meter-bar" key={index} style={{ height: `${height}%` }} />
        ))}
      </div>
      <div className="meter-readout">
        <span>FRAME 6.72ms</span>
        <span>DRAW 142</span>
        <span>MEM 48MB</span>
      </div>
    </section>
  );
}
