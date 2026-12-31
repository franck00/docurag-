using System.Diagnostics.Metrics;
using DocuRag.Infrastructure.OpenAI;
using Xunit;

namespace DocuRag.Infrastructure.Tests;

public class OpenAITokenMetricsTests
{
    [Fact]
    public void Record_emits_input_and_output_tokens_with_tags()
    {
        using var recorder = new TokenRecorder("model-chat");

        OpenAITokenMetrics.Record(OpenAITokenMetrics.ChatOperation, "model-chat", 120, 35);

        Assert.Equal(120, recorder.Sum(OpenAITokenMetrics.InputTokenType, OpenAITokenMetrics.ChatOperation));
        Assert.Equal(35, recorder.Sum(OpenAITokenMetrics.OutputTokenType, OpenAITokenMetrics.ChatOperation));
        Assert.Equal(2, recorder.Count);
    }

    [Fact]
    public void Record_without_output_emits_only_input()
    {
        using var recorder = new TokenRecorder("model-embedding");

        OpenAITokenMetrics.Record(OpenAITokenMetrics.EmbeddingOperation, "model-embedding", 512, outputTokens: null);

        Assert.Equal(512, recorder.Sum(OpenAITokenMetrics.InputTokenType, OpenAITokenMetrics.EmbeddingOperation));
        Assert.Equal(0, recorder.Sum(OpenAITokenMetrics.OutputTokenType, OpenAITokenMetrics.EmbeddingOperation));
        Assert.Equal(1, recorder.Count);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(0, 0)]
    [InlineData(-5, -1)]
    public void Record_ignores_missing_or_non_positive_counts(int? input, int? output)
    {
        using var recorder = new TokenRecorder("model-no-usage");

        OpenAITokenMetrics.Record(OpenAITokenMetrics.ChatOperation, "model-no-usage", input, output);

        Assert.Equal(0, recorder.Count);
    }

    [Theory]
    [InlineData("", "model")]
    [InlineData(" ", "model")]
    [InlineData("chat", "")]
    public void Record_rejects_blank_operation_or_model(string operation, string model)
    {
        Assert.ThrowsAny<ArgumentException>(() => OpenAITokenMetrics.Record(operation, model, 1, 1));
    }

    /// <summary>
    /// Collecte les mesures du meter <c>DocuRag.OpenAI</c> pour un déploiement donné : le meter
    /// est statique et les tests tournent en parallèle, d'où un nom de modèle propre à chaque test.
    /// </summary>
    private sealed class TokenRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<(long Value, string? Operation, string? TokenType)> _measurements = [];
        private readonly string _model;

        public TokenRecorder(string model)
        {
            _model = model;
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == OpenAITokenMetrics.MeterName
                    && instrument.Name == OpenAITokenMetrics.TokensName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((_, value, tags, _) => Record(value, tags));
            _listener.Start();
        }

        public int Count
        {
            get
            {
                lock (_measurements)
                {
                    return _measurements.Count;
                }
            }
        }

        public long Sum(string tokenType, string operation)
        {
            lock (_measurements)
            {
                return _measurements
                    .Where(m => m.TokenType == tokenType && m.Operation == operation)
                    .Sum(m => m.Value);
            }
        }

        public void Dispose() => _listener.Dispose();

        private void Record(long value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            string? model = null, operation = null, tokenType = null;
            foreach (var tag in tags)
            {
                switch (tag.Key)
                {
                    case OpenAITokenMetrics.ModelTag: model = tag.Value as string; break;
                    case OpenAITokenMetrics.OperationTag: operation = tag.Value as string; break;
                    case OpenAITokenMetrics.TokenTypeTag: tokenType = tag.Value as string; break;
                }
            }

            if (model != _model)
            {
                return;
            }

            lock (_measurements)
            {
                _measurements.Add((value, operation, tokenType));
            }
        }
    }
}
