# Kubernetes with Helm

`deploy/helm/ek-app-slug` is a Helm chart for the app. It runs the same images the Container
workflow publishes, with settings from a Secret you create, so the chart itself never holds a password.

What it installs:

- The API as a Deployment (2 replicas), with liveness (`/health/live`) and readiness
  (`/health/ready`) probes, a Service, and optionally an Ingress, a HorizontalPodAutoscaler and a
  PodDisruptionBudget (on by default).
<!--#if (UseWorker) -->
- The worker as a Deployment of its own, from the `-worker` image.
<!--#endif -->
<!--#if (UseDatabase) -->
- The database migrations as a Job that runs before every install and upgrade (a Helm hook), from
  the `-migrator` image. If it fails, the release fails and the old pods keep running.
<!--#endif -->
<!--#if (UseGrpc) -->
- The gRPC port (8081) on the Service, marked as HTTP/2 (`appProtocol: kubernetes.io/h2c`), with
  an optional Ingress of its own.
<!--#endif -->
<!--#if (UseMonitoring) -->
- Optionally a ServiceMonitor, for clusters that run the Prometheus Operator.
<!--#endif -->
- A NetworkPolicy that only lets traffic in on the app's own ports.
- `helm test`: a pod that checks `/health/ready` through the Service.

Every pod runs as a non-root user with a read-only root filesystem, no privilege escalation, all
Linux capabilities dropped and the runtime's default seccomp profile: the "restricted" Pod Security
Standard. `/tmp` is a small writable `emptyDir`.

## What the cluster must provide

The chart runs the app, not its backing services.
<!--#if (UsePostgres) -->
PostgreSQL should be a managed database or an operator in the cluster (for example CloudNativePG),
not a pod the chart starts: a database needs backups, upgrades and failover that a chart for an API
can't give it.
<!--#elif (UseSqlServer) -->
SQL Server should be a managed database (Azure SQL) or run by your platform team, not a pod the
chart starts: a database needs backups, upgrades and failover that a chart for an API can't give it.
<!--#endif -->
Point the app at each service through the Secret below.

## Install

1. Create the namespace and the Secret. Its keys are the same settings as the `api` service's
   environment in `compose.yaml` (`values.yaml` lists the ones this project needs):

   ```bash
   kubectl create namespace app
   kubectl -n app create secret generic ek-app-slug --from-env-file=production.env
   ```

2. Pull access: the images are private on GHCR unless you make them public. Create a pull secret
   and name it in `imagePullSecrets`:

   ```bash
   kubectl -n app create secret docker-registry ghcr --docker-server=ghcr.io \
     --docker-username=<github user> --docker-password=<token with read:packages>
   ```

3. Write your own values file with what differs, for example:

   ```yaml
   image:
     repository: ghcr.io/your-org/ek-app-slug
     tag: "1.2.0"
   imagePullSecrets: [{ name: ghcr }]
   ingress:
     enabled: true
     className: nginx
     host: api.example.com
     annotations:
       cert-manager.io/cluster-issuer: letsencrypt
     tlsSecretName: api-tls
   ```

4. Install or upgrade, then test:

   ```bash
   helm upgrade --install ek-app-slug deploy/helm/ek-app-slug -n app -f my-values.yaml --wait
   helm test ek-app-slug -n app
   ```

The Container workflow also publishes the chart, versioned like the images, to
`oci://ghcr.io/<owner>/charts/ek-app-slug`, so a cluster can install a release without the code:
`helm upgrade --install ek-app-slug oci://ghcr.io/<owner>/charts/ek-app-slug --version 1.2.0 ...`.

## Settings

Settings that aren't secret go under `env` in the values file (`Section__Key: value`), for example
`RateLimiting__Enabled`. The API trusts `X-Forwarded-For` from `10.0.0.0/8`, the usual pod network,
so rate limits and logs see the caller's address; change `ForwardedHeaders__KnownNetworks__0` if
your cluster uses another range.
<!--#if (UseGrpc) -->

## gRPC through an ingress

gRPC needs HTTP/2 from the ingress to the pod. With ingress-nginx, turn on `ingress.grpc` with its
own host; its `backend-protocol: GRPC` annotation makes nginx speak HTTP/2 to port 8081. Clients
connect with TLS to that host on 443. Other controllers (Traefik, Envoy Gateway) read the Service
port's `appProtocol: kubernetes.io/h2c` instead. Inside the cluster, call
`ek-app-slug.app.svc:8081` directly.
<!--#endif -->

## Try it locally on kind

`scripts/kind-deploy.sh` does what the `kubernetes` CI job does: builds the images, starts a
throwaway [kind](https://kind.sigs.k8s.io) cluster, runs the backing services from `compose.yaml`
as pods with the same names (so the API's settings from compose work unchanged), creates the
Secret, installs the chart and runs `helm test`. It needs Docker, kind, kubectl, helm and python3.

```bash
bash scripts/kind-deploy.sh --keep      # keep the cluster afterwards
kubectl -n app port-forward svc/ek-app-slug 8080:80
```

Those backing-service pods are only for this test; they have no volumes and no backups.

## Scaling

Turn on `api.autoscaling` to add pods when average CPU passes 70% of the requests. The app keeps
no state in memory that another pod needs, and
<!--#if (UseRedis) -->
the cache is Redis-compatible and shared by every pod.
<!--#elif (UseCache) -->
each pod's in-memory cache is only a cache, so pods may briefly disagree until entries expire.
<!--#else -->
there is no in-process cache to keep in step.
<!--#endif -->
