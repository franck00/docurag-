# Dockerfile de l'ingestion (DocuRag.Ingestion, Azure Function isolée) — stack Docker locale.
# Sur Azure, la Function tourne en Flex Consumption (déploiement azd, pas d'image).
# Contexte de build = racine du repo (voir docker-compose.yml).

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY Directory.Build.props ./
COPY src/DocuRag.Core/DocuRag.Core.csproj src/DocuRag.Core/
COPY src/DocuRag.Infrastructure/DocuRag.Infrastructure.csproj src/DocuRag.Infrastructure/
COPY src/DocuRag.Ingestion/DocuRag.Ingestion.csproj src/DocuRag.Ingestion/
RUN dotnet restore src/DocuRag.Ingestion/DocuRag.Ingestion.csproj

COPY src/DocuRag.Core/ src/DocuRag.Core/
COPY src/DocuRag.Infrastructure/ src/DocuRag.Infrastructure/
COPY src/DocuRag.Ingestion/ src/DocuRag.Ingestion/
RUN dotnet publish src/DocuRag.Ingestion/DocuRag.Ingestion.csproj \
    -c Release -o /home/site/wwwroot --no-restore

FROM mcr.microsoft.com/azure-functions/dotnet-isolated:4-dotnet-isolated10.0 AS final
ENV AzureWebJobsScriptRoot=/home/site/wwwroot \
    AzureFunctionsJobHost__Logging__Console__IsEnabled=true
COPY --from=build /home/site/wwwroot /home/site/wwwroot
