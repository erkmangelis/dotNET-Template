#!/usr/bin/env bash
# Deploys the Helm chart to a throwaway kind cluster and checks it, as CI does: builds the images,
# runs the backing services from compose.yaml as pods with the same names (so the api's settings
# from compose work unchanged), installs the chart and runs `helm test`. Needs docker, kind,
# kubectl, helm and python3. See docs/kubernetes.md.
#   bash scripts/kind-deploy.sh [--keep]
set -euo pipefail
cd "$(dirname "$0")/.."

CLUSTER=acme-notes-ci
RELEASE=acme-notes
NAMESPACE=app
IMAGE=acme-notes
TAG=ci
KEEP=false
[[ "${1:-}" == --keep ]] && KEEP=true

cleanup() {
  if [[ "$KEEP" == false ]]; then kind delete cluster --name "$CLUSTER" >/dev/null 2>&1 || true; fi
  rm -f .env.kind
}
trap cleanup EXIT

# Throwaway secrets for compose's required settings, as in CI.
{
  echo "POSTGRES_PASSWORD=$(openssl rand -hex 24)"
  echo "DATAPROTECTION_CERTIFICATE=$(bash scripts/dataprotection-certificate.sh)"
} > .env.kind

kind get clusters | grep -qx "$CLUSTER" || kind create cluster --name "$CLUSTER" --wait 2m

echo "Building the images"
docker build --target final -t "$IMAGE:$TAG" .
kind load docker-image "$IMAGE:$TAG" --name "$CLUSTER"
docker build --target migrator -t "$IMAGE-migrator:$TAG" .
kind load docker-image "$IMAGE-migrator:$TAG" --name "$CLUSTER"
docker build --target worker -t "$IMAGE-worker:$TAG" .
kind load docker-image "$IMAGE-worker:$TAG" --name "$CLUSTER"

kubectl create namespace "$NAMESPACE" --dry-run=client -o yaml | kubectl apply -f -

echo "Starting the backing services and the app's Secret from compose.yaml"
docker compose --env-file .env.kind config --format json | python3 -c '
import json, sys

config = json.load(sys.stdin)
services = config["services"]
documents = []

# The services the api waits for, and theirs, except the one-off setup job in compose (the chart has
# its own), through which the database comes in.
needed, seen, pending = set(), set(), ["api"]
while pending:
    for name in services[pending.pop()].get("depends_on") or {}:
        if name not in seen:
            seen.add(name)
            pending.append(name)
            if name != "migrate":
                needed.add(name)

for name in sorted(needed):
    service = services[name]
    ports = sorted({int(port["target"]) for port in service.get("ports", [])} | {int(port) for port in service.get("expose", [])})
    container = {
        "name": name,
        "image": service["image"],
        "env": [{"name": key, "value": str(value)} for key, value in (service.get("environment") or {}).items()],
        "ports": [{"containerPort": port} for port in ports],
    }
    if service.get("command"):
        container["args"] = service["command"]
    if service.get("entrypoint"):
        container["command"] = service["entrypoint"]
    labels = {"app": name}
    documents.append({"apiVersion": "apps/v1", "kind": "Deployment", "metadata": {"name": name},
        "spec": {"selector": {"matchLabels": labels}, "template": {"metadata": {"labels": labels},
            "spec": {"hostname": service.get("hostname", name), "containers": [container]}}}})
    documents.append({"apiVersion": "v1", "kind": "Service", "metadata": {"name": name},
        "spec": {"selector": labels, "ports": [{"name": f"p{port}", "port": port} for port in ports]}})

# The api'"'"'s settings, minus those the chart sets for Kubernetes.
skip = ("ASPNETCORE_HTTP_PORTS", "ForwardedHeaders__")
settings = {key: str(value) for key, value in (services["api"].get("environment") or {}).items() if not key.startswith(skip)}
documents.append({"apiVersion": "v1", "kind": "Secret", "metadata": {"name": "acme-notes"}, "type": "Opaque", "stringData": settings})
json.dump({"apiVersion": "v1", "kind": "List", "items": documents}, sys.stdout)
' | kubectl apply -n "$NAMESPACE" -f -
kubectl wait --for=condition=Available deployment --all -n "$NAMESPACE" --timeout=5m

echo "Installing the chart"
if ! helm upgrade --install "$RELEASE" deploy/helm/acme-notes -n "$NAMESPACE" --wait --timeout 10m \
  --set image.repository="$IMAGE" --set image.tag="$TAG" --set image.pullPolicy=Never; then
  kubectl get pods,jobs -n "$NAMESPACE"
  kubectl logs -n "$NAMESPACE" -l app.kubernetes.io/instance="$RELEASE" --all-containers --tail=100 || true
  exit 1
fi

echo "Testing the release"
helm test "$RELEASE" -n "$NAMESPACE" --logs
echo "The chart deployed and answered ready."
