export default function ToolPlaceholder({ id, title, reason }) {
  return (
    <section className="panel tool-placeholder">
      <span className="panel-kicker">PLACEHOLDER</span>
      <h2>{title || 'Unknown tool'}</h2>
      <p className="muted">{reason || 'This tool has no native content yet.'}</p>
      <span className="micro-label cyan">ID · {id || 'none'}</span>
    </section>
  );
}
