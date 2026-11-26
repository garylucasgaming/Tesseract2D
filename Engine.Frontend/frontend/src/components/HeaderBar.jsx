const MENUS = ['File', 'Edit', 'Project', 'Tools', 'View', 'Preferences', 'Help'];

export default function HeaderBar() {
  return (
    <header className="header-bar panel-edge">
      <div className="brand-lockup">
        <span className="brand-mark" aria-hidden="true" />
        <div>
          <div className="brand-title">TESSERACT<span>2D</span></div>
          <div className="brand-subtitle">FRONTEND FOUNDATION · NOT CONNECTED</div>
        </div>
      </div>

      <nav className="menu-row" aria-label="Editor menu">
        {MENUS.map((menu) => (
          <button className="menu-button" key={menu} type="button">
            {menu}
          </button>
        ))}
      </nav>

      <div className="header-status">
        <span className="status-dot" />
        <span>NATIVE VIEWPORT ONLINE</span>
      </div>
    </header>
  );
}
