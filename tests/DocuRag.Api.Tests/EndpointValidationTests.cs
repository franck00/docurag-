using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using DocuRag.Core.Contracts;
using DocuRag.Core.Models;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace DocuRag.Api.Tests;

/// <summary>
/// Tests d'intégration HTTP des endpoints <c>/ask</c> et <c>/dead-letters</c> : l'API réelle
/// (routage, binding, validation) tourne en mémoire, seuls les services Azure (embeddings,
/// Cosmos, chat, dead-letter queue) sont remplacés par des faux qui comptent leurs appels.
/// Vérifie surtout qu'une requête invalide est rejetée en 400 AVANT tout appel payant.
/// </summary>
public sealed class EndpointValidationTests : IDisposable
{
    private readonly CountingEmbeddings _embeddings = new();
    private readonly CountingVectorStore _store = new();
    private readonly CountingChat _chat = new();
    private readonly CountingDeadLetterInspector _inspector = new();
    private readonly WebApplicationFactory<Program> _factory;

    public EndpointValidationTests()
    {
        _factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                // Dernier enregistrement gagnant : remplace les implémentations Azure.
                services.AddSingleton<IEmbeddingGenerator>(_embeddings);
                services.AddSingleton<IVectorStore>(_store);
                services.AddSingleton<IChatCompletionService>(_chat);
                services.AddSingleton<IDeadLetterInspector>(_inspector);
            }));
    }

    public void Dispose() => _factory.Dispose();

    public static TheoryData<string, int> InvalidAskRequests => new()
    {
        { "", 5 },
        { "   ", 5 },
        { new string('a', AskRequestValidator.MaxQuestionLength + 1), 5 },
        { "Quel est le taux de TVA ?", -1 },
        { "Quel est le taux de TVA ?", AskRequestValidator.MaxTopK + 1 },
    };

    [Theory]
    [MemberData(nameof(InvalidAskRequests))]
    public async Task Ask_InvalidRequest_Returns400WithoutCallingAzure(string question, int topK)
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync("/ask", new { question, topK });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.False(string.IsNullOrEmpty(body.RootElement.GetProperty("error").GetString()));
        Assert.True(body.RootElement.GetProperty("errors").GetArrayLength() >= 1);

        Assert.Equal(0, _embeddings.Calls);
        Assert.Equal(0, _store.SearchCalls);
        Assert.Equal(0, _chat.Calls);
    }

    [Fact]
    public async Task Ask_ValidRequest_ReturnsSourcedAnswer()
    {
        var client = _factory.CreateClient();

        var response = await client.PostAsJsonAsync(
            "/ask", new { question = "Quel est le taux de TVA ?", topK = 3 });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var answer = await response.Content.ReadFromJsonAsync<AskResponse>();
        Assert.NotNull(answer);
        Assert.Equal(CountingChat.Answer, answer.Answer);
        var source = Assert.Single(answer.Sources);
        Assert.Equal("cgi-2024.pdf", source.FileName);
        Assert.Equal(12, source.Page);

        Assert.Equal(1, _embeddings.Calls);
        Assert.Equal(1, _store.SearchCalls);
        Assert.Equal(3, _store.LastTopK);
        Assert.Equal(1, _chat.Calls);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(101)]
    public async Task DeadLetters_MaxOutOfRange_Returns400WithoutPeeking(int max)
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync($"/dead-letters?max={max}");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains("max", await response.Content.ReadAsStringAsync());
        Assert.Equal(0, _inspector.Calls);
    }

    [Fact]
    public async Task DeadLetters_WithoutMax_PeeksTwentyAndReturnsEntries()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/dead-letters");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var entries = await response.Content.ReadFromJsonAsync<List<DeadLetterEntry>>();
        var entry = Assert.Single(entries!);
        Assert.Equal("InvalidPayload", entry.Reason);
        Assert.Equal(1, _inspector.Calls);
        Assert.Equal(20, _inspector.LastMax);
    }

    [Fact]
    public async Task DeadLetters_WithMax_ForwardsValue()
    {
        var client = _factory.CreateClient();

        var response = await client.GetAsync("/dead-letters?max=100");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(100, _inspector.LastMax);
    }

    private sealed class CountingEmbeddings : IEmbeddingGenerator
    {
        private int _calls;

        public int Calls => _calls;

        public int Dimensions => 4;

        public Task<IReadOnlyList<float[]>> EmbedBatchAsync(
            IReadOnlyList<string> inputs, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult<IReadOnlyList<float[]>>(
                inputs.Select(_ => new float[] { 1, 0, 0, 0 }).ToList());
        }

        public Task<float[]> EmbedAsync(string input, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(new float[] { 1, 0, 0, 0 });
        }
    }

    private sealed class CountingVectorStore : IVectorStore
    {
        private int _searchCalls;

        public int SearchCalls => _searchCalls;

        public int LastTopK { get; private set; }

        public Task UpsertDocumentAsync(DocumentRecord document, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<DocumentRecord?> GetDocumentAsync(string id, CancellationToken cancellationToken = default) =>
            Task.FromResult<DocumentRecord?>(null);

        public Task<IReadOnlyList<DocumentRecord>> ListDocumentsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<DocumentRecord>>([]);

        public Task UpsertChunksAsync(
            IReadOnlyList<DocumentChunk> chunks, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;

        public Task<int> DeleteChunksFromAsync(
            string documentId, int fromChunkIndex, CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<IReadOnlyList<VectorSearchResult>> SearchAsync(
            float[] queryVector,
            int topK,
            string? documentType = null,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _searchCalls);
            LastTopK = topK;
            var chunk = new DocumentChunk
            {
                Id = "doc-1-0",
                DocumentId = "doc-1",
                ChunkIndex = 0,
                FileName = "cgi-2024.pdf",
                DocumentType = "dgi",
                Page = 12,
                Content = "Le taux normal de la TVA est fixé à 17,5 %.",
            };
            return Task.FromResult<IReadOnlyList<VectorSearchResult>>(
                [new VectorSearchResult(chunk, 0.91)]);
        }
    }

    private sealed class CountingChat : IChatCompletionService
    {
        public const string Answer = "Le taux normal est de 17,5 % [cgi-2024.pdf p.12].";

        private int _calls;

        public int Calls => _calls;

        public Task<string> CompleteAsync(
            string systemPrompt, string userPrompt, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            return Task.FromResult(Answer);
        }
    }

    private sealed class CountingDeadLetterInspector : IDeadLetterInspector
    {
        private int _calls;

        public int Calls => _calls;

        public int LastMax { get; private set; }

        public Task<IReadOnlyList<DeadLetterEntry>> PeekAsync(
            int maxMessages, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            LastMax = maxMessages;
            return Task.FromResult<IReadOnlyList<DeadLetterEntry>>(
            [
                new DeadLetterEntry
                {
                    MessageId = "msg-1",
                    SequenceNumber = 42,
                    Reason = "InvalidPayload",
                    ErrorDescription = "Le champ 'blobUrl' doit être une URL http(s) absolue.",
                    DeliveryCount = 1,
                    EnqueuedAt = DateTimeOffset.UnixEpoch,
                },
            ]);
        }
    }
}
