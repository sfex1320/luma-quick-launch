import { createRoot } from 'react-dom/client';
import App from './App';
import './styles.css';

const root = createRoot(document.getElementById('root')!);
if (new URLSearchParams(location.search).get('view') === 'search') {
  void import('./components/SearchPanel').then(({ SearchPanel }) => root.render(<SearchPanel/>));
} else {
  root.render(<App/>);
}
