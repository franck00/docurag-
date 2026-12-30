# Architecture technique

DocuRAG est un pipeline **RAG (Retrieval-Augmented Generation) event-driven** sur Azure :
on dépose des PDF réglementaires publics (OHADA, douanes CEMAC, DGI Cameroun), ils sont
découpés, vectorisés et indexés dans Cosmos DB ; une API répond ensuite aux questions en
citant ses sources (fichier + page).

Ce document décrit le système de haut en bas : contexte, conteneurs, composants, flux,
données, puis les propriétés transverses (résilience, sécurité, observabilité, scalabilité).
Les choix structurants sont justifiés dans [decisions.md](decisions.md), l'infrastructure
Azure dans [infrastructure.md](infrastructure.md).

## Sommaire

1. [Contexte](#1-contexte)
2. [Conteneurs (vue logique)](#2-conteneurs-vue-logique)
3. [Composants .NET](#3-composants-net)
4. [Flux d'ingestion](#4-flux-dingestion)
5. [Flux de question-réponse](#5-flux-de-question-réponse)
6. [Cycle de vie d'un document](#6-cycle-de-vie-dun-document)
7. [Modèle de données](#7-modèle-de-données)
8. [Résilience et idempotence](#8-résilience-et-idempotence)
9. [Sécurité](#9-sécurité)
10. [Observabilité](#10-observabilité)
11. [Scalabilité et coûts](#11-scalabilité-et-coûts)
12. [Écarts connus](#12-écarts-connus)

---

## 1. Contexte

Qui utilise le système et de quoi il dépend.

```mermaid
flowchart LR
    OP(["Opérateur<br/>dépose les PDF"])
    US(["Utilisateur<br/>pose des questions"])
    DEV(["Développeur<br/>déploie, surveille"])

    subgraph SYS["DocuRAG"]
        direction TB
        ING["Ingestion<br/>event-driven"]
        QA["API question-réponse"]
    end

    AOAI["Azure OpenAI<br/>embeddings + chat"]
    GH["GitHub Actions<br/>CI + déploiement OIDC"]
    MON["Azure Monitor<br/>App Insights + Log Analytics"]

    OP -->|upload PDF| ING
    US -->|"POST /ask"| QA
    ING -->|vectorise| AOAI
    QA -->|"vectorise + génère"| AOAI
    DEV -->|"git push"| GH
    GH -->|"azd deploy"| SYS
    SYS -.->|"traces, métriques, logs"| MON
    DEV -->|KQL| MON
```

## 2. Conteneurs (vue logique)

Chaque boîte est un processus déployable ou un service managé.

```mermaid
flowchart TD
    U["Opérateur"] -->|"PDF → conteneur documents/{type}/"| BLOB[("Blob Storage")]
    BLOB -->|"BlobCreated *.pdf"| EG["Event Grid<br/>system topic"]
    EG -->|CloudEvent| FUNC["DocuRag.Ingestion<br/>Azure Function (Flex)"]
    FUNC -->|"statut Pending"| CDOC[("Cosmos · documents")]
    FUNC -->|DocumentMessage| SB[["Service Bus<br/>queue doc-processing + DLQ"]]
    SB -->|"KEDA : 0..10 réplicas"| WRK["DocuRag.Worker<br/>Container App"]
    WRK -->|download| BLOB
    WRK -->|"embeddings par lots de 16"| EMB["Azure OpenAI<br/>text-embedding-3-small"]
    WRK -->|"chunks + vecteurs"| CCH[("Cosmos · chunks<br/>index DiskANN")]
    WRK -->|"Processing → Indexed / Failed"| CDOC
    CDOC -->|change feed| WRK
    WRK -->|"stats agrégées"| CDOC

    Q["Utilisateur"] -->|"POST /ask"| API["DocuRag.Api<br/>Container App, ingress HTTPS"]
    API -->|"embedding question"| EMB
    API -->|"VectorDistance top-K"| CCH
    API -->|"prompt + extraits"| CHAT["Azure OpenAI<br/>gpt-4o-mini"]
    API -->|"GET /dead-letters (peek)"| SB
    API -->|"GET /documents"| CDOC
```

| Conteneur | Techno | Rôle | Hébergement Azure |
|---|---|---|---|
| `DocuRag.Ingestion` | Azure Functions isolé, .NET 10 | Reçoit l'événement, enregistre le document `Pending`, publie le message | Functions Flex Consumption (FC1) |
| `DocuRag.Worker` | Worker Service .NET 10 | Consomme la queue, extrait, découpe, vectorise, indexe ; change feed des stats | Container Apps, 0 → 10 réplicas (KEDA) |
| `DocuRag.Api` | ASP.NET Core Minimal API | `/ask`, `/documents`, `/dead-letters`, `/health` | Container Apps, 1 → 5 réplicas |
| Blob Storage | — | Dépôt des PDF (`documents/{type}/{fichier}.pdf`) | Standard LRS |
| Service Bus | — | Découplage ingestion / traitement, retry, DLQ | Basic |
| Cosmos DB NoSQL | — | Métadonnées + chunks vectorisés (DiskANN) | Serverless |
| Azure OpenAI | — | `text-embedding-3-small` (1536 d), `gpt-4o-mini` | S0 |

## 3. Composants .NET

La solution (`DocuRag.slnx`) suit une architecture en couches : le domaine (`Core`) ne
dépend d'aucun SDK Azure ; les implémentations Azure sont regroupées dans `Infrastructure`
et partagées par les trois hôtes.

```mermaid
flowchart BT
    CORE["DocuRag.Core<br/>modèles, contrats, chunking,<br/>identité des documents, validation"]
    INFRA["DocuRag.Infrastructure<br/>Cosmos, Service Bus, Blob,<br/>OpenAI, PdfPig, RAG, DI"]
    ING["DocuRag.Ingestion<br/>Function"]
    WRK["DocuRag.Worker<br/>Worker Service"]
    API["DocuRag.Api<br/>Minimal API"]
    TC["Core.Tests"]
    TI["Infrastructure.Tests"]
    TA["Api.Tests"]

    INFRA --> CORE
    ING --> INFRA
    WRK --> INFRA
    API --> INFRA
    TC --> CORE
    TI --> INFRA
    TA --> API
```

| Projet | Contenu principal |
|---|---|
| **Core** | `DocumentRecord`, `DocumentChunk`, `DocumentStatus`, `DocumentMessage`, `AskRequest/Response` ; contrats `IVectorStore`, `IEmbeddingGenerator`, `IChatCompletionService`, `IDocumentQueue`, `IDocumentDownloader`, `IPdfTextExtractor`, `ISemanticCache`, `IDeadLetterInspector` ; `TextChunker` ; `DocumentIdentity` ; `AskRequestValidator`, `DocumentMessageValidator` |
| **Infrastructure** | `CosmosVectorStore`, `ServiceBusDocumentQueue`, `ServiceBusDeadLetterInspector`, `TraceContextPropagation`, `BlobDocumentDownloader`, `PdfTextExtractor` (PdfPig), `AzureOpenAIEmbeddingGenerator`, `AzureOpenAIChatService`, `DocumentProcessor`, `RagService`, `InMemorySemanticCache`, `DocumentProcessingMetrics`, extensions DI (`AddDocumentProcessing`, `AddRag`…) |
| **Ingestion** | `IngestBlobFunction` (trigger Event Grid) |
| **Worker** | `Worker` (ServiceBusProcessor), `StatsChangeFeedService` (change feed processor) |
| **Api** | `Program.cs` : endpoints + OpenTelemetry |

Chaque hôte n'enregistre que ce dont il a besoin :

| Hôte | Extensions DI appelées |
|---|---|
| Ingestion | `AddCosmosVectorStore`, `AddServiceBusQueue` |
| Worker | `AddServiceBusQueue`, `AddDocumentProcessing` (Cosmos + Blob + OpenAI + PdfPig) |
| Api | `AddRag` (Cosmos + OpenAI + cache sémantique), `AddDeadLetterInspection` |

## 4. Flux d'ingestion

```mermaid
sequenceDiagram
    autonumber
    actor Op as Opérateur
    participant Blob as Blob Storage
    participant EG as Event Grid
    participant Fn as Ingestion (Function)
    participant Cos as Cosmos DB
    participant SB as Service Bus
    participant W as Worker
    participant AI as Azure OpenAI

    Op->>Blob: upload documents/ohada/acte.pdf
    Blob-->>EG: Microsoft.Storage.BlobCreated
    EG->>Fn: CloudEvent (filtre .pdf)
    Fn->>Fn: DocumentIdentity : id, type, nom
    Fn->>Cos: upsert DocumentRecord (Pending)
    Fn->>SB: DocumentMessage + traceparent
    SB->>W: livraison (PeekLock)
    W->>Cos: statut Processing
    W->>Blob: téléchargement du PDF
    W->>W: PdfPig → pages → TextChunker (~800 tokens, recouvrement ~100)
    loop par lot de 16 chunks
        W->>AI: embeddings
        AI-->>W: vecteurs (contrôle nombre + dimension)
    end
    W->>Cos: upsert chunks {documentId}-{index}
    W->>Cos: suppression des chunks obsolètes (ré-indexation)
    W->>Cos: statut Indexed (pages, chunks)
    W->>SB: Complete
    Note over W,SB: échec → Abandon → nouvelle livraison<br/>5e échec → dead-letter automatique
```

Points clés :

- **Identité déterministe** : le `documentId` est dérivé du chemin du blob (slug + hash court).
  La Function et le worker calculent la même valeur ; ré-uploader un fichier ré-indexe le
  même document au lieu d'en créer un second.
- **Type de document** = premier segment du chemin (`ohada/…` → `ohada`), utilisé comme
  filtre de recherche.
- **Chunking** par paragraphes, puis phrases, puis mots pour les blocs trop longs ; chaque
  chunk garde la page d'origine, base des citations.
- **Embeddings par lots** : un appel réseau pour 16 chunks.

## 5. Flux de question-réponse

```mermaid
sequenceDiagram
    autonumber
    actor U as Utilisateur
    participant API as Api
    participant V as AskRequestValidator
    participant AI as Azure OpenAI
    participant C as Cache sémantique
    participant Cos as Cosmos (chunks)

    U->>API: POST /ask {question, documentType?, topK?}
    API->>V: validation (longueur, topK 1..20)
    alt requête invalide
        API-->>U: 400 + erreurs (aucun appel payant)
    end
    API->>AI: embedding de la question
    API->>C: question proche déjà posée ? (cosinus ≥ 0,95)
    alt cache hit
        C-->>API: réponse mémorisée
        API-->>U: 200 réponse + sources
    else cache miss
        API->>Cos: SELECT TOP k … ORDER BY VectorDistance(c.embedding, @v)
        Cos-->>API: k extraits (+ filtre documentType)
        API->>AI: gpt-4o-mini (prompt système + extraits numérotés)
        AI-->>API: réponse citant [fichier p.N]
        API->>C: mémorise (TTL 30 min)
        API-->>U: 200 réponse + sources (fichier, page, score, extrait)
    end
```

- Le **prompt système** impose de répondre uniquement à partir des extraits, de citer
  `[fichier p.N]` et de dire explicitement quand la réponse n'est pas dans le corpus.
- Température 0,1 : fidélité aux extraits plutôt que créativité.
- **Cache sémantique** (J13) : désactivé par défaut, piloté par `SemanticCache:Enabled`
  (paramètre Bicep `semanticCacheEnabled`). En mémoire, par réplica ; la clé inclut
  `documentType` et `topK`.

## 6. Cycle de vie d'un document

```mermaid
stateDiagram-v2
    [*] --> Pending: Function (événement BlobCreated)
    Pending --> Processing: worker reçoit le message
    Processing --> Indexed: chunks écrits
    Processing --> Failed: PDF illisible, embeddings invalides, erreur Azure
    Failed --> Processing: nouvelle livraison (≤ 5)
    Indexed --> Processing: PDF ré-uploadé (même chemin)
    Failed --> [*]: 5e échec → message en DLQ
    Indexed --> [*]
```

## 7. Modèle de données

Base Cosmos `docurag`, trois conteneurs :

| Conteneur | Clé de partition | Contenu | Index |
|---|---|---|---|
| `documents` | `/id` | un `DocumentRecord` par PDF + un document `__stats__` | par défaut |
| `chunks` | `/documentId` | un `DocumentChunk` par fragment | `/*` sauf `/embedding/*` ; **DiskANN** sur `/embedding` (float32, cosinus, 1536 d) |
| `leases` | `/id` | baux du change feed processor | par défaut |

```mermaid
erDiagram
    DOCUMENT ||--o{ CHUNK : "découpé en"
    DOCUMENT {
        string id PK "slug-hash du chemin du blob"
        string fileName
        string blobUrl
        string documentType "ohada, dgi, douanes-cemac…"
        string status "Pending | Processing | Indexed | Failed"
        int pageCount
        int chunkCount
        string error
        datetime createdAt
        datetime updatedAt
    }
    CHUNK {
        string id PK "documentId-chunkIndex"
        string documentId FK "clé de partition"
        int chunkIndex
        string fileName
        string documentType
        int page
        string content
        float[] embedding "1536 dimensions"
    }
```

Pourquoi ces partitions :

- `chunks` partitionné par `/documentId` : écrire, ré-indexer ou purger un document reste dans
  **une seule partition logique** (pas de requête cross-partition côté worker). La recherche
  vectorielle, elle, parcourt toutes les partitions — acceptable à cette volumétrie.
- `documents` partitionné par `/id` : lecture du statut d'un document en point-read (1 RU).

Message Service Bus (`DocumentMessage`, JSON) : `documentId`, `blobUrl`, `fileName`,
`documentType`, plus la propriété applicative `traceparent` (W3C).

## 8. Résilience et idempotence

| Situation | Comportement |
|---|---|
| Message non désérialisable / vide | dead-letter immédiat (`DeserializationError`, `EmptyPayload`) |
| Message aux champs nuls/vides ou `blobUrl` non http(s) | dead-letter immédiat (`InvalidPayload`, liste des erreurs en description) |
| Erreur pendant le traitement | document `Failed` avec le message d'erreur, message **abandonné** → nouvelle livraison |
| 5ᵉ échec (`maxDeliveryCount`) | dead-letter automatique par le broker |
| 429 / erreur transitoire Azure OpenAI | retry exponentiel du client (5 tentatives) |
| Lot d'embeddings incomplet ou mauvaise dimension | erreur explicite avant toute écriture Cosmos |
| Message rejoué (redelivery, retry) | mêmes ids de chunks → ré-écriture à l'identique, pas de doublon |
| PDF remplacé par une version plus courte | les chunks d'index supérieur sont supprimés avant le passage à `Indexed` |
| URL de blob malformée côté Function | événement ignoré avec un avertissement (pas de retry Event Grid inutile) |
| Événement d'un autre type que `BlobCreated`, donnée vide, JSON invalide ou `url` absente / non textuelle côté Function | événement ignoré avec un avertissement (pas de retry Event Grid inutile) |
| Lock du message | 5 min (`lockDuration`), `MaxConcurrentCalls = 4`, `PrefetchCount = 8` par réplica |

La DLQ se consulte sans rien consommer via `GET /dead-letters?max=N` (peek, max 100) :
identifiant du document, motif, description, nombre de livraisons. Procédures dans
[exploitation.md](exploitation.md).

## 9. Sécurité

- **Aucun secret applicatif** : une identité managée *user-assigned* porte les rôles
  data-plane ; le code utilise `DefaultAzureCredential` partout.
- **Auth locale désactivée** (`disableLocalAuth`) sur Cosmos, Azure OpenAI et App Configuration :
  les clés de compte ne fonctionnent pas, même si elles fuitent.
- **Moindre privilège** : lecture seule sur le Blob pour les apps, émetteur / récepteur
  séparés sur Service Bus, `AcrPull` seul sur le registre (matrice complète dans
  [infrastructure.md](infrastructure.md#rbac)).
- **CI/CD sans secret** : GitHub Actions s'authentifie par **OIDC** (fédération d'identité).
- **Conteneurs** : images multi-stage, runtime sans SDK, utilisateur non-root (UID 1654),
  health checks.
- **Entrées** : `/ask` validé avant tout appel payant (question ≤ 2000 caractères,
  `topK` 1..20, `documentType` ≤ 64).
- **Prompt** : le modèle ne doit répondre qu'à partir des extraits fournis et citer ses sources.

Exception assumée : la [stack Docker locale](local-docker.md) utilise les clés de
développement **publiques** des émulateurs ; ces options sont vides sur Azure.

## 10. Observabilité

```mermaid
flowchart LR
    FN["Ingestion"] -- "OTel traces" --> AI[("Application Insights")]
    WK["Worker"] -- "OTel traces + métriques" --> AI
    AP["Api"] -- "OTel traces + métriques" --> AI
    AI --> LA[("Log Analytics")]
    LA --> KQL["Requêtes KQL<br/>docs/kql.md"]
```

- **Trace distribuée de bout en bout** : la Function injecte le `traceparent` dans les
  propriétés du message Service Bus (`TraceContextPropagation.Inject`), le worker le restaure
  (`Extract`) pour ouvrir son activité `ProcessMessage` comme enfant. Upload → Function →
  queue → worker → Cosmos apparaissent dans **une seule trace**.
- **Activités** : `Ask` (API, tags `ask.cache`, `ask.hits`), `ProcessMessage` et
  `ProcessDocument` (worker, tags `document.id`, `document.type`, `document.chunks`).
- **Métriques custom** (meter `DocuRag.Worker`) :

| Métrique | Type | Dimensions |
|---|---|---|
| `docurag.documents.processed` | compteur | `outcome` (indexed / failed), `document.type` |
| `docurag.chunks.generated` | compteur | `document.type` |
| `docurag.embedding.duration` | histogramme (ms) | `document.type` |

- **KQL** prêtes à l'emploi dans [kql.md](kql.md) : latence P95 par opération, taux d'échec,
  documents en DLQ, consommation de tokens, trace complète d'un document.
- L'export n'est activé que si `APPLICATIONINSIGHTS_CONNECTION_STRING` est défini.

## 11. Scalabilité et coûts

- **Worker** : règle KEDA `azure-servicebus` — 1 réplica pour 5 messages en attente,
  **scale to zero** quand la queue est vide, jusqu'à 10 réplicas.
- **API** : 1 à 5 réplicas (au moins un pour éviter le démarrage à froid sur `/ask`).
- **Function** : Flex Consumption, facturée à l'exécution.
- **Cosmos serverless** : facturé aux RU consommées, sans capacité provisionnée.
- **Débit OpenAI** : 50 k tokens/min par déploiement ; au-delà, le retry exponentiel absorbe
  les 429 et la queue tamponne la charge.
- Pour ne rien payer hors démonstration : `azd down`, ou la [stack Docker locale](local-docker.md).

## 12. Écarts connus

- **Abonnement Event Grid en deux temps** : l'abonnement `pdf-to-ingestion`
  (Event Grid → Function `IngestBlob`) n'est créé que si `ingestionSubscriptionEnabled` vaut
  `true`, car Event Grid valide l'existence de la fonction à la création. Après le premier
  `azd up` : `azd env set INGESTION_SUBSCRIPTION_ENABLED true` puis `azd provision`. Tant que
  ce n'est pas fait, un PDF déposé n'est pas ingéré. (Corrigé le 2026-12-28 : l'abonnement
  livrait auparavant le CloudEvent brut dans la queue, que le worker aurait dead-letteré.)
- **Déploiement non encore validé** sur une souscription réelle (`azd up`) : quotas de
  modèles et région du vector search à confirmer.
- Cache sémantique en mémoire : non partagé entre réplicas, non invalidé à la ré-indexation
  (TTL 30 min). Étape suivante prévue : Azure Managed Redis.
