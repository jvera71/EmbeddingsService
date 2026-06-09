using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace EmbeddingsService.Tests;

/// <summary>
/// Servidor HTTP mínimo que imita la API de Ollama (`/api/embed`, `/api/embeddings`, `/api/tags`)
/// para validar el camino real del proveedor sin un Ollama real. Escucha en un puerto dinámico.
/// </summary>
public sealed class FakeOllamaServer : IAsyncDisposable
{
    private readonly WebApplication _app;
    private int _embedCalls;

    public string BaseUrl { get; private set; } = string.Empty;
    public int EmbedCallCount => Volatile.Read(ref _embedCalls);

    private FakeOllamaServer(WebApplication app) => _app = app;

    public static async Task<FakeOllamaServer> StartAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        var server = new FakeOllamaServer(app);

        app.MapGet("/api/tags", () => Results.Ok(new { models = Array.Empty<object>() }));

        app.MapPost("/api/embed", async (HttpContext ctx) =>
        {
            Interlocked.Increment(ref server._embedCalls);
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body);
            var count = doc.RootElement.GetProperty("input").GetArrayLength();
            var embeddings = Enumerable.Range(0, count)
                .Select(_ => new[] { 0.11f, 0.22f, 0.33f })
                .ToArray();
            return Results.Json(new { model = "fake", embeddings });
        });

        app.MapPost("/api/embeddings", () => Results.Json(new { embedding = new[] { 0.11f, 0.22f, 0.33f } }));

        await app.StartAsync();
        server.BaseUrl = app.Services.GetRequiredService<IServer>()
            .Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return server;
    }

    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}
