using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EmbeddingsService.Tests;

/// <summary>
/// Factory que arranca la app en memoria con autenticación activa, una API key conocida
/// y una base de datos SQLite temporal aislada por instancia.
/// </summary>
public sealed class EmbeddingsAppFactory : WebApplicationFactory<Program>
{
    public const string ApiKey = "test-key-123";
    private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"emb-test-{Guid.NewGuid():n}.db");

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Database", $"Data Source={_dbPath}");
        builder.ConfigureAppConfiguration((_, config) =>
        {
            config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "true",
                ["Auth:ApiKeys:0"] = ApiKey,
                ["Webhooks:Enabled"] = "false",
                ["Worker:WorkerCount"] = "1"
            });
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { /* best effort */ }
    }
}

public sealed class ApiIntegrationTests : IClassFixture<EmbeddingsAppFactory>
{
    private readonly EmbeddingsAppFactory _factory;

    public ApiIntegrationTests(EmbeddingsAppFactory factory) => _factory = factory;

    private HttpClient Client() => _factory.CreateClient();

    [Fact]
    public async Task Health_is_public()
    {
        var resp = await Client().GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task OpenApi_document_is_available_and_lists_endpoints()
    {
        var resp = await Client().GetAsync("/openapi/v1.json");
        resp.EnsureSuccessStatusCode();

        var body = await resp.Content.ReadAsStringAsync();
        Assert.Contains("/v1/embeddings/jobs", body);
        Assert.Contains("ApiKey", body); // esquema de seguridad declarado
    }

    [Fact]
    public async Task Jobs_without_api_key_is_unauthorized()
    {
        var resp = await Client().PostAsJsonAsync("/v1/embeddings/jobs", new { inputs = new[] { "hola" } });
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    [Fact]
    public async Task Jobs_with_valid_api_key_is_accepted()
    {
        var client = Client();
        client.DefaultRequestHeaders.Add("X-Api-Key", EmbeddingsAppFactory.ApiKey);

        var resp = await client.PostAsJsonAsync("/v1/embeddings/jobs", new { inputs = new[] { "hola" } });

        Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
    }

    [Fact]
    public async Task Same_idempotency_key_returns_same_job()
    {
        var client = Client();
        client.DefaultRequestHeaders.Add("X-Api-Key", EmbeddingsAppFactory.ApiKey);
        client.DefaultRequestHeaders.Add("Idempotency-Key", "idem-001");

        var first = await PostJobAsync(client);
        var second = await PostJobAsync(client);

        Assert.Equal(first, second);
    }

    [Fact]
    public async Task Different_idempotency_keys_return_different_jobs()
    {
        var client = Client();
        client.DefaultRequestHeaders.Add("X-Api-Key", EmbeddingsAppFactory.ApiKey);

        client.DefaultRequestHeaders.Add("Idempotency-Key", "idem-A");
        var a = await PostJobAsync(client);

        client.DefaultRequestHeaders.Remove("Idempotency-Key");
        client.DefaultRequestHeaders.Add("Idempotency-Key", "idem-B");
        var b = await PostJobAsync(client);

        Assert.NotEqual(a, b);
    }

    [Fact]
    public async Task Batch_status_returns_found_and_notfound()
    {
        var client = Authed();
        var id1 = await PostJobAsync(client);
        var id2 = await PostJobAsync(client);

        var resp = await client.GetAsync($"/v1/embeddings/jobs?ids={id1},{id2},inexistente");
        resp.EnsureSuccessStatusCode();

        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal(2, doc.RootElement.GetProperty("results").GetArrayLength());
        var notFound = doc.RootElement.GetProperty("notFound").EnumerateArray().Select(e => e.GetString()).ToArray();
        Assert.Contains("inexistente", notFound);
    }

    [Fact]
    public async Task Update_webhook_on_existing_job_succeeds()
    {
        var client = Authed();
        var id = await PostJobAsync(client);

        var resp = await client.PutAsJsonAsync($"/v1/embeddings/jobs/{id}/webhook",
            new { callbackUrl = "https://example.com/hook" });

        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
    }

    [Fact]
    public async Task Update_webhook_with_insecure_url_is_rejected()
    {
        var client = Authed();
        var id = await PostJobAsync(client);

        var resp = await client.PutAsJsonAsync($"/v1/embeddings/jobs/{id}/webhook",
            new { callbackUrl = "http://insecure.example.com/hook" });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    [Fact]
    public async Task Update_webhook_on_missing_job_is_not_found()
    {
        var resp = await Authed().PutAsJsonAsync("/v1/embeddings/jobs/nope/webhook",
            new { callbackUrl = "https://example.com/hook" });

        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    [Fact]
    public async Task Test_webhook_with_valid_url_is_accepted()
    {
        var resp = await Authed().PostAsJsonAsync("/v1/webhooks/test",
            new { callbackUrl = "https://example.com/hook" });

        Assert.Equal(HttpStatusCode.Accepted, resp.StatusCode);
    }

    [Fact]
    public async Task Test_webhook_with_invalid_url_is_rejected()
    {
        var resp = await Authed().PostAsJsonAsync("/v1/webhooks/test",
            new { callbackUrl = "http://insecure.example.com/hook" });

        Assert.Equal(HttpStatusCode.BadRequest, resp.StatusCode);
    }

    private HttpClient Authed()
    {
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Api-Key", EmbeddingsAppFactory.ApiKey);
        return client;
    }

    private static async Task<string> PostJobAsync(HttpClient client)
    {
        var resp = await client.PostAsJsonAsync("/v1/embeddings/jobs", new { inputs = new[] { "hola" } });
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("jobId").GetString()!;
    }
}
