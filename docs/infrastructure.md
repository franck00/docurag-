# Infrastructure Azure

Toute l'infrastructure est décrite en **Bicep** (`infra/`) et déployée par **Azure Developer
CLI** (`azd up`). Un seul resource group `rg-{environnement}` contient l'ensemble ; `azd down`
le détruit proprement.

## Déploiement

```mermaid
flowchart TB
    subgraph GH["GitHub"]
        CI["ci.yml<br/>build + tests (warnings = erreurs)"]
        CD["deploy.yml<br/>azd provision + azd deploy"]
    end

    subgraph RG["Resource group rg-{env}"]
        ID["Identité managée<br/>user-assigned"]

        subgraph DATA["Données"]
            ST[("Storage Account<br/>documents · app-package")]
            COS[("Cosmos DB NoSQL<br/>serverless + vector search")]
        end

        subgraph MSG["Messagerie"]
            EGT["Event Grid<br/>system topic du Storage"]
            SB[["Service Bus Basic<br/>queue doc-processing"]]
        end

        subgraph COMPUTE["Calcul"]
            FN["Function App<br/>Flex Consumption FC1"]
            subgraph CAE["Container Apps environment"]
                WK["worker<br/>0..10 · KEDA Service Bus"]
                API["api<br/>1..5 · ingress externe"]
            end
            ACR["Container Registry Basic"]
        end

        subgraph AIS["IA"]
            OAI["Azure OpenAI S0<br/>text-embedding-3-small · gpt-4o-mini"]
        end

        subgraph OPS["Exploitation"]
            KV["Key Vault"]
            APPCS["App Configuration"]
            LAW[("Log Analytics")]
            APPI["Application Insights"]
        end
    end

    CD -- "OIDC (fédération)" --> RG
    ACR -- "AcrPull (identité)" --> WK
    ACR -- "AcrPull (identité)" --> API
    ST --> EGT --> SB
    SB --> WK
    ID -. "porte les rôles" .- FN
    ID -. "porte les rôles" .- WK
    ID -. "porte les rôles" .- API
    APPI --> LAW
    CAE --> LAW
```

