// k6 load test for the API: https://grafana.com/docs/k6/latest/
//   k6 run loadtest/api.js
//   docker run --rm -i --network host grafana/k6:2.4.0 run - < loadtest/api.js
// It measures the health check and, signed in, the caller's profile. Add a group for each feature
// you build, with the requests its clients make most.
// Settings come from environment variables (k6 run -e NAME=value, or docker run -e NAME=value):
//   BASE_URL   the API, http://localhost:8080 by default
//   VUS        concurrent virtual users, 20 by default
//   DURATION   how long to keep the load up, 30s by default
//   TOKEN      a bearer access token. Without it, only the health check is measured.
// Turn rate limiting off for the API under test (RATE_LIMITING_ENABLED=false in compose), or the
// limit, not the API, is what gets measured. See docs/load-testing.md.
import http from 'k6/http';
import { check, group } from 'k6';

const baseUrl = __ENV.BASE_URL || 'http://localhost:8080';
const auth = __ENV.TOKEN ? { Authorization: `Bearer ${__ENV.TOKEN}` } : null;
const headers = { 'Content-Type': 'application/json', ...(auth || {}) };

export const options = {
  scenarios: {
    api: {
      executor: 'constant-vus',
      vus: Number(__ENV.VUS || 20),
      duration: __ENV.DURATION || '30s',
    },
  },
  // The run fails when these are not met, so CI fails on a regression.
  thresholds: {
    http_req_failed: ['rate<0.01'],
    http_req_duration: ['p(95)<500'],
    checks: ['rate>0.99'],
  },
};

export function setup() {
  const ready = http.get(`${baseUrl}/health/ready`);
  if (ready.status !== 200) {
    throw new Error(`${baseUrl}/health/ready answered ${ready.status}; start the API first.`);
  }
  if (!auth) {
    console.warn('No TOKEN: measuring the health check only.');
  }
}

export default function () {
  if (!auth) {
    check(http.get(`${baseUrl}/health/ready`), { 'ready answers 200': (r) => r.status === 200 });
    return;
  }

  group('health and profile', () => {
    check(http.get(`${baseUrl}/health/ready`, { tags: { name: 'GET /health/ready' } }), { 'ready answers 200': (r) => r.status === 200 });
    check(http.get(`${baseUrl}/v1/me`, { headers, tags: { name: 'GET /v1/me' } }), { 'profile answers 200': (r) => r.status === 200 });
  });
}
