import './style.css';

// The app and the API share an origin, so calls use plain paths: no base URL, no CORS.
// Call your own endpoints the same way, for example fetch('/v1/orders').
const status = document.querySelector<HTMLParagraphElement>('#status');

async function checkApi(): Promise<void> {
  if (!status) {
    return;
  }

  try {
    const response = await fetch('/health/ready', { headers: { Accept: 'application/json' } });
    status.textContent = response.ok ? 'The API is up and ready.' : `The API answered ${response.status}.`;
    status.dataset.state = response.ok ? 'ok' : 'error';
  } catch {
    status.textContent = 'The API did not answer. Is it running?';
    status.dataset.state = 'error';
  }
}

void checkApi();
