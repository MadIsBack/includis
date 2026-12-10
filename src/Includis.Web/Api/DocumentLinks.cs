using Includis.Application;
using Microsoft.AspNetCore.DataProtection;

namespace Includis.Web.Api;

/// <summary>
/// Zeitlich begrenzte Links auf Dokumente, damit das Werkstatt-Terminal Zeichnungen auch ohne Büro-Anmeldung
/// öffnen kann, ohne dass die Dateien öffentlich erreichbar sind.
/// </summary>
public sealed class DocumentLinks(IDataProtectionProvider provider, TimeProvider time)
{
    private readonly ITimeLimitedDataProtector _protector = provider.CreateProtector("Includis.Documents").ToTimeLimitedDataProtector();

    public string Create(Guid documentId) =>
        $"dokumente/{documentId}?t={Uri.EscapeDataString(_protector.Protect(documentId.ToString(), time.GetUtcNow().AddHours(8)))}";

    public bool IsValid(Guid documentId, string? token)
    {
        if (string.IsNullOrEmpty(token))
        {
            return false;
        }

        try
        {
            return _protector.Unprotect(token) == documentId.ToString();
        }
        catch (System.Security.Cryptography.CryptographicException)
        {
            return false;
        }
    }

    public static void Map(WebApplication app)
    {
        app.MapGet("/dokumente/{id:guid}", (Guid id, string? t, HttpContext http, DocumentLinks links, DocumentService documents) =>
        {
            if (http.User.Identity?.IsAuthenticated != true && !links.IsValid(id, t))
            {
                return Results.Unauthorized();
            }

            return documents.Open(id) is { } doc
                ? Results.Stream(doc.Content, doc.Document.ContentType, enableRangeProcessing: true)
                : Results.NotFound();
        });
    }
}
