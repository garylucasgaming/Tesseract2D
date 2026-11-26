const LINES = [
  { time: '00:00:01.024', kind: 'info', text: 'Frontend shell initialized.' },
  { time: '00:00:01.087', kind: 'cyan', text: 'Native viewport slot discovered.' },
  { time: '00:00:01.092', kind: 'warn', text: 'Tool registry not loaded (foundation spike).' },
  { time: '00:00:01.118', kind: 'info', text: 'Theme tokens synced to C# viewport.' },
];

export default function MockConsole() {
  return (
    <section className="panel console-panel">
      <div className="panel-header inline">
        <div>
          <span className="panel-kicker">OUTPUT</span>
          <h2>CONSOLE</h2>
        </div>
        <span className="console-filter">ALL · INFO · WARN · ERROR</span>
      </div>
      <div className="console-lines">
        {LINES.map((line) => (
          <div className="console-line" key={line.time + line.text}>
            <span className="console-time">{line.time}</span>
            <span className={`console-kind ${line.kind}`}>●</span>
            <span>{line.text}</span>
          </div>
        ))}
      </div>
      <div className="waveform" aria-hidden="true">
        {Array.from({ length: 96 }, (_, index) => (
          <span
            className={`wave-tick${index % 7 === 0 ? ' strong' : ''}`}
            key={index}
            style={{ height: `${4 + ((index * 13) % 17)}px` }}
          />
        ))}
      </div>
    </section>
  );
}
