using System.Security.Cryptography;
using System.Text;

namespace EmbeddingsService.Webhooks;

/// <summary>Firma HMAC-SHA256 del cuerpo del webhook para que el cliente verifique autenticidad.</summary>
public static class WebhookSigner
{
    /// <summary>Devuelve la firma hexadecimal en minúsculas, o cadena vacía si no hay secreto.</summary>
    public static string Sign(string payload, string secret)
    {
        if (string.IsNullOrEmpty(secret))
            return string.Empty;

        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(secret));
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hash).ToLowerInvariant();
    }
}
