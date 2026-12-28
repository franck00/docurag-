using System.Text.Json;
using DocuRag.Core.Messaging;
using Xunit;

namespace DocuRag.Core.Tests;

public class DocumentMessageValidatorTests
{
    private static DocumentMessage Valid() => new()
    {
        DocumentId = "ohada-acte-uniforme-pdf",
        BlobUrl = "https://stdocurag.blob.core.windows.net/documents/ohada/acte-uniforme.pdf",
        FileName = "acte-uniforme.pdf",
        DocumentType = "ohada",
    };

    [Fact]
    public void Validate_ValidMessage_NoErrors()
    {
        Assert.Empty(DocumentMessageValidator.Validate(Valid()));
    }

    [Fact]
    public void Validate_NullMessage_ReturnsError()
    {
        Assert.Single(DocumentMessageValidator.Validate(null));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_BlankFields_ReturnsOneErrorPerField(string? value)
    {
        var message = new DocumentMessage
        {
            DocumentId = value!,
            BlobUrl = value!,
            FileName = value!,
            DocumentType = value!,
        };

        var errors = DocumentMessageValidator.Validate(message);

        Assert.Equal(4, errors.Count);
        Assert.Contains(errors, e => e.Contains("'documentId'"));
        Assert.Contains(errors, e => e.Contains("'blobUrl'"));
        Assert.Contains(errors, e => e.Contains("'fileName'"));
        Assert.Contains(errors, e => e.Contains("'documentType'"));
    }

    [Theory]
    [InlineData("documents/ohada/acte.pdf")]
    [InlineData("ftp://stdocurag.blob.core.windows.net/documents/acte.pdf")]
    [InlineData("pas une url")]
    public void Validate_InvalidBlobUrl_ReturnsError(string blobUrl)
    {
        var message = new DocumentMessage
        {
            DocumentId = "id",
            BlobUrl = blobUrl,
            FileName = "acte.pdf",
            DocumentType = "ohada",
        };

        var errors = DocumentMessageValidator.Validate(message);

        Assert.Single(errors);
        Assert.Contains("'blobUrl'", errors[0]);
    }

    [Fact]
    public void Validate_JsonWithNullValues_PassesDeserialization_ButIsRejected()
    {
        // « required » n'exige que la présence de la propriété : null est accepté par
        // System.Text.Json, d'où la nécessité de valider avant de traiter.
        const string json =
            """{"documentId":null,"blobUrl":"https://x.blob.core.windows.net/documents/a.pdf","fileName":"a.pdf","documentType":"dgi"}""";

        var message = JsonSerializer.Deserialize<DocumentMessage>(json);

        Assert.NotNull(message);
        var errors = DocumentMessageValidator.Validate(message);
        Assert.Single(errors);
        Assert.Contains("'documentId'", errors[0]);
    }
}
