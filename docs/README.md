# Documentation technique — DocuRAG

Pipeline RAG event-driven sur Azure (.NET 10, Bicep, azd) : des PDF réglementaires publics
sont indexés automatiquement dans Cosmos DB vectoriel, puis interrogés en langage naturel
avec réponses sourcées (fichier + page).

| Document | Contenu |
|---|---|
| [architecture.md](architecture.md) | contexte, conteneurs, composants .NET, flux d'ingestion et de question-réponse, cycle de vie, modèle de données, résilience, sécurité, observabilité, scalabilité |
| [infrastructure.md](infrastructure.md) | ressources Azure et SKU, schéma de déploiement, matrice RBAC, configuration, CI/CD, coûts |
| [decisions.md](decisions.md) | décisions d'architecture (ADR) et leurs compromis |
| [local-docker.md](local-docker.md) | stack Docker locale à 0 € (émulateurs + Ollama) |
| [exploitation.md](exploitation.md) | endpoints, diagnostic, DLQ, ré-indexation |
| [kql.md](kql.md) | requêtes Application Insights |

Les schémas sont en [Mermaid](https://mermaid.js.org/) : GitHub les affiche directement.

## En une image

```mermaid
flowchart LR
    PDF["PDF"] --> BLOB[("Blob")] --> EG["Event Grid"] --> FN["Function"]
    FN --> SB[["Service Bus"]] --> WK["Worker<br/>KEDA 0..N"]
    WK --> OAI["Azure OpenAI<br/>embeddings"]
    WK --> COS[("Cosmos DB<br/>DiskANN")]
    Q["Question"] --> API["API /ask"]
    API --> COS
    API --> GPT["gpt-4o-mini"]
    API --> R["Réponse + sources"]
```

## Compétences démontrées

| Domaine | Mise en œuvre |
|---|---|
| Architecture event-driven | Event Grid, Service Bus (retry, DLQ), idempotence, cohérence à terme |
| IA générative / RAG | chunking, embeddings par lots, recherche vectorielle DiskANN, prompt sourcé, cache sémantique |
| Conteneurs | Dockerfiles multi-stage non-root, Container Apps, KEDA scale to zero, stack docker compose complète |
| Sécurité cloud | identité managée, RBAC data-plane, `disableLocalAuth`, OIDC GitHub |
| Observabilité | OpenTelemetry, trace distribuée à travers la queue, métriques custom, KQL |
| IaC / DevOps | Bicep, azd, GitHub Actions (CI + déploiement) |
| Qualité .NET | architecture en couches, options validées, warnings = erreurs, tests xUnit avec faux |
