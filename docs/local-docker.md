# Stack Docker locale (0 €)

`docker-compose.yml` fait tourner tout le pipeline sur une machine de développement, sans
compte Azure. Le **code est identique** à celui déployé sur Azure : seules les variables
d'environnement changent (connection strings des émulateurs, fournisseur de modèles).

## Topologie

```mermaid
flowchart TD
    SCRIPT["scripts/local-ingest.sh<br/>(hôte)"]

    subgraph NET["Réseau docker docurag_default"]
        AZ[("azurite<br/>:10000")]
        ING["ingestion<br/>Functions host :80 → 7071"]
        SBE[["servicebus<br/>émulateur :5672"]]
        SQL[("sqlserver<br/>stockage de l'émulateur")]
        COS[("cosmos<br/>émulateur vNext HTTPS :8081<br/>Data Explorer :1234")]
        OLL["ollama :11434<br/>bge-m3 · qwen2.5:3b"]
        INIT["ollama-init<br/>pull des modèles"]
        KEYS["functions-keys<br/>clé maître locale"]
        WRK["worker"]
        API["api :8080"]
    end

    SCRIPT -->|"1. upload PDF"| AZ
    SCRIPT -->|"2. CloudEvent BlobCreated<br/>webhook Event Grid"| ING
    KEYS -.-> ING
    ING -->|Pending| COS
    ING -->|DocumentMessage| SBE
    SBE --- SQL
    SBE --> WRK
    WRK -->|download| AZ
    WRK -->|embeddings| OLL
    WRK -->|chunks| COS
    INIT -.-> OLL
    API --> COS
    API --> OLL
    API -->|DLQ peek| SBE
```

## Correspondance Azure → local

| Azure | Local | Remarque |
|---|---|---|
| Blob Storage | Azurite | URL *path-style* (`/devstoreaccount1/{conteneur}/…`) gérée par `DocumentIdentity.SplitBlobUrl` : même `documentId` qu'en Azure |
| Event Grid | `scripts/local-ingest.sh` | poste un CloudEvent sur `/runtime/webhooks/EventGrid?functionName=IngestBlob` |
| Function Flex | image `azure-functions/dotnet-isolated:4-dotnet-isolated10.0` | même projet `DocuRag.Ingestion` |
| Service Bus | émulateur + SQL Server Linux | queue configurée dans `docker/servicebus-config.json` (mêmes paramètres que le Bicep) |
| Cosmos DB | émulateur vNext | DiskANN supporté ; base et conteneurs créés au démarrage par `CosmosEmulatorBootstrapper` (miroir du Bicep) ; mode gateway, sans bulk |
| Azure OpenAI | Ollama (API compatible OpenAI) | `bge-m3` (1024 d, multilingue) et `qwen2.5:3b` ; paramètre `dimensions` non envoyé |
| Container Apps | conteneurs `worker` et `api` | mêmes Dockerfiles |
| App Insights, KEDA | — | non reproduits : à valider sur Azure |

## Commandes

```bash
cp .env.example .env
docker compose up -d --build
./scripts/local-ingest.sh                     # tout corpus/
./scripts/local-ingest.sh ohada/acte.pdf      # un fichier
docker compose logs -f worker
curl -s localhost:8080/documents
curl -s localhost:8080/dead-letters
docker compose down                           # garde les modèles Ollama (volume)
```

## Limites

- ~8 Go de RAM pour Docker ; premier lancement long (~4 Go de modèles).
- Modèles sur CPU : `/ask` prend plusieurs secondes, qualité inférieure à `gpt-4o-mini`.
- Données Cosmos non persistées entre deux recréations du conteneur `cosmos`.
- Images d'émulateurs en `latest` (pratique Microsoft) ; SQL Server en `amd64`.
- Clés présentes dans `docker-compose.yml` : clés de développement **publiques** des émulateurs.
