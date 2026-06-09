using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using EmbeddingsService.Configuration;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Auth;

/// <summary>Constantes del esquema de autenticación por API key.</summary>
public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
}

/// <summary>
/// Handler de autenticación por API key (cabecera configurable, por defecto <c>X-Api-Key</c>).
/// Si la autenticación está deshabilitada, admite todas las peticiones como anónimas.
/// La comparación de claves es de tiempo constante.
/// </summary>
public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly AuthOptions _auth;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptions<AuthOptions> auth)
        : base(options, logger, encoder)
    {
        _auth = auth.Value;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!_auth.Enabled)
            return Task.FromResult(AuthenticateResult.Success(CreateTicket("anonymous")));

        if (!Request.Headers.TryGetValue(_auth.HeaderName, out var provided) ||
            string.IsNullOrWhiteSpace(provided))
        {
            return Task.FromResult(AuthenticateResult.Fail($"Falta la cabecera '{_auth.HeaderName}'."));
        }

        var presented = provided.ToString();
        var valid = _auth.ApiKeys.Any(k => FixedTimeEquals(k, presented));

        return Task.FromResult(valid
            ? AuthenticateResult.Success(CreateTicket("api-client"))
            : AuthenticateResult.Fail("API key inválida."));
    }

    private AuthenticationTicket CreateTicket(string name)
    {
        var identity = new ClaimsIdentity(new[] { new Claim(ClaimTypes.Name, name) }, Scheme.Name);
        return new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var ba = Encoding.UTF8.GetBytes(a);
        var bb = Encoding.UTF8.GetBytes(b);
        return ba.Length == bb.Length && CryptographicOperations.FixedTimeEquals(ba, bb);
    }
}
