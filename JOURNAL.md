# Journal

Suivi jour par jour du plan [DocuRAG-PLAN-14-JOURS.md](DocuRAG-PLAN-14-JOURS.md).

## J1 — Fondations — 2026-09-07

- Repo git initialisé, `.gitignore` dotnet + entrées Azure (`.azure/`, `local.settings.json`).
- Solution `DocuRag.slnx` avec 4 projets : `DocuRag.Core` (classlib), `DocuRag.Ingestion` (Azure Function isolated, net10.0), `DocuRag.Worker` (BackgroundService), `DocuRag.Api` (ASP.NET Core Web API). Références de projet vers `DocuRag.Core` posées pour les trois autres.
- `Directory.Build.props` : `net10.0`, nullable, `TreatWarningsAsErrors`.
- Vulnérabilité NU1903 sur `Microsoft.OpenApi` 2.0.0 (transitif via `Microsoft.AspNetCore.OpenApi` 10.0.9) : épinglé en direct sur `2.12.2` (dernière version 2.x, compatible avec les générateurs de source d'AspNetCore.OpenApi — la 3.x casse la compilation, `IOpenApiMediaType.Example` devient read-only).
- README initial (problème, archi visée, stack, structure).
- `dotnet build` passe, 0 warning, 0 erreur.

**Reste à faire pour clore J1** : rassembler les 10-15 PDF publics dans `corpus/`.

**Blocage rencontré** : `dotnet add reference` est resté bloqué indéfiniment (process suspendu, aucune sortie, CPU quasi nul) — contourné en éditant les `.csproj` à la main pour ajouter les `<ProjectReference>`.

## J2 → J14 — Implémentation complète — 2026-10-14

Session de rattrapage : le dépôt git n'existait finalement pas (jamais `git init`), il a
été (re)créé proprement et l'historique reconstruit en commits par jour du plan. SDK .NET 10
installé localement (l'environnement n'avait que 8.0) pour builder et tester.

- **J4 — Core** : modèles (`DocumentRecord`, `DocumentChunk` à id déterministe,
  `DocumentStatus`, `DocumentIdentity`), contrats (`IEmbeddingGenerator`,
  `IChatCompletionService`, `IVectorStore`, `IDocumentQueue`, `IPdfTextExtractor`,
  `IDocumentDownloader`), chunking par paragraphes (~800 tokens, chevauchement ~100,
  page conservée). 15 tests xUnit verts — un vrai bug de chevauchement trouvé et corrigé.
- **J5 — Infrastructure** (projet ajouté) : `CosmosVectorStore` (VectorDistance),
  embeddings OpenAI en batch, chat, `ServiceBusDocumentQueue`, PdfPig, `DocumentProcessor`
  idempotent, `RagService`. DI `DefaultAzureCredential` partout, Cosmos en System.Text.Json.
- **J3 — Ingestion** : Function Event Grid → Cosmos (Pending) → Service Bus.
- **J4 — Worker** : `ServiceBusProcessor` (Complete/Abandon/DeadLetter), poison → DLQ,
  retry via `maxDeliveryCount`, restauration du `traceparent` (trace distribuée).
- **J6 — API** : `POST /ask` (réponse sourcée), `GET /documents`, `GET /health`.
- **J2/J11 — Infra** : `main.bicep` + `resources.bicep` (Storage, Event Grid, Service Bus,
  Cosmos vector/DiskANN, OpenAI ×2, Key Vault, App Config, ACR, Container Apps + KEDA,
  Function Flex). Managed identity + RBAC, `disableLocalAuth`. `bicep build` : 0 avertissement.
- **J8 — Conteneurisation** : Dockerfiles multi-stage non-root + health checks.
- **J12 — Observabilité** : OpenTelemetry → Azure Monitor sur les 3 services ; `docs/kql.md`.
- **J13 — Change feed** : `StatsChangeFeedService` (stats d'indexation incrémentales).
- **J14 — CI/CD** : `ci.yml` (build/test) + `deploy.yml` (azd, OIDC). `docs/architecture.md`.

**Reste à faire (nécessite un accès Azure)** :
- Lancer `azd up` et itérer si besoin (quotas de modèles OpenAI, région du vector search).
- Rassembler 10–15 PDF publics dans `corpus/` et les pousser (`scripts/upload-corpus.sh`).
- J9 : observer le scale KEDA avec `scripts/load-test.sh` et capturer l'écran.
- GIF de démo de 30 s dans `docs/` (dépend de la stack déployée).
- Tag `v1.0` une fois le déploiement validé.

**Choix notables** : 5ᵉ projet `Infrastructure` pour mutualiser les implémentations Azure ;
OpenTelemetry remonté en 1.15.x (les 1.10 avaient des vulnérabilités bloquées par
warnings-as-errors) ; check Newtonsoft de Cosmos désactivé (sérialisation System.Text.Json).

## Amélioration quotidienne — 2026-11-20

**Endpoint `GET /dead-letters` (J10 — gestion de la DLQ).** Le plan demandait « un endpoint
ou une commande qui liste les messages en DLQ avec la raison » ; seul le dead-lettering
existait côté worker.

- `IDeadLetterInspector` (Core) + `ServiceBusDeadLetterInspector` (Infrastructure) : lecture
  de la sous-queue `$DeadLetterQueue` en *peek* (rien n'est consommé ni verrouillé), borne
  à 100 messages par appel. Le corps illisible (cas `DeserializationError`) est toléré : le
  motif reste restitué.
- API : `GET /dead-letters?max=N` (défaut 20, 400 hors 1–100). DI : `AddDeadLetterInspection`,
  enregistrement du `ServiceBusClient` mutualisé avec `AddServiceBusQueue`.
- Bicep : variables `ServiceBus__*` ajoutées à l'API (le rôle Data Receiver de l'identité
  partagée couvre déjà le peek). `bicep build` OK.
- 2 tests unitaires sur la conversion message → entrée (corps lisible / illisible).
- `DocuRag.Api.http` : remplace l'exemple `weatherforecast` du template.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` / `dotnet test`, en particulier la signature de
`ServiceBusModelFactory.ServiceBusReceivedMessage` (paramètres nommés) en 7.18.2, puis un
appel réel à `/dead-letters` une fois la stack déployée.

## Amélioration quotidienne — 2026-11-21

**Métriques custom du worker (J12).** Le plan demandait « documents traités, chunks générés,
latence d'embedding » ; le meter `DocuRag.Worker` était bien abonné par OpenTelemetry mais
aucun instrument n'était créé, donc rien n'arrivait dans `customMetrics`.

- `DocumentProcessingMetrics` (Infrastructure/Processing) : compteurs
  `docurag.documents.processed` (tags `outcome` = `indexed`/`failed`, `document.type`),
  `docurag.chunks.generated`, histogramme `docurag.embedding.duration` (ms, un point par lot
  de 16, retries du client inclus).
- `DocumentProcessor` alimente ces instruments (succès, échec, chaque appel d'embedding).
- 2 tests unitaires via `MeterListener` (cas indexé / cas en échec), isolés par un
  `document.type` propre à chaque test puisque le meter est statique.
- `docs/kql.md` : requête n°6 sur ces métriques.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors) / `dotnet test`, puis la présence des
métriques dans Application Insights (`customMetrics`) une fois la stack déployée — le nom
exact des `customDimensions` côté exporteur Azure Monitor reste à confirmer.

## Amélioration quotidienne — 2026-11-22

**Validation des entrées de `POST /ask` (robustesse / coûts).** L'API ne vérifiait que la
présence de la question : une question de plusieurs dizaines de milliers de caractères ou un
`topK` à 10 000 partaient tels quels vers l'embedding, Cosmos et `gpt-4o-mini` (tokens
facturés, prompt démesuré).

- `AskRequestValidator` (Core/Models) : question requise et ≤ 2000 caractères, `topK` entre
  1 et 20 (0 reste accepté = défaut 5 appliqué par `RagService`), `documentType` ≤ 64
  caractères. Pas de restriction de jeu de caractères sur le type : il suit le nom du dossier
  blob (accents possibles) et le filtre Cosmos est déjà paramétré.
- API : `/ask` renvoie 400 avec `error` (première erreur, compatible avec l'existant) et
  `errors` (liste complète), avant tout appel payant.
- 9 tests unitaires (xUnit, dont théories) dans `DocuRag.Core.Tests`.
- README : contraintes documentées sous l'exemple `curl`.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors, analyzers xUnit) / `dotnet test`. Point
ouvert non traité : le filtre `documentType` est sensible à la casse alors que les types
sont stockés en minuscules — une normalisation côté API pourrait être utile.

## Amélioration quotidienne — 2026-11-23

**Filtre `documentType` de `/ask` insensible à la casse (robustesse).** Point ouvert la veille :
les types sont stockés en minuscules (`DocumentIdentity.ToDocumentType`) mais le filtre Cosmos
`c.documentType = @type` compare à l'identique — `"documentType":"OHADA"` renvoyait donc
« aucun extrait » sans erreur, ce qui ressemble à un trou du corpus plutôt qu'à une faute de
saisie.

- `DocumentIdentity.NormalizeDocumentTypeFilter` (Core) : `Trim` + `ToLowerInvariant`, blanc →
  `null` (pas de filtre), placé à côté de `ToDocumentType` pour garder une seule convention.
- `RagService` normalise le filtre avant `SearchAsync` ; aucune modification de la requête
  Cosmos (pas de `LOWER()` côté serveur, qui empêcherait d'utiliser l'index).
- Tests : 2 cas dans `DocumentIdentityTests` (dont l'aller-retour avec `ToDocumentType`) et une
  théorie dans `RagServiceTests` (le faux store retient désormais le filtre reçu).
- README : comportement documenté sous l'exemple `curl`.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors, analyzers xUnit sur les `InlineData(null)`) /
`dotnet test`. Les documents déjà indexés ne sont pas concernés (types déjà en minuscules).

## Amélioration quotidienne — 2026-11-24

**Cache sémantique de `/ask` (J13, première étape).** Seul le change feed de J13 était fait ;
le cache sémantique (« seuil 0,95, gérer l'expiration et l'invalidation ») manquait. Plutôt
que d'ajouter Redis d'un coup (ressource Bicep, package, RBAC — invérifiable ici), le cache
passe par un contrat pour pouvoir brancher Redis ensuite sans toucher à `RagService`.

- `ISemanticCache` (Core/Contracts) : `TryGetAsync` / `SetAsync` sur le vecteur de la question,
  avec `documentType` (normalisé) et `topK` dans la clé.
- `InMemorySemanticCache` (Infrastructure/Rag) : recherche cosinus linéaire, seuil 0,95, TTL
  30 min (invalidation par expiration), 500 entrées max (éviction des plus anciennes),
  `TimeProvider` injectable. Sans dépendance NuGet nouvelle.
- `RagService` : consulte le cache après l'embedding (l'embedding reste payé, mais Cosmos et
  `gpt-4o-mini` sont évités), tag `ask.cache` = `hit`/`miss` sur l'activité. Les réponses
  « aucun extrait » ne sont pas mises en cache (le corpus peut grandir).
- Feature flag `SemanticCache:Enabled` (défaut `false`, section ajoutée à `appsettings.json`),
  pilotable par variable d'environnement ou App Configuration comme prévu en J11.
- 9 tests unitaires, 11 cas (`SemanticCacheTests`) : hit, seuil, périmètre, TTL, éviction, flag,
  cosinus, et deux tests `RagService` (2ᵉ question identique sans appel LLM, pas de cache sans
  extrait). README : comportement documenté sous l'exemple `curl`.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors ; type `Lock` de .NET 9+) / `dotnet test`, la
résolution DI des paramètres optionnels (`ISemanticCache? cache = null`, `TimeProvider? time`),
puis le temps de réponse de la 2ᵉ question une fois déployé. Reste à faire : variable
`SemanticCache__Enabled` dans le Bicep de l'API, puis Redis (cache partagé entre réplicas et
invalidation à la ré-indexation).

## Amélioration quotidienne — 2026-11-25

**Feature flag du cache sémantique câblé dans le Bicep (J11/J13).** Reste à faire de la veille :
le cache existait côté code (`SemanticCache:Enabled`, défaut `false`) mais rien dans l'infra ne
permettait de l'activer sur l'API déployée sans modifier le portail à la main (et perdre le
réglage au prochain `azd provision`).

- `infra/main.bicep` / `resources.bicep` : paramètre `semanticCacheEnabled` (bool, défaut
  `false`) transmis au module et converti en variable `SemanticCache__Enabled` (`true`/`false`)
  sur le Container App de l'API uniquement (le worker n'utilise pas le cache).
