import { Component } from 'react';
import { sendCommand } from '../bridge.js';

// Keeps one broken tool window (or the shell) from becoming a blank screen
// with no trace. The error is forwarded into the backend log so it shows in
// the Console tool and the session file sink.
export default class ErrorBoundary extends Component {
  constructor(props) {
    super(props);
    this.state = { error: null };
  }

  static getDerivedStateFromError(error) {
    return { error };
  }

  componentDidCatch(error) {
    sendCommand('log.client.append', {
      severity: 'error',
      source: 'frontend',
      message: `[react-boundary] ${error instanceof Error ? (error.stack || error.message) : String(error)}`,
    }).catch(() => {});
  }

  render() {
    if (this.state.error) {
      return (
        <div className="route-fallback panel">
          <span className="panel-kicker">UI ERROR</span>
          <h2>This window hit an unexpected error</h2>
          <p className="muted">{String(this.state.error?.message || this.state.error)}</p>
        </div>
      );
    }

    return this.props.children;
  }
}
