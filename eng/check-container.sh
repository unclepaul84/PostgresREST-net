#!/usr/bin/env bash
set -euo pipefail

export POSTGRES_PASSWORD
POSTGRES_PASSWORD="$(openssl rand -hex 24)"
export POSTGRES_REST_PORT=0
project="postgresrest-validation-$(openssl rand -hex 6)"
cleanup() {
  docker compose -p "$project" logs
  docker compose -p "$project" down --volumes
}
trap cleanup EXIT
docker compose -p "$project" up --build --detach --wait --wait-timeout 120
api_address="$(docker compose -p "$project" port api 8080)"
curl --fail --retry 20 --retry-connrefused --retry-delay 1 \
  "http://$api_address/products" -o artifacts/container-rows.json
python3 -c 'import json; assert json.load(open("artifacts/container-rows.json")) == []'
curl --fail -H 'Content-Type: application/json' -d '{}' \
  "http://$api_address/_fn/product_count" -o artifacts/container-function.json
python3 -c 'import json; assert json.load(open("artifacts/container-function.json")) == [{"result": 0}]'
