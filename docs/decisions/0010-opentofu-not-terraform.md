# 0010. OpenTofu, not Terraform

- Date: 2026-12-10
- Status: accepted
- Why, at length: [r11c-api-styles-and-deployment.md](../learning/r11c-api-styles-and-deployment.md)

## Context

Terraform moved to the Business Source Licence in 2023.

## Decision

`--iac hetzner` is an OpenTofu (MPL-2.0) recipe: one Hetzner Cloud server with k3s, CloudNativePG and the Helm chart.

## Consequences

Terraform users can still run most of it; providers come from the OpenTofu registry.
