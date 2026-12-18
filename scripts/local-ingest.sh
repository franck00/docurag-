#!/usr/bin/env bash
# Stack Docker locale : pousse corpus/**/*.pdf dans Azurite puis simule l'événement Event Grid
# « BlobCreated » en appelant le webhook de la Function d'ingestion (Event Grid n'a pas
# d'émulateur). Équivalent local de scripts/upload-corpus.sh. Prérequis : docker compose up.
#
# Usage : ./scripts/local-ingest.sh [fichier.pdf relatif à corpus/ ...]   (défaut : tout corpus/)
set -euo pipefail

ROOT="$(cd "$(dirname "$0")/.." && pwd)"
CONTAINER="documents"
FUNCTION_URL="${FUNCTION_URL:-http://localhost:7071}"
FUNCTION_KEY="${FUNCTION_KEY:-local-dev-master-key}"
# Clé publique de développement d'Azurite (documentée) — ne donne accès qu'au conteneur local.
AZURITE_KEY="Eby8vdM02xNOcqFlqUwJPLlmEtlCDXJ1OUzFT50uSRZ6IFsuFq2UVErCz4I6tq/K1SZFPTOtr/KBHBeksoGMGw=="
# URL telle que la voient les conteneurs (le worker ne garde que conteneur + chemin).
BLOB_BASE="http://azurite:10000/devstoreaccount1/${CONTAINER}"

# az CLI local si présent (Azurite publié sur 127.0.0.1:10000), sinon l'image officielle
# branchée sur le réseau de la stack (Azurite joignable par son nom de service).
if command -v az >/dev/null 2>&1; then
  BLOB_HOST="127.0.0.1"
  CORPUS_DIR="${ROOT}/corpus"
  az_cli() { az "$@"; }
else
  BLOB_HOST="azurite"
  CORPUS_DIR="/corpus"
  NETWORK="${COMPOSE_NETWORK:-docurag_default}"
  az_cli() {
    docker run --rm --network "${NETWORK}" -v "${ROOT}/corpus:/corpus:ro" \
      mcr.microsoft.com/azure-cli:latest az "$@"
  }
fi
CONN="DefaultEndpointsProtocol=http;AccountName=devstoreaccount1;AccountKey=${AZURITE_KEY};BlobEndpoint=http://${BLOB_HOST}:10000/devstoreaccount1;"

urlencode() {
  # Octet par octet (LC_ALL=C) pour encoder correctement les caractères accentués en UTF-8.
  local LC_ALL=C s="$1" out="" c i
  for ((i = 0; i < ${#s}; i++)); do
    c="${s:i:1}"
    case "$c" in
      [a-zA-Z0-9.~_/-]) out+="$c" ;;
      *) out+=$(printf '%%%02X' "'$c") ;;
    esac
  done
  printf '%s' "$out"
}

az_cli storage container create --name "${CONTAINER}" \
  --connection-string "${CONN}" --only-show-errors >/dev/null

shopt -s globstar nullglob
if [[ $# -gt 0 ]]; then
  files=("$@")
else
  files=()
  for pdf in "${ROOT}"/corpus/**/*.pdf; do files+=("${pdf#"${ROOT}/corpus/"}"); done
fi

count=0
for rel in "${files[@]}"; do
  echo "→ ${rel}"
  az_cli storage blob upload --container-name "${CONTAINER}" --name "${rel}" --file "${CORPUS_DIR}/${rel}" \
    --connection-string "${CONN}" --overwrite true --only-show-errors >/dev/null

  blob_url="${BLOB_BASE}/$(urlencode "${rel}")"
  event=$(cat <<JSON
{"specversion":"1.0","type":"Microsoft.Storage.BlobCreated","source":"/local/azurite/devstoreaccount1","id":"$(date +%s%N)-${count}","time":"$(date -u +%Y-%m-%dT%H:%M:%SZ)","subject":"/blobServices/default/containers/${CONTAINER}/blobs/${rel}","datacontenttype":"application/json","data":{"api":"PutBlob","contentType":"application/pdf","blobType":"BlockBlob","url":"${blob_url}"}}
JSON
)
  curl -fsS -X POST "${FUNCTION_URL}/runtime/webhooks/EventGrid?functionName=IngestBlob&code=${FUNCTION_KEY}" \
    -H "aeg-event-type: Notification" \
    -H "Content-Type: application/cloudevents+json; charset=utf-8" \
    --data "${event}" >/dev/null
  count=$((count + 1))
done

echo "Terminé : ${count} PDF envoyés et mis en file. Suivi : docker compose logs -f worker"
