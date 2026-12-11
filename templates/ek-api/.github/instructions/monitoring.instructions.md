---
applyTo: "monitoring/**"
---

# AGENTS.md: monitoring

Rules for the monitoring stack. The root `AGENTS.md` still applies.

- Never map `/metrics` on the main port or publish port 9464.
- Change an alert in `monitoring/prometheus/alerts.yml` together with its test in
  `monitoring/prometheus/alerts.test.yml`. Alert on what users notice (errors, latency, readiness),
  not on causes such as CPU.
- A new metric name in code needs no change here unless an alert or dashboard uses it. See
  `docs/monitoring.md`.
