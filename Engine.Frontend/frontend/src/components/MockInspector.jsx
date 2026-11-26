const FIELDS = [
  { label: 'POSITION X', value: '128.00' },
  { label: 'POSITION Y', value: '64.00' },
  { label: 'SCALE', value: '1.25' },
  { label: 'ORDER', value: '12' },
];

const DIALS = [
  { label: 'ROTATION', value: 72 },
  { label: 'ALPHA', value: 88 },
  { label: 'GLOW', value: 54 },
];

function Dial({ label, value }) {
  return (
    <div className="dial-block">
      <div
        className="dial-ring"
        style={{ '--dial-angle': `${(value / 100) * 300 - 150}deg` }}
      >
        <span className="dial-pip" />
        <span className="dial-value">{value}</span>
      </div>
      <span className="micro-label">{label}</span>
    </div>
  );
}

export default function MockInspector() {
  return (
    <section className="panel inspector-panel">
      <div className="panel-header">
        <span className="panel-kicker">SELECTION</span>
        <h2>INSPECTOR</h2>
      </div>

      <div className="inspector-title">
        <span className="selection-icon">◧</span>
        <div>
          <strong>Player</strong>
          <span className="muted">TRANSFORM · SPRITE</span>
        </div>
      </div>

      <div className="field-grid">
        {FIELDS.map((field) => (
          <label className="field" key={field.label}>
            <span className="micro-label">{field.label}</span>
            <span className="field-value">{field.value}</span>
          </label>
        ))}
      </div>

      <div className="slider-block">
        <span className="micro-label">EMISSION STRENGTH</span>
        <div className="slider-track">
          <span className="slider-fill" />
          <span className="slider-knob" />
        </div>
      </div>

      <div className="dial-row">
        {DIALS.map((dial) => (
          <Dial key={dial.label} {...dial} />
        ))}
      </div>

      <div className="inspector-component panel-edge">
        <span className="micro-label accent">SpriteRenderer</span>
        <span className="muted">Assets/Player/idle.png</span>
      </div>
    </section>
  );
}
