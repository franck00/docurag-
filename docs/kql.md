# Requêtes KQL (Application Insights)

Cinq requêtes pour suivre le pipeline en production. À coller dans
Application Insights → Logs.

## 1. Latence P95 par opération

```kql
dependencies
| where timestamp > ago(24h)
| summarize p95 = percentile(duration, 95), count() by name
| order by p95 desc
```

## 2. Taux d'échec par opération

```kql
requests
| where timestamp > ago(24h)
| summarize total = count(), echecs = countif(success == false) by name
| extend tauxEchec = round(100.0 * echecs / total, 2)
| order by tauxEchec desc
```

## 3. Documents en dead-letter

```kql
traces
| where timestamp > ago(7d)
| where message has "dead-letter" or message has "DeadLetter"
| project timestamp, message, severityLevel
| order by timestamp desc
```

## 4. Coût en tokens par jour (Azure OpenAI)

```kql
// Compteur "docurag.openai.tokens" émis par l'API (chat) et le worker (embeddings),
// à partir du champ "usage" des réponses Azure OpenAI (meter DocuRag.OpenAI).
customMetrics
| where timestamp > ago(30d)
| where name == "docurag.openai.tokens"
| extend operation = tostring(customDimensions["operation"]),
         tokenType = tostring(customDimensions["token.type"]),
         model = tostring(customDimensions["model"])
| summarize tokens = sum(valueSum) by day = bin(timestamp, 1d), model, operation, tokenType
| order by day asc, model asc
```

Pour passer en coût, multiplier par le tarif du modèle (prix par million de tokens d'entrée /
de sortie de la grille Azure OpenAI de la région). Les noms exacts des `customDimensions`
(`token.type` avec un point) restent à confirmer côté exporteur Azure Monitor.

## 5. Trace de bout en bout d'un document

```kql
// Remplacer <operationId> par l'operation_Id vu dans une trace d'upload.
union requests, dependencies, traces
| where operation_Id == "<operationId>"
| project timestamp, itemType, name, message, duration, success
| order by timestamp asc
```

## 6. Métriques custom du worker (documents, chunks, latence d'embedding)

Émises par `DocumentProcessingMetrics` (meter `DocuRag.Worker`).

```kql
customMetrics
| where timestamp > ago(24h)
| where name in ("docurag.documents.processed", "docurag.chunks.generated", "docurag.embedding.duration")
| extend outcome = tostring(customDimensions["outcome"]),
         documentType = tostring(customDimensions["document.type"])
| summarize total = sum(valueSum), mesures = sum(valueCount),
            moyenne = sum(valueSum) / sum(valueCount)
    by name, outcome, documentType, bin(timestamp, 1h)
| order by timestamp desc
```

`moyenne` n'a de sens que pour `docurag.embedding.duration` (latence moyenne d'un lot, en ms).
