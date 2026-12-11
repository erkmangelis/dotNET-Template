---
applyTo: "deploy/**"
---

# AGENTS.md: deployment

Rules for the deployment files. The root `AGENTS.md` still applies. Never apply these to a real
cluster or cloud account unless the person you work for asked for it.

## Helm chart (`deploy/helm/`)

- The chart never holds secrets: settings come from the Secret named in `existingSecret`. A new
  setting the app needs in production goes in the `values.yaml` comment that lists the Secret's keys.
- Pods stay restricted (non-root, read-only root filesystem); a folder the app writes to needs an
  `emptyDir` in the deployment.
- Databases and other backing services stay outside the chart.
- Run `helm lint --strict` after changing the chart, and `bash scripts/kind-deploy.sh` to install it
  on a local kind cluster as CI does. See `docs/kubernetes.md`.
<!--#if (UseIac) -->

## OpenTofu (`deploy/tofu/`)

- Run `tofu fmt` and `tofu validate` after a change. `tofu apply` creates servers that cost money:
  only the person you work for runs it.
- Cloud-init only bootstraps the server; anything that changes later belongs in the chart.
- Never commit `terraform.tfvars` or state files. See `docs/infrastructure.md`.
<!--#endif -->
