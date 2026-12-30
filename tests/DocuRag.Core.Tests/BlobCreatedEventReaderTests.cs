using System.Text;
using DocuRag.Core.Messaging;
using Xunit;

namespace DocuRag.Core.Tests;

public class BlobCreatedEventReaderTests
{
    private const string BlobUrl =
        "https://stdocurag.blob.core.windows.net/documents/ohada/acte-uniforme.pdf";

    private static ReadOnlyMemory<byte> Utf8(string json) => Encoding.UTF8.GetBytes(json);

    [Fact]
    public void TryReadBlobUrl_BlobCreatedData_ReturnsUrl()
    {
        // Même forme que la donnée envoyée par Blob Storage et par scripts/local-ingest.sh.
        var data = Utf8(
            $$"""{"api":"PutBlob","contentType":"application/pdf","blobType":"BlockBlob","url":"{{BlobUrl}}"}""");

        Assert.Equal(BlobUrl, BlobCreatedEventReader.TryReadBlobUrl(data));
    }

    [Fact]
    public void TryReadBlobUrl_EmptyData_ReturnsNull()
    {
        Assert.Null(BlobCreatedEventReader.TryReadBlobUrl(ReadOnlyMemory<byte>.Empty));
    }

    [Theory]
    [InlineData("pas du json")]
    [InlineData("{\"url\":")]
    [InlineData("[\"https://exemple/documents/a.pdf\"]")]
    [InlineData("\"https://exemple/documents/a.pdf\"")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("{\"api\":\"PutBlob\"}")]
    [InlineData("{\"url\":null}")]
    [InlineData("{\"url\":42}")]
    [InlineData("{\"url\":{\"href\":\"https://exemple/documents/a.pdf\"}}")]
    [InlineData("{\"url\":\"\"}")]
    [InlineData("{\"url\":\"   \"}")]
    public void TryReadBlobUrl_UnusableData_ReturnsNullWithoutThrowing(string json)
    {
        Assert.Null(BlobCreatedEventReader.TryReadBlobUrl(Utf8(json)));
    }

    [Theory]
    [InlineData("Microsoft.Storage.BlobCreated", true)]
    [InlineData("Microsoft.Storage.BlobDeleted", false)]
    [InlineData("microsoft.storage.blobcreated", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void IsBlobCreated_MatchesOnlyExactType(string? eventType, bool expected)
    {
        Assert.Equal(expected, BlobCreatedEventReader.IsBlobCreated(eventType));
    }
}
