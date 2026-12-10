# Infrastructure as code: one Hetzner Cloud server

`deploy/tofu` is an [OpenTofu](https://opentofu.org) recipe (MPL-2.0) that creates everything the
app needs to run in production on one Hetzner Cloud server, in one `tofu apply`:

```text
client --HTTPS--> Traefik (k3s, Let's Encrypt) --> api pods --> db-rw (CloudNativePG)
                                                                  |
                                                     Hetzner volume (PostgreSQL's files)
```

- A server (`cx23` by default: 2 vCPU, 4 GB, about €4 a month) with a fixed IPv4 address, your SSH
  key and a firewall: SSH and the Kubernetes API only from `admin_cidrs`, HTTP and HTTPS from anyone.
- A volume for PostgreSQL's files, kept when the server is replaced (`prevent_destroy`).
- On first boot (cloud-init): [k3s](https://k3s.io) (a small certified Kubernetes, with secrets
  encrypted at rest), [CloudNativePG](https://cloudnative-pg.io) with one PostgreSQL 18 cluster on
  the volume, a Secret with the app's settings and its connection string, and the app's Helm chart
  from GHCR. Traefik, which k3s bundles, gets the certificate for your domain from Let's Encrypt.

One server is one point of failure: it fits a product's first year, a side project or a staging
environment. When you outgrow it, the same chart moves to a managed cluster (see
[kubernetes.md](kubernetes.md)); only this recipe stays behind.

## Before the first apply

1. Tag a release (`git tag v1.0.0 && git push origin v1.0.0`), so the Container workflow publishes
   the images and the chart to GHCR.
2. A Hetzner Cloud project and an API token with read and write access.
3. A GitHub token with `read:packages`, unless you made the images and chart public.
4. OpenTofu 1.10 or later.

```bash
cd deploy/tofu
cp terraform.tfvars.example terraform.tfvars   # fill it in; git ignores it
export TF_VAR_hcloud_token=...
export TF_VAR_registry_token=...
tofu init
tofu apply
```

Then point your domain's DNS A record at the `ipv4_address` output. The certificate is issued once
DNS resolves; follow the first boot with the command in the `bootstrap_log` output.

## Settings and secrets

The PostgreSQL password is generated on the server and goes straight into the app's Secret. Every
other setting the app needs (email, file storage, payment keys; `values.yaml` in the chart lists
them) goes in `app_settings`, a map of environment variables:

```hcl
app_settings = {
  Email__FromAddress = "noreply@example.com"
}
```

Set secret ones through `TF_VAR_app_settings` rather than in the file. They reach the server in the
server's cloud-init user data, which Hetzner keeps with the server and which root on the server can
read; the bootstrap writes them into a Kubernetes Secret and deletes its copy. Anyone with your
Hetzner token can read user data, so treat that token like the secrets themselves. Your state file
also holds them: keep it in an encrypted remote backend (OpenTofu can encrypt state itself), not in git.

Changing `app_settings` later does not replace the server (user data only runs on first boot).
Change the Secret with `kubectl` instead (see the `kubeconfig` output) and restart the pods.

## Updating the app

The chart is installed by k3s's own Helm controller, from a `HelmChart` resource named like the
server (`name`, `ek-app-slug` by default) in `kube-system`. To deploy a new release, change its
version there:

```bash
kubectl -n kube-system patch helmchart ek-app-slug --type merge -p '{"spec":{"version":"1.1.0"}}'
```

Migrations run first, as with any install of the chart. The image tag follows the chart's version.

## Backups

The volume survives a lost server, not a deleted volume or a bad migration. Set up CloudNativePG's
backups to object storage (Hetzner Object Storage or any S3) with point-in-time recovery: see
CloudNativePG's [backup guide](https://cloudnative-pg.io/documentation/current/backup/). Until
then, a nightly `pg_dump` through `kubectl exec` is the minimum.

## What it doesn't run

Only PostgreSQL runs next to the app. Other services the app is configured for (a cache, a message
broker, file storage, email) are outside this recipe: use managed ones and put their addresses in
`app_settings`, or run them in the cluster with their own charts or operators.

## Tearing down

`tofu destroy` deletes the server but stops at the volume (`prevent_destroy`), so the database
isn't lost by accident. Remove that line in `main.tf` first if you really mean it.
