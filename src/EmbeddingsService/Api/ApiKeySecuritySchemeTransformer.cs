using EmbeddingsService.Auth;
using EmbeddingsService.Configuration;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi.Models;

namespace EmbeddingsService.Api;

/// <summary>
/// Declara en el documento OpenAPI el esquema de seguridad de API key (cabecera configurable),
/// para que la UI permita introducirla. Sólo añade la exigencia si la autenticación está activa.
/// </summary>
public sealed class ApiKeySecuritySchemeTransformer(IOptions<AuthOptions> auth) : IOpenApiDocumentTransformer
{
    public Task TransformAsync(OpenApiDocument document, OpenApiDocumentTransformerContext context, CancellationToken ct)
    {
        var options = auth.Value;
        var scheme = new OpenApiSecurityScheme
        {
            Type = SecuritySchemeType.ApiKey,
            In = ParameterLocation.Header,
            Name = options.HeaderName,
            Description = "API key del cliente (requerida cuando Auth:Enabled = true).",
            Reference = new OpenApiReference { Type = ReferenceType.SecurityScheme, Id = ApiKeyDefaults.Scheme }
        };

        document.Components ??= new OpenApiComponents();
        document.Components.SecuritySchemes[ApiKeyDefaults.Scheme] = scheme;

        if (options.Enabled)
        {
            document.SecurityRequirements.Add(new OpenApiSecurityRequirement
            {
                [scheme] = Array.Empty<string>()
            });
        }

        return Task.CompletedTask;
    }
}
