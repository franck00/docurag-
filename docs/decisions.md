# Décisions d'architecture (ADR)

Format court : contexte → décision → conséquences. Statut : *acceptée* sauf mention.

## ADR-01 — Pipeline event-driven plutôt qu'une API d'upload synchrone

**Contexte.** L'indexation d'un PDF (extraction, découpage, dizaines d'appels d'embeddings)
prend de quelques secondes à plusieurs minutes et peut échouer de façon transitoire.
**Décision.** Upload dans Blob Storage, événement `BlobCreated` via Event Grid, Function
d'ingestion légère, traitement lourd asynchrone derrière une queue Service Bus.
**Conséquences.** Aucun appel HTTP long ; retry et DLQ gérés par le broker ; ingestion et
traitement scalent indépendamment. En contrepartie : cohérence à terme (le document est
`Pending` puis `Indexed`), trace distribuée à propager à travers la queue (ADR-08).

## ADR-02 — Service Bus plutôt que Storage Queues ou Event Hubs

**Contexte.** Il faut du retry contrôlé, une file de messages en échec et un scaling sur la
longueur de la file.
**Décision.** Service Bus **Basic**, queue `doc-processing`, `PeekLock`, `maxDeliveryCount` 5.
Basic suffit (queue unique, DLQ, KEDA, RBAC) et n'a pas de forfait horaire ; Standard ne
serait justifié que par les topics, sessions, transactions ou la détection des doublons.
**Conséquences.** DLQ native avec motif, verrou de 5 min adapté aux longs traitements,
déclencheur KEDA officiel. Event Hubs (streaming, pas de DLQ par message) et Storage Queues
(pas de DLQ native, messages 64 Ko) écartés.

## ADR-03 — Cosmos DB NoSQL comme base vectorielle

**Contexte.** Stocker métadonnées et vecteurs, rechercher par similarité avec filtre.
**Décision.** Cosmos DB NoSQL **serverless** avec index vectoriel **DiskANN**
(`VectorDistance`, cosinus) ; métadonnées et chunks dans la même base.
**Conséquences.** Un seul service de données, requêtes SQL familières, filtre
`documentType` dans la même requête, coût nul au repos. Azure AI Search (plus riche en
recherche hybride, mais facturé en continu) reste une évolution possible.

## ADR-04 — Partitionnement : `/documentId` pour les chunks, `/id` pour les documents

**Décision.** Voir [architecture § 7](architecture.md#7-modèle-de-données).
**Conséquences.** Écriture, ré-indexation et purge d'un document dans une seule partition
logique ; la recherche vectorielle reste cross-partition, acceptable à cette volumétrie.

## ADR-05 — Container Apps + KEDA pour le worker, Functions pour l'ingestion

**Contexte.** Le worker a des traitements longs, une charge en rafales, et doit coûter 0 au
repos.
**Décision.** Worker en Container App avec règle KEDA `azure-servicebus` (0 → 10 réplicas) ;
ingestion en Function Flex Consumption (code court, déclenché par événement) ; API en
Container App (1 → 5).
**Conséquences.** Scale to zero sans gérer de cluster. Le passage à AKS est étudié
séparément (mêmes images, mêmes règles KEDA).

## ADR-06 — Identité managée partout, aucun secret

**Décision.** Une identité *user-assigned* partagée, `DefaultAzureCredential` dans le code,
`disableLocalAuth` sur Cosmos, OpenAI et App Configuration, OIDC pour GitHub Actions.
**Conséquences.** Rien à faire tourner ni à stocker ; les rôles sont auditables dans le
Bicep. Une seule identité pour trois apps : plus simple, mais moins cloisonné qu'une
identité par app (évolution envisageable).

## ADR-07 — Idempotence par identifiants déterministes

**Contexte.** Service Bus garantit *at-least-once* : un message peut être livré plusieurs fois.
**Décision.** `documentId` dérivé du chemin du blob, id de chunk `{documentId}-{index}`,
upserts ; suppression des chunks d'index supérieur lors d'une ré-indexation.
**Conséquences.** Rejouer un message ou ré-uploader un fichier ne crée jamais de doublon.

## ADR-08 — OpenTelemetry + propagation W3C à travers la queue

**Décision.** OpenTelemetry (exporter Azure Monitor) dans les trois hôtes ; `traceparent`
injecté dans les propriétés applicatives du message et restauré par le worker ; métriques
custom via `System.Diagnostics.Metrics`.
**Conséquences.** Une trace unique de l'événement à l'écriture Cosmos ; instrumentation
standard, portable hors Azure.

## ADR-09 — Projet `Infrastructure` partagé (5ᵉ projet)

**Contexte.** Le plan prévoyait 4 projets ; les trois hôtes partagent les mêmes accès Azure.
**Décision.** `Core` reste pur domaine (aucun SDK Azure), `Infrastructure` regroupe les
implémentations et les extensions DI.
**Conséquences.** Pas de duplication, logique testable avec des faux (`Fakes.cs`) sans Azure.

## ADR-10 — Bicep + azd

**Décision.** Infrastructure en Bicep, orchestrée par `azd` (provision + build des images +
déploiement), pipeline GitHub Actions.
**Conséquences.** Environnement recréable en une commande et détruit par `azd down` ;
dépendance à l'outillage Azure (Terraform écarté pour rester natif, objectif AI-200).

## ADR-11 — Stack locale sur émulateurs et Ollama

**Contexte.** Développer et démontrer sans coût Azure.
**Décision.** `docker-compose.yml` : Azurite, émulateurs Service Bus et Cosmos vNext, Ollama ;
options facultatives (`ConnectionString`, `Key`, `Emulator`, `Provider`) vides sur Azure.
**Conséquences.** Même code partout ; écarts assumés : pas d'Event Grid (script), pas de
KEDA ni d'App Insights, modèles plus faibles. Détails : [local-docker.md](local-docker.md).

## ADR-12 — Cache sémantique en mémoire derrière un flag

**Décision.** `ISemanticCache` en mémoire (cosinus ≥ 0,95, TTL 30 min, 500 entrées),
désactivé par défaut.
**Conséquences.** Économise embedding Cosmos + LLM sur les questions répétées ; non partagé
entre réplicas et non invalidé à la ré-indexation. Évolution : Azure Managed Redis.
