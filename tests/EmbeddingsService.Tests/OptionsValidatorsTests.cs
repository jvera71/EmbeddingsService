using EmbeddingsService.Configuration;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Tests;

public sealed class OptionsValidatorsTests
{
    [Fact]
    public void Auth_enabled_without_keys_fails()
    {
        var result = new AuthOptionsValidator().Validate(null, new AuthOptions { Enabled = true });
        Assert.True(result.Failed);
    }

    [Fact]
    public void Auth_enabled_with_keys_succeeds()
    {
        var options = new AuthOptions { Enabled = true, ApiKeys = { "k1" } };
        Assert.True(new AuthOptionsValidator().Validate(null, options).Succeeded);
    }

    [Fact]
    public void Auth_disabled_succeeds_even_without_keys()
    {
        Assert.True(new AuthOptionsValidator().Validate(null, new AuthOptions { Enabled = false }).Succeeded);
    }

    [Fact]
    public void Webhooks_enabled_without_backoff_fails()
    {
        var options = new WebhookOptions { Enabled = true, MaxRetries = 3, BackoffSeconds = Array.Empty<int>() };
        Assert.True(new WebhookOptionsValidator().Validate(null, options).Failed);
    }

    [Fact]
    public void Ollama_invalid_baseurl_fails()
    {
        var options = new OllamaOptions { BaseUrl = "not-a-url" };
        Assert.True(new OllamaOptionsValidator().Validate(null, options).Failed);
    }

    [Fact]
    public void Ollama_valid_baseurl_succeeds()
    {
        var options = new OllamaOptions { BaseUrl = "http://localhost:11434" };
        Assert.True(new OllamaOptionsValidator().Validate(null, options).Succeeded);
    }
}
