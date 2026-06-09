using Microsoft.Extensions.Options;

namespace EmbeddingsService.Configuration;

/// <summary>Reglas de coherencia para <see cref="AuthOptions"/>.</summary>
public sealed class AuthOptionsValidator : IValidateOptions<AuthOptions>
{
    public ValidateOptionsResult Validate(string? name, AuthOptions options)
    {
        if (options.Enabled && options.ApiKeys.Count == 0)
            return ValidateOptionsResult.Fail(
                "Auth:Enabled es true pero no se ha definido ninguna API key en Auth:ApiKeys.");

        if (string.IsNullOrWhiteSpace(options.HeaderName))
            return ValidateOptionsResult.Fail("Auth:HeaderName no puede estar vacío.");

        return ValidateOptionsResult.Success;
    }
}

/// <summary>Reglas de coherencia para <see cref="WebhookOptions"/>.</summary>
public sealed class WebhookOptionsValidator : IValidateOptions<WebhookOptions>
{
    public ValidateOptionsResult Validate(string? name, WebhookOptions options)
    {
        if (!options.Enabled)
            return ValidateOptionsResult.Success;

        if (options.MaxRetries < 1)
            return ValidateOptionsResult.Fail("Webhooks:MaxRetries debe ser >= 1 cuando los webhooks están activos.");

        if (options.BackoffSeconds is null || options.BackoffSeconds.Length == 0)
            return ValidateOptionsResult.Fail("Webhooks:BackoffSeconds no puede estar vacío cuando los webhooks están activos.");

        return ValidateOptionsResult.Success;
    }
}

/// <summary>Reglas de coherencia para <see cref="RetentionOptions"/>.</summary>
public sealed class RetentionOptionsValidator : IValidateOptions<RetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, RetentionOptions options)
    {
        if (options.Enabled && options.JobTtlHours < options.ResultPayloadTtlHours)
            return ValidateOptionsResult.Fail(
                "Retention:JobTtlHours debe ser >= Retention:ResultPayloadTtlHours.");

        return ValidateOptionsResult.Success;
    }
}

/// <summary>Reglas de coherencia para <see cref="OllamaOptions"/>.</summary>
public sealed class OllamaOptionsValidator : IValidateOptions<OllamaOptions>
{
    public ValidateOptionsResult Validate(string? name, OllamaOptions options)
    {
        if (!Uri.TryCreate(options.BaseUrl, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return ValidateOptionsResult.Fail("Ollama:BaseUrl debe ser una URL http(s) absoluta válida.");
        }

        return ValidateOptionsResult.Success;
    }
}