- `infra/main.parameters.json` : alimenté par la variable azd `SEMANTIC_CACHE_ENABLED`
  (défaut `false`) → activation par `azd env set SEMANTIC_CACHE_ENABLED true && azd provision`.
- README : commande d'activation ajoutée sous l'exemple `curl`.
- `bicep build infra/main.bicep` OK (CLI 0.49.2, aucun avertissement).

**Non vérifié** : pas de déploiement depuis cet environnement. À vérifier : que `azd provision`
convertit bien la valeur substituée `"false"`/`"true"` en booléen pour le paramètre (pattern
courant des templates azd), puis la présence de `SemanticCache__Enabled` dans la révision de
l'API. Toujours pas de SDK .NET ici : build/tests des jours précédents restent à lancer.
Reste à faire : Redis pour un cache partagé entre réplicas (l'API peut monter à 5 réplicas,
chacun a aujourd'hui son propre cache).

## Amélioration quotidienne — 2026-11-26

**Propagation de trace Service Bus factorisée et testée (J12).** L'injection du `traceparent`
(`ServiceBusDocumentQueue`) et sa relecture (`Worker`) étaient écrites en double, avec les clés
en dur des deux côtés et sans aucun test : une divergence de clé ou de format aurait cassé la
trace distribuée Function → worker sans erreur visible (le worker démarre alors simplement une
nouvelle trace racine).

- `TraceContextPropagation` (Infrastructure/Messaging) : `Inject(Activity?, IDictionary)` et
  `Extract(IReadOnlyDictionary)` → `ActivityContext`, clés `traceparent`/`tracestate` partagées.
- `Extract` marque désormais le parent comme distant (`isRemote: true`), ce qui correspond à la
  réalité (contexte venu d'un autre processus) ; contexte invalide ou absent → trace racine,
  comme avant.
- `Inject` ignore une activité au format d'ID hiérarchique (non W3C), qui de toute façon
  n'était pas relisible côté worker.
- `ServiceBusDocumentQueue` et `Worker` utilisent le helper (comportement inchangé sinon).
- 7 cas de tests (`TraceContextPropagationTests`) : aller-retour trace/span/tracestate, absence
  de tracestate, pas d'activité, ID hiérarchique, traceparent invalide, propriété non-chaîne.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors) / `dotnet test`, puis dans Application Insights
qu'une ingestion apparaît bien comme une seule trace (Function → `ProcessMessage` du worker).

## Amélioration quotidienne — 2026-11-27

**Décodage de l'URL du blob à l'ingestion (robustesse).** La Function `IngestBlob` dérivait le
chemin du blob de `Uri.AbsolutePath`, qui reste encodé : un PDF `ohada/Acte Uniforme.pdf`
était enregistré avec le nom `Acte%20Uniforme.pdf` (citations de `/ask` illisibles, accents en
`%C3%A9`), alors que le téléchargeur du worker décode déjà le nom. Une URL malformée levait en
plus une `UriFormatException`, relancée inutilement par Event Grid.

- `DocumentIdentity.ToBlobPath(blobUrl)` (Core) : retire le conteneur, décode le chemin
  (`Uri.UnescapeDataString`), renvoie `null` pour une URL non absolue ou sans chemin de blob.
  Placé avec les autres dérivations d'identité pour garder une seule convention.
- `IngestBlobFunction` utilise le helper (méthode privée `BlobPathFromUrl` supprimée) et ignore
  avec un avertissement une URL invalide au lieu de lever.
- Tests (`DocumentIdentityTests`) : 2 théories (11 cas : conteneur retiré, sous-dossiers, `%20`,
  accents encodés, URL relative / vide / conteneur seul) et un test d'identité identique entre
  nom encodé et nom réel.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors) / `dotnet test`. Effet de bord : un document
déjà indexé dont le nom contenait des caractères encodés changera d'`id` à sa prochaine
ingestion (l'ancien enregistrement resterait dans Cosmos) — aucun des 4 PDF actuels du corpus
n'est concerné (noms sans espaces ni accents).

## Amélioration quotidienne — 2026-11-28

**Suppression des chunks obsolètes à la ré-indexation (robustesse).** Le `documentId` est
dérivé du chemin du blob : remplacer `ohada/acte.pdf` par une version plus courte ré-écrivait
les chunks `{id}-0` … `{id}-n` mais laissait dans Cosmos ceux d'index supérieur de l'ancienne
version. Ces chunks orphelins restaient trouvables par la recherche vectorielle et pouvaient
être cités par `/ask` (texte périmé), alors que `ChunkCount` annonçait le bon nombre.

- `IVectorStore.DeleteChunksFromAsync(documentId, fromChunkIndex)` (Core) : supprime les chunks
  d'un document dont `chunkIndex >= fromChunkIndex`, renvoie le nombre supprimé.
- `CosmosVectorStore` : requête `SELECT VALUE c.id` limitée à la partition `/documentId`
  (pas de fan-out ; `chunkIndex` est indexé par la politique `/*`), puis suppressions en
  parallèle ; un 404 (rejeu concurrent) est ignoré.
- `DocumentProcessor` : appel après l'écriture des nouveaux chunks et avant le passage à
  `Indexed` (un échec de suppression fait échouer le traitement → abandon/retry, l'index
  n'est jamais déclaré propre à tort) ; log quand des chunks obsolètes sont supprimés.
- Test `ProcessAsync_ReindexWithFewerChunks_RemovesStaleChunks` (30 pages puis 2 pages, même
  id) : il ne reste que `ChunkCount` chunks, d'index 0..n-1, et les chunks d'un autre document
  sont intacts. Le faux store de test implémente la nouvelle méthode.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors) / `dotnet test`, puis sur Azure qu'un PDF
ré-uploadé plus court ne laisse plus de chunks en trop (`SELECT COUNT(1) FROM c WHERE
c.documentId = '<id>'` dans le conteneur `chunks` = `chunkCount` du document). Coût : une
requête mono-partition de plus par document traité (quelques RU). Le cache sémantique de l'API
n'est toujours pas invalidé à la ré-indexation (TTL 30 min).

## Amélioration quotidienne — 2026-11-29

**Contrôle des embeddings avant écriture dans Cosmos (robustesse).** Le worker utilisait la
réponse du service d'embeddings telle quelle : un lot incomplet finissait en
`IndexOutOfRangeException` (erreur illisible dans `record.Error`), et un vecteur de mauvaise
dimension (déploiement ou paramètre `EmbeddingDimensions` erroné) n'était détecté qu'à
l'écriture Cosmos, voire pas du tout avant une recherche vectorielle dégradée. Par ailleurs
l'ordre des vecteurs reposait sur l'ordre de la réponse et non sur le champ `index` de l'API.

- `DocumentProcessor.EnsureValidEmbeddings` : après chaque lot, exige un vecteur par chunk et la
  dimension `IEmbeddingGenerator.Dimensions` ; sinon `InvalidOperationException` explicite
  (nombre reçu/attendu, chunk concerné) → document `Failed`, aucun chunk écrit, retry/DLQ
  inchangés.
- `AzureOpenAIEmbeddingGenerator` : vecteurs triés par `OpenAIEmbedding.Index` pour garantir
  l'association vecteur ↔ chunk.
- Tests (`DocumentProcessorTests`) : lot incomplet et dimension incorrecte (statut `Failed`,
  message d'erreur conservé, aucun chunk). Le faux générateur accepte `VectorsToDrop` et
  `ReturnedDimensions`.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors ; propriété `OpenAIEmbedding.Index` du package
OpenAI tiré par `Azure.AI.OpenAI` 2.1.0) / `dotnet test`.

## Amélioration quotidienne — 2026-11-30

**Validation des options de découpage (robustesse / coûts).** `TextChunker.Chunk` acceptait
n'importe quel `ChunkingOptions` : une cible `TargetTokens <= 0` ou un chevauchement supérieur
ou égal à la cible ne levaient aucune erreur mais faisaient dégénérer le découpage (segments
réduits au mot, amorce de chevauchement qui remplit déjà le chunk) — soit un nombre de chunks,
et donc d'appels d'embeddings facturés, sans rapport avec le document.

- `ChunkingOptions.Validate()` (Core) : exige `TargetTokens > 0`, `OverlapTokens >= 0` et
  `OverlapTokens < TargetTokens` ; sinon `ArgumentOutOfRangeException` explicite.
- `TextChunker.Chunk` valide les options avant tout traitement (les valeurs par défaut 800/100
  restent valides, comportement inchangé pour le worker).
- Tests (`TextChunkerTests`) : 5 cas invalides (cible nulle/négative, chevauchement négatif,
  égal ou supérieur à la cible) et 3 cas valides + `ChunkingOptions.Default`.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors) / `dotnet test`.

## Stack Docker locale à 0 € — 2026-12-18

**Objectif** : faire tourner tout le pipeline sur une machine de dev, sans compte ni coût Azure,
avec le même code que la cible Azure (seule la configuration change).

- `docker-compose.yml` : Azurite, émulateur Cosmos vNext (HTTPS, DiskANN), émulateur Service Bus
  + SQL Server Linux, Ollama (`bge-m3` 1024 dims, `qwen2.5:3b`), Function d'ingestion, worker, API.
  `.env.example` (mot de passe SQL local, modèles), `docker/servicebus-config.json` (queue
  `doc-processing`, `maxDeliveryCount` 5, lock 5 min comme le Bicep).
- `src/DocuRag.Ingestion/Dockerfile` : image `azure-functions/dotnet-isolated:4-dotnet-isolated10.0`.
  Event Grid n'ayant pas d'émulateur, `scripts/local-ingest.sh` uploade dans Azurite puis poste un
  CloudEvent `BlobCreated` sur le webhook Event Grid de la Function (clé maître locale).
- Infrastructure : options facultatives, vides sur Azure → comportement Azure inchangé.
  `Cosmos:Key` / `Cosmos:Emulator` (gateway, sans bulk, certificat auto-signé accepté, création
  base + conteneurs au démarrage via `CosmosEmulatorBootstrapper`, miroir du Bicep),
  `ServiceBus:ConnectionString`, `Storage:ConnectionString`, `AzureOpenAI:Provider`
  (`OpenAICompatible` → `OpenAIClient` sur Ollama, paramètre `dimensions` non envoyé),
  `Cosmos:ChangeFeedEnabled` (désactivation du change feed si l'émulateur coince).
- Core : `DocumentIdentity.SplitBlobUrl` gère les URL path-style d'Azurite
  (`/devstoreaccount1/{conteneur}/…`) ; le téléchargeur du worker l'utilise → même `documentId`
  en local et sur Azure.
- Tests : `SplitBlobUrl` (Azure / Azurite / conteneur seul, identité identique),
  `CosmosEmulatorBootstrapper.BuildChunksContainer` aligné sur le Bicep.

**Non vérifié** (pas de SDK .NET, de NuGet ni d'accès aux registres d'images dans
l'environnement de travail) : ni `dotnet build`/`dotnet test`, ni `docker compose up`. Seule la
syntaxe du compose (`docker compose config`) et du script (`bash -n`) a été contrôlée.
Points à surveiller au premier lancement : désérialisation des embeddings Ollama par le SDK
OpenAI .NET, requêtes `ORDER BY` / `VectorDistance` et change feed processor sur l'émulateur
Cosmos vNext, appel du webhook Event Grid avec la clé maître dans le conteneur Functions.

## Documentation technique — 2026-12-22

Dossier `docs/` restructuré pour servir de dossier technique (candidatures, revue) :
`README.md` (index + compétences démontrées), `architecture.md` (réécrit : contexte, conteneurs,
composants, séquences d'ingestion et de `/ask`, cycle de vie, modèle de données, résilience,
sécurité, observabilité, scalabilité), `infrastructure.md` (ressources, RBAC, configuration,
CI/CD, coûts), `decisions.md` (12 ADR), `local-docker.md`, `exploitation.md`. 12 schémas
Mermaid, tous rendus sans erreur avec `mmdc`.

**Écart trouvé en documentant** : l'abonnement Event Grid `pdf-to-queue` du Bicep livre
l'événement directement dans la queue Service Bus, sans passer par la Function d'ingestion ;
le worker attend un `DocumentMessage` → sur Azure les documents finiraient en DLQ. Documenté
dans `architecture.md` § 12, correction à faire (abonnement vers la Function, créé après
le déploiement du code).

## Amélioration quotidienne — 2026-12-26

**Validation des messages Service Bus côté worker (robustesse / J10).** `DocumentMessage`
déclare ses champs `required`, mais System.Text.Json n'exige que leur présence : un message
`{"documentId": null, ...}` ou avec un `blobUrl` vide se désérialisait sans erreur, puis
échouait à chaque livraison (abandon → rejeu × `maxDeliveryCount`) avant d'arriver en DLQ
avec un motif générique — tentatives et appels Cosmos/Blob gaspillés.

- `DocumentMessageValidator` (Core, `Messaging/`) : exige `documentId`, `fileName`,
  `documentType` non vides et un `blobUrl` http(s) absolu ; renvoie la liste des erreurs, sur
  le modèle d'`AskRequestValidator`.
- `Worker.OnMessageAsync` : après la désérialisation, un message invalide est dead-letteré
  immédiatement avec le motif `InvalidPayload` et la liste des erreurs en description (visible
  via `GET /dead-letters`), et journalisé. Aucun changement pour un message valide.
- Tests (`DocumentMessageValidatorTests`) : message valide, `null`, champs nuls/vides/blancs
  (une erreur par champ), 3 `blobUrl` invalides (relatif, `ftp://`, texte), et un test qui
  montre qu'un JSON avec `null` passe bien la désérialisation mais est rejeté.
- `docs/architecture.md` : liste des motifs de dead-letter immédiat mise à jour.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors, analyseurs xUnit sur `InlineData(null)`) /
`dotnet test`. Le chemin worker (dead-letter `InvalidPayload`) n'est pas couvert par un test
automatisé (`ProcessMessageEventArgs` difficile à simuler) : à contrôler en envoyant un message
invalide sur la queue d'un environnement déployé.

## Amélioration quotidienne — 2026-12-27

**Tests HTTP de `/ask` et `/dead-letters` (tests).** Les règles de validation étaient testées
au niveau des classes (`AskRequestValidator`), mais rien ne prouvait que l'API les applique
bien *avant* d'appeler Azure : le projet `DocuRag.Api.Tests` ne contenait que le smoke test
`/health`. Une régression dans `Program.cs` (validation déplacée après `rag.AskAsync`, borne
`max` oubliée) serait passée inaperçue.

- `EndpointValidationTests` (`DocuRag.Api.Tests`) : l'API réelle tourne via
  `WebApplicationFactory`, seuls `IEmbeddingGenerator`, `IVectorStore`,
  `IChatCompletionService` et `IDeadLetterInspector` sont remplacés (`ConfigureTestServices`)
  par des faux qui comptent leurs appels.
- `/ask` : 5 requêtes invalides (question vide, blanche, trop longue, `topK` négatif ou > 20)
  → 400 avec `error` + `errors`, et **zéro** appel embedding / Cosmos / chat ; une requête
  valide → 200 avec la réponse et la citation (fichier, page), `topK` transmis tel quel.
- `/dead-letters` : `max` = 0, -5, 101 → 400 sans peek ; sans `max` → peek de 20 ; `max=100`
  transmis.
- Aucun changement du code de production.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet test tests/DocuRag.Api.Tests` (warnings-as-errors, analyseurs xUnit ;
`ConfigureTestServices` vient de `Microsoft.AspNetCore.TestHost`, tiré par
`Microsoft.AspNetCore.Mvc.Testing`). Cas volontairement non couvert : corps JSON sans champ
`question` (rejeté par le binding avant la validation ; le code de statut renvoyé en
environnement Development reste à confirmer).

## Amélioration quotidienne — 2026-12-28

**Abonnement Event Grid → Function d'ingestion (écart `architecture.md` § 12).** L'abonnement
`pdf-to-queue` livrait le CloudEvent `BlobCreated` directement dans la queue Service Bus :
la Function `IngestBlob` n'était jamais appelée (pas d'enregistrement `Pending` dans Cosmos)
et le worker, qui attend un `DocumentMessage`, aurait dead-letteré chaque document.

- `infra/resources.bicep` : abonnement remplacé par `pdf-to-ingestion`, destination
  `AzureFunction` (`{functionApp}/functions/IngestBlob`, 1 événement par lot), mêmes filtres
  (`BlobCreated`, conteneur `documents`, suffixe `.pdf`, CloudEvents 1.0), retry explicite
  (10 tentatives, TTL 24 h). L'identité système du topic et son rôle Service Bus Data Sender,
  devenus inutiles, sont supprimés (le RBAC de la Function et de KEDA est inchangé).
- Nouveau paramètre `ingestionSubscriptionEnabled` (défaut `false`, variable azd
  `INGESTION_SUBSCRIPTION_ENABLED`) : Event Grid refuse un abonnement vers une fonction pas
  encore déployée, donc procédure en deux temps — `azd up`, puis
  `azd env set INGESTION_SUBSCRIPTION_ENABLED true && azd provision`.
- README (section déploiement), `docs/infrastructure.md` et `docs/architecture.md` § 12 mis à jour.

**Vérifié** : `bicep build infra/main.bicep` sans erreur ni avertissement, JSON des paramètres valide.
**Non vérifié** (pas d'accès Azure) : création réelle de l'abonnement vers une Function en
Flex Consumption, et le parcours complet dépôt d'un PDF → Function → queue → worker.
Si `azd provision` échoue à la validation du webhook, vérifier que `azd deploy ingestion` a bien
publié la fonction `IngestBlob` (portail → Function App → Fonctions).

## Amélioration quotidienne — 2026-12-29

**Service Bus en SKU Basic (réduction des coûts fixes).** Le Bicep provisionnait un namespace
Standard (forfait horaire facturé même au repos), alors que le plan demande « Service Bus en
Basic tant que tu n'as pas besoin des topics » (J2 et section coûts).

- `infra/resources.bicep` : `sku: Basic` avec un commentaire qui rappelle quand repasser en
  Standard. Vérifié dans le code : une seule queue, aucun topic/abonnement, aucune session,
  transaction, ni message planifié ; la détection des doublons n'était pas activée non plus
  (le `MessageId = DocumentId` reste sans effet côté broker, comme avant). Les propriétés de la
  queue (`lockDuration` 5 min, `maxDeliveryCount` 5, DLQ à l'expiration, TTL 14 jours — le
  maximum en Basic) sont inchangées.
- KEDA (`azure-servicebus`, identité managée) et les rôles Data Sender / Data Receiver ne
  dépendent pas du SKU : rien à modifier. Depuis le 28/12, Event Grid ne livre plus vers
  Service Bus, donc aucune contrainte de ce côté non plus.
- Docs alignées : ADR-02 (`docs/decisions.md`), `docs/infrastructure.md` (schéma, tableau des
  ressources, tableau des coûts), `docs/architecture.md`.

**Vérifié** : `bicep build infra/main.bicep` sans erreur.
**Non vérifié** (pas d'accès Azure) : `azd provision` réel. Attention, Azure ne permet pas de
rétrograder un namespace existant Standard → Basic : sur un environnement déjà provisionné,
faire `azd down` puis `azd up` (ou supprimer le namespace). Vérifier ensuite le scale KEDA
(`scripts/load-test.sh`) et `GET /dead-letters`.

## Amélioration quotidienne — 2026-12-30

**Lecture défensive de l'événement Event Grid dans la Function d'ingestion (robustesse).**
`IngestBlob` lisait `data.url` avec `JsonDocument.Parse` puis `GetString()` sans garde : une
donnée qui n'est pas du JSON valide, ou un `url` numérique / objet, levait une exception, et
Event Grid relançait alors la livraison (10 tentatives sur 24 h) pour un résultat identique.
Le type d'événement n'était pas non plus contrôlé : seul le filtre de l'abonnement protégeait
d'un événement autre que `BlobCreated` (rejeu manuel, abonnement mal configuré).

- `BlobCreatedEventReader` (Core, `Messaging/`) : `IsBlobCreated(type)` (comparaison exacte
  avec `Microsoft.Storage.BlobCreated`) et `TryReadBlobUrl(data)` qui renvoie `null` — sans
  lever — pour une donnée vide, un JSON invalide ou non objet, un `url` absent, non textuel ou
  blanc. Placé dans Core pour être testable sans le SDK Functions.
- `IngestBlobFunction` : ignore avec un avertissement un événement d'un autre type, puis
  utilise le helper (méthode privée `ExtractBlobUrl` supprimée). Comportement inchangé pour un
  événement `BlobCreated` valide (même forme que celle envoyée par `scripts/local-ingest.sh`).
- Tests (`BlobCreatedEventReaderTests`) : donnée `BlobCreated` réelle, donnée vide, 12 données
  inexploitables, 5 cas de type d'événement.
- `docs/architecture.md` : ligne ajoutée au tableau de gestion des erreurs.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors, analyseurs xUnit sur `InlineData(null)`) /
`dotnet test tests/DocuRag.Core.Tests`, puis un dépôt de PDF via `scripts/local-ingest.sh` sur
la stack Docker pour confirmer que l'ingestion fonctionne toujours (`cloudEvent.Data` non nul,
`Type` bien renseigné par le déclencheur Event Grid en schéma CloudEvents).

## Amélioration quotidienne — 2026-12-31

**Métrique de consommation de tokens Azure OpenAI (J12, requête KQL n° 4).** La requête
« coût en tokens par jour » de `docs/kql.md` supposait une métrique `openai.tokens` qu'aucun
service n'émettait : elle ne pouvait rien renvoyer.

- `OpenAITokenMetrics` (Infrastructure/OpenAI) : meter `DocuRag.OpenAI`, compteur
  `docurag.openai.tokens` avec les tags `operation` (`chat` / `embedding`), `token.type`
  (`input` / `output`) et `model` (nom du déploiement). Les valeurs absentes ou ≤ 0 sont
  ignorées (Ollama ne renvoie pas toujours `usage`).
- `AzureOpenAIChatService` et `AzureOpenAIEmbeddingGenerator` lisent le champ `Usage` de la
  réponse (entrée + sortie pour le chat, entrée seule pour les embeddings).
- Meter abonné par OpenTelemetry dans l'API (chat + embedding de la question) et le worker
  (embeddings des chunks).
- `docs/kql.md` : requête n° 4 réécrite (nom réel, ventilation par jour / modèle / opération /
  type de token, `valueSum` comme la requête n° 6).
- 4 tests (`OpenAITokenMetricsTests`, 8 cas) via `MeterListener`, isolés par un nom de modèle
  propre à chaque test puisque le meter est statique.

**Non vérifié** : pas de SDK .NET ni NuGet dans l'environnement — ni build ni tests lancés.
À vérifier : `dotnet build` (warnings-as-errors ; propriétés `ChatCompletion.Usage` /
`OpenAIEmbeddingCollection.Usage` et `InputTokenCount` / `OutputTokenCount` en OpenAI 2.1.0) /
`dotnet test tests/DocuRag.Infrastructure.Tests`, puis la présence de la métrique dans
`customMetrics` une fois déployé (nom des `customDimensions` côté exporteur Azure Monitor).

## Amélioration quotidienne — 2027-01-01

**Alerte de budget provisionnée par le Bicep (plan J2 / § Maîtrise des coûts).** Le plan
demande « une alerte de budget dès le J2 » et `docs/infrastructure.md` annonçait déjà « alerte
de budget dès le provisionnement », mais aucune ressource ne la créait : il fallait y penser à
la main dans le portail, à chaque nouvel environnement.

- `infra/resources.bicep` : `Microsoft.Consumption/budgets` à la portée du resource group
  (seules les dépenses de `rg-{env}` comptent), mensuel, e-mail à 80 % du réel et à 100 % du
  prévisionnel. Ressource gratuite, qui prévient sans rien couper.
- Créé seulement si un e-mail est fourni (`budgetContactEmail`, vide par défaut) : un
  `azd up` sans configuration se comporte comme avant.
- `infra/main.bicep` + `main.parameters.json` : variables azd `AZURE_BUDGET_CONTACT_EMAIL`,
  `AZURE_BUDGET_AMOUNT` (défaut 10, dans la devise de facturation) et `AZURE_BUDGET_START_DATE`
  (facultatif ; vide = premier jour du mois du déploiement, calculé par `utcNow`).
- Docs : ligne dans le tableau des ressources et règle des coûts (`docs/infrastructure.md`),
  commande dans la section « Déployer sur Azure » du README.

**Vérifié** : `bicep build infra/main.bicep` sans erreur ni avertissement ;
`main.parameters.json` reste un JSON valide.
**Non vérifié** (pas d'accès Azure) : création réelle du budget. Points à surveiller : certains
types de souscription (crédits étudiants / sponsorisés) n'acceptent pas les budgets ; au
re-provisionnement d'un mois suivant, la date de début recalculée change — si Azure refuse
cette modification, fixer `azd env set AZURE_BUDGET_START_DATE 2027-01-01` (ou le mois de
création). Conversion en entier de `AZURE_BUDGET_AMOUNT` par azd supposée comme pour les
booléens existants.
