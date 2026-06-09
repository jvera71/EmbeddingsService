using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;

namespace EmbeddingsService.Tests;

/// <summary>
/// Valida el camino completo `Pending → Completed` contra un Ollama simulado por HTTP:
/// API → JobDispatcher → EmbeddingWorker → OllamaScheduler → OllamaEmbeddingProvider → /api/embed.
/// </summary>
public sealed class HappyPathIntegrationTests
{
    private sealed class HappyPathFactory(string ollamaUrl) : WebApplicationFactory<Program>
    {
        private readonly string _dbPath = Path.Combine(Path.GetTempPath(), $"emb-happy-{Guid.NewGuid():n}.db");

        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            // Estos se leen en el arranque (top-level) para fijar el HttpClient, así que van por
            // host configuration (UseSetting), garantizada en builder.Configuration desde el inicio.
            builder.UseSetting("ConnectionStrings:Database", $"Data Source={_dbPath}");
            builder.UseSetting("Ollama:BaseUrl", ollamaUrl);
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Auth:Enabled"] = "false",
                ["Webhooks:Enabled"] = "false",
                ["Worker:DispatchPollIntervalSeconds"] = "1"
            }));
        }

        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            try { if (File.Exists(_dbPath)) File.Delete(_dbPath); } catch { /* best effort */ }
        }
    }

    [Fact]
    public async Task Job_completes_with_embeddings_via_fake_ollama()
    {
        await using var ollama = await FakeOllamaServer.StartAsync();

        // Sanidad: el fake responde directamente.
        using (var probe = new HttpClient())
        {
            var tags = await probe.GetAsync($"{ollama.BaseUrl}/api/tags");
            Assert.True(tags.IsSuccessStatusCode, $"fake /api/tags status={tags.StatusCode} en {ollama.BaseUrl}");
        }

        await using var factory = new HappyPathFactory(ollama.BaseUrl);
        var client = factory.CreateClient();

        // Encola un job con dos textos.
        var create = await client.PostAsJsonAsync("/v1/embeddings/jobs", new { inputs = new[] { "hola", "mundo" } });
        create.EnsureSuccessStatusCode();
        using var createdDoc = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var jobId = createdDoc.RootElement.GetProperty("jobId").GetString()!;

        // Sondea hasta que termine (máx ~20 s).
        string? status = null;
        string finalJson = "";
        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(500);
            finalJson = await client.GetStringAsync($"/v1/embeddings/jobs/{jobId}");
            using var doc = JsonDocument.Parse(finalJson);
            status = doc.RootElement.GetProperty("status").GetString();
            if (status is "Completed" or "Failed") break;
        }

        Assert.True(status == "Completed",
            $"status={status}, embedCalls={ollama.EmbedCallCount}, body={finalJson}");

        using var final = JsonDocument.Parse(finalJson);
        var results = final.RootElement.GetProperty("results");
        Assert.Equal(2, results.GetArrayLength());
        Assert.Equal(3, results[0].GetProperty("dimensions").GetInt32());
        Assert.True(results[0].GetProperty("embedding").GetArrayLength() == 3);

        // El lote se resolvió con una única llamada a /api/embed.
        Assert.Equal(1, ollama.EmbedCallCount);
    }
}
