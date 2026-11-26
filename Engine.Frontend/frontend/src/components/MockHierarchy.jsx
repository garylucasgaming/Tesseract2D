const NODES = [
  { name: 'Main.scene', depth: 0, icon: '◆', active: true },
  { name: 'Player', depth: 1, icon: '▣' },
  { name: 'SpriteRenderer', depth: 2, icon: '◧' },
  { name: 'BoxCollider2D', depth: 2, icon: '◇' },
  { name: 'CameraRig', depth: 1, icon: '◎' },
  { name: 'Canvas', depth: 1, icon: '▤' },
  { name: 'HUDTheme', depth: 2, icon: '▥' },
];

export default function MockHierarchy() {
  return (
    <section className="panel hierarchy-panel">
      <div className="panel-header">
        <span className="panel-kicker">SCENE</span>
        <h2>HIERARCHY</h2>
      </div>
      <div className="tree-list">
        {NODES.map((node) => (
          <div
            className={`tree-row${node.active ? ' active' : ''}`}
            key={node.name}
            style={{ paddingLeft: `${12 + node.depth * 16}px` }}
          >
            <span className="tree-icon">{node.icon}</span>
            <span>{node.name}</span>
          </div>
        ))}
      </div>
      <div className="panel-footer">
        <span>7 OBJECTS</span>
        <span className="muted">MOCK DATA</span>
      </div>
    </section>
  );
}
