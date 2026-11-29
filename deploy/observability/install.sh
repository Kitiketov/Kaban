#!/usr/bin/env bash
set -euo pipefail
ROOT="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
source "$ROOT/versions.sh"
NAMESPACE="${OBSERVABILITY_NAMESPACE:-monitoring}"
echo "Installing into context: $(kubectl config current-context), namespace: $NAMESPACE"
kubectl -n "$NAMESPACE" get secret grafana-admin >/dev/null || {
  echo "Create secret grafana-admin in namespace $NAMESPACE first (see docs/OBSERVABILITY.md)." >&2
  exit 1
}
deploy() {
  local release="$1" chart="$2" version="$3"
  shift 3
  helm upgrade --install "$release" "$chart" --version "$version" \
    --namespace "$NAMESPACE" --create-namespace \
    -f "$ROOT/values/$release.yaml" "$@" --wait --timeout 10m
}
helm repo add grafana-community https://grafana-community.github.io/helm-charts
helm repo add grafana https://grafana.github.io/helm-charts
helm repo add prometheus-community https://prometheus-community.github.io/helm-charts
helm repo update
deploy prometheus prometheus-community/prometheus "$PROMETHEUS_CHART_VERSION"
deploy loki grafana-community/loki "$LOKI_CHART_VERSION"
deploy tempo grafana-community/tempo "$TEMPO_CHART_VERSION"
deploy alloy grafana/alloy "$ALLOY_CHART_VERSION"
kubectl create configmap kaban-grafana-dashboard \
  --namespace "$NAMESPACE" \
  --from-file=kaban.json="$ROOT/dashboards/kaban.json" \
  --dry-run=client -o yaml | kubectl apply -f -
grafana_args=()
if [[ -n "${GRAFANA_ROOT_URL:-}" ]]; then
  grafana_args+=(--set-string "env.GF_SERVER_ROOT_URL=$GRAFANA_ROOT_URL")
fi
deploy grafana grafana-community/grafana "$GRAFANA_CHART_VERSION" "${grafana_args[@]}"
kubectl rollout restart deployment/grafana --namespace "$NAMESPACE"
kubectl rollout status deployment/grafana --namespace "$NAMESPACE" --timeout=10m
