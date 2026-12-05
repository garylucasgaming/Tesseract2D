import { StrictMode } from 'react';
import { createRoot } from 'react-dom/client';
import App from './App.jsx';
import { installDiagnostics } from './diagnostics';
import './generated/theme.css';
import './styles.css';

installDiagnostics();

createRoot(document.getElementById('root')).render(
  <StrictMode>
    <App />
  </StrictMode>,
);
