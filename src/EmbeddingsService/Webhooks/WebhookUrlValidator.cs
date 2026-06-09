using EmbeddingsService.Configuration;

namespace EmbeddingsService.Webhooks;

/// <summary>Valida que una URL de webhook es aceptable (esquema y allowlist de hosts, anti-SSRF).</summary>
public static class WebhookUrlValidator
{
    public static bool IsAllowed(string? url, WebhookOptions options, out string reason)
    {
        reason = string.Empty;

        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri))
        {
            reason = "URL inválida";
            return false;
        }

        if (uri.Scheme != Uri.UriSchemeHttps &&
            !(uri.Scheme == Uri.UriSchemeHttp && options.AllowInsecureHttp))
        {
            reason = "Sólo se permiten URLs https";
            return false;
        }

        if (options.AllowedHosts.Count > 0 &&
            !options.AllowedHosts.Contains(uri.Host, StringComparer.OrdinalIgnoreCase))
        {
            reason = $"Host '{uri.Host}' no está en la lista blanca";
            return false;
        }

        return true;
    }
}