> L'abonnement Event Grid `pdf-to-ingestion` vise la Function `IngestBlob` (paramètre
> `ingestionSubscriptionEnabled`, désactivé par défaut) : Event Grid refuse un abonnement vers
> une fonction pas encore déployée, il s'active donc après le premier `azd up` (voir
> [Déployer sur Azure](../README.md#déployer-sur-azure)).

## Ressources

| Ressource | SKU / mode | Paramètres notables |
|---|---|---|
| Identité managée | user-assigned | partagée par la Function, le worker et l'API |
| Storage Account | Standard LRS | conteneurs `documents` (PDF) et `app-package` (code de la Function) ; accès public blob désactivé ; TLS 1.2 min. ; clé partagée laissée active (exigée par le runtime Functions) |
| Event Grid | system topic | abonnement `pdf-to-ingestion` → Function `IngestBlob` (si `ingestionSubscriptionEnabled`) ; filtre `BlobCreated`, sujet `/containers/documents/`, suffixe `.pdf`, schéma CloudEvents 1.0, 10 tentatives sur 24 h |
| Service Bus | Basic | queue `doc-processing`, `lockDuration` 5 min, `maxDeliveryCount` 5, DLQ |
| Cosmos DB NoSQL | **serverless** | capacité `EnableNoSQLVectorSearch`, `disableLocalAuth: true`, base `docurag` (conteneurs : voir [architecture](architecture.md#7-modèle-de-données)) |
| Azure OpenAI | S0 | `disableLocalAuth: true` ; déploiements `text-embedding-3-small` et `gpt-4o-mini` (Standard, 50 k TPM) |
| Container Registry | Basic | `adminUserEnabled: false` (pull par identité) |
| Container Apps env. | Consumption | logs vers Log Analytics |
| Worker | Container App | 0,5 vCPU / 1 Gi, 0 → 10 réplicas, règle KEDA `azure-servicebus` (`messageCount` 5) authentifiée par identité |
| API | Container App | ingress externe HTTPS, 1 → 5 réplicas, port 8080 |
| Function App | Flex Consumption FC1 | .NET isolé, 2048 Mo par instance, 40 instances max., `AzureWebJobsStorage` par identité |
| Key Vault | standard | provisionné, non utilisé par le code (aucun secret applicatif) |
| App Configuration | standard | `disableLocalAuth: true` ; provisionné, le flag du cache sémantique passe aujourd'hui par variable d'environnement |
| Log Analytics + App Insights | PerGB2018 | cible des traces OpenTelemetry et des logs Container Apps |
| Budget (Cost Management) | mensuel, gratuit | créé seulement si `budgetContactEmail` est renseigné ; montant `budgetAmount` (10 par défaut, devise de facturation) ; e-mail à 80 % du réel et à 100 % du prévisionnel ; portée limitée au resource group |

## RBAC

Toutes les attributions sont déclarées en Bicep. Aucune connection string ni clé n'est
injectée dans les applications.

| Principal | Ressource | Rôle | Utilisé pour |
|---|---|---|---|
| Identité managée | Storage | Storage Blob Data Reader | worker : téléchargement des PDF |
| Identité managée | Storage | Storage Blob Data Owner | Function : host storage + paquet de déploiement |
| Identité managée | Service Bus | Azure Service Bus Data Sender | Function : publication du message |
| Identité managée | Service Bus | Azure Service Bus Data Receiver | worker : consommation ; KEDA ; API : peek de la DLQ |
| Identité managée | Cosmos DB | Cosmos DB Built-in Data Contributor (rôle data-plane SQL) | lecture / écriture documents et chunks |
| Identité managée | Azure OpenAI | Cognitive Services OpenAI User | embeddings et chat |
| Identité managée | Container Registry | AcrPull | tirage des images |
| Identité managée | Key Vault | Key Vault Secrets User | réservé |
| Identité managée | App Configuration | App Configuration Data Reader | réservé |
| Développeur (`principalId`, optionnel) | Cosmos DB | Data Contributor | tests locaux contre Azure avec `az login` |

## Configuration des applications

Les applications lisent leur configuration par sections (`Options` .NET validées au démarrage).
Sur Azure, le Bicep injecte uniquement des **endpoints** :

| Variable | Exemple | Consommateurs |
|---|---|---|
| `AZURE_CLIENT_ID` | id client de l'identité | tous (`DefaultAzureCredential`) |
| `Cosmos__Endpoint`, `Cosmos__Database` | `https://…documents.azure.com:443/`, `docurag` | tous |
| `ServiceBus__Namespace`, `ServiceBus__Queue` | `….servicebus.windows.net`, `doc-processing` | tous |
| `Storage__BlobEndpoint`, `Storage__Container` | `https://….blob.core.windows.net/`, `documents` | worker |
| `AzureOpenAI__Endpoint` | `https://….openai.azure.com/` | worker, API |
| `SemanticCache__Enabled` | `false` | API |
| `APPLICATIONINSIGHTS_CONNECTION_STRING` | — | tous (active l'export OpenTelemetry) |

Options supplémentaires, **vides sur Azure**, réservées à la [stack Docker locale](local-docker.md) :
`Cosmos__Key`, `Cosmos__Emulator`, `Cosmos__VectorDimensions`, `Cosmos__ChangeFeedEnabled`,
`ServiceBus__ConnectionString`, `Storage__ConnectionString`, `AzureOpenAI__Provider`,
`AzureOpenAI__ApiKey`.

## CI/CD

```mermaid
flowchart LR
    DEV["git push"] --> CI["CI · ci.yml<br/>restore → build Release → tests"]
    DEV -->|"main"| CD["Deploy · deploy.yml"]
    CD --> LOGIN["azd auth login<br/>OIDC, aucun secret"]
    LOGIN --> PROV["azd provision<br/>Bicep"]
    PROV --> DEP["azd deploy<br/>images worker + api, paquet Function"]
```

- **CI** sur push et pull request vers `main` : build en `Release` avec
  `TreatWarningsAsErrors`, puis `dotnet test`.
- **Déploiement** sur push vers `main` (ou manuel) : authentification **OIDC** — l'identité
  fédérée se crée avec `azd pipeline config --provider github`. Variables de dépôt :
  `AZURE_CLIENT_ID`, `AZURE_TENANT_ID`, `AZURE_SUBSCRIPTION_ID`, `AZURE_ENV_NAME`,
  `AZURE_LOCATION`.
- `azure.yaml` : `ingestion` → Function, `worker` et `api` → Container Apps (Dockerfiles à la
  racine et dans `src/DocuRag.Api/`).

## Coûts

| Poste | Modèle de facturation | Au repos |
|---|---|---|
| Cosmos DB | serverless (RU consommées + stockage) | ~0 |
| Worker | Container Apps Consumption, scale to zero | 0 |
| API | 1 réplica minimum | faible, continu |
| Function | Flex Consumption (exécutions) | ~0 |
| Service Bus Basic | à l'opération (par million) | ~0 |
| Azure OpenAI | tokens consommés | 0 |
| ACR Basic, Log Analytics | forfait / Go ingéré | faible |

Règles : alerte de budget dès le provisionnement (`azd env set AZURE_BUDGET_CONTACT_EMAIL moi@exemple.com`,
optionnellement `AZURE_BUDGET_AMOUNT`, avant `azd up` ou suivi d'un `azd provision`), `azd down` entre deux sessions, et la
[stack Docker locale](local-docker.md) (0 €) pour développer.
