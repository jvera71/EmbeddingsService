using System.Net.Http.Headers;
using System.Text;
using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Diagnostics;
using EmbeddingsService.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Webhooks;

/// <summary>
/// Hosted service que entrega las notificaciones pendientes del outbox con reintentos,
/// backoff exponencial y firma HMAC. Garantiza entrega "al menos una vez".
/// </summary>
public sealed class WebhookDispatcher : BackgroundService
{
    public const string HttpClientName = "webhooks";

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IHttpClientFactory _httpClientFactory;
    private readonly EmbeddingsMetrics _metrics;
    private readonly WebhookOptions _options;
    private readonly ILogger<WebhookDispatcher> _logger;

    public WebhookDispatcher(
        IServiceScopeFactory scopeFactory,
        IHttpClientFactory httpClientFactory,
        EmbeddingsMetrics metrics,
        IOptions<WebhookOptions> options,
        ILogger<WebhookDispatcher> logger)
    {
        _scopeFactory = scopeFactory;
        _httpClientFactory = httpClientFactory;
        _metrics = metrics;
        _options = options.Value;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!_options.Enabled)
        {
            _logger.LogInformation("Despachador de webhooks deshabilitado por configuración.");
            return;
        }

        var interval = TimeSpan.FromSeconds(Math.Max(1, _options.PollIntervalSeconds));

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await DispatchDueAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error en el ciclo del despachador de webhooks");
            }

            try
            {
                await Task.Delay(interval, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task DispatchDueAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var now = DateTimeOffset.UtcNow;
        var due = await db.WebhookDeliveries
            .Where(w => (w.Status == WebhookDeliveryStatus.Pending || w.Status == WebhookDeliveryStatus.Failed)
                        && w.NextAttemptAt <= now)
            .OrderBy(w => w.NextAttemptAt)
            .Take(50)
            .ToListAsync(ct).ConfigureAwait(false);

        if (due.Count == 0)
            return;

        var client = _httpClientFactory.CreateClient(HttpClientName);

        foreach (var delivery in due)
        {
            await TryDeliverAsync(client, delivery, ct).ConfigureAwait(false);
        }

        await db.SaveChangesAsync(ct).ConfigureAwait(false);
    }

    private async Task TryDeliverAsync(HttpClient client, WebhookDelivery delivery, CancellationToken ct)
    {
        delivery.Attempts++;
        delivery.UpdatedAt = DateTimeOffset.UtcNow;
        _metrics.RecordWebhookAttempt();

        if (!WebhookUrlValidator.IsAllowed(delivery.Url, _options, out var reason))
        {
            delivery.Status = WebhookDeliveryStatus.Undeliverable;
            delivery.LastError = reason;
            _logger.LogWarning("Webhook {Id} rechazado: {Reason}", delivery.Id, reason);
            return;
        }

        try
        {
            using var request = BuildRequest(delivery);
            using var response = await client.SendAsync(request, ct).ConfigureAwait(false);

            delivery.LastResponseCode = (int)response.StatusCode;

            if (response.IsSuccessStatusCode)
            {
                delivery.Status = WebhookDeliveryStatus.Delivered;
                delivery.LastError = null;
                _metrics.RecordWebhookDelivered();
                _logger.LogInformation("Webhook {Id} entregado (HTTP {Code})", delivery.Id, delivery.LastResponseCode);
                return;
            }

            ScheduleRetry(delivery, $"HTTP {delivery.LastResponseCode}");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ScheduleRetry(delivery, ex.Message);
        }
    }

    private void ScheduleRetry(WebhookDelivery delivery, string error)
    {
        delivery.LastError = error;

        if (delivery.Attempts >= _options.MaxRetries)
        {
            delivery.Status = WebhookDeliveryStatus.Undeliverable;
            _logger.LogWarning("Webhook {Id} marcado como Undeliverable tras {Attempts} intentos: {Error}",
                delivery.Id, delivery.Attempts, error);
            return;
        }

        var idx = Math.Min(delivery.Attempts - 1, _options.BackoffSeconds.Length - 1);
        var delaySeconds = _options.BackoffSeconds.Length > 0 ? _options.BackoffSeconds[idx] : 60;
        delivery.Status = WebhookDeliveryStatus.Failed;
        delivery.NextAttemptAt = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);

        _logger.LogWarning("Webhook {Id} fallo (intento {Attempts}): {Error}. Próximo intento en {Delay}s",
            delivery.Id, delivery.Attempts, error, delaySeconds);
    }

    private HttpRequestMessage BuildRequest(WebhookDelivery delivery)
    {
        var signature = WebhookSigner.Sign(delivery.PayloadJson, _options.SigningSecret);

        var request = new HttpRequestMessage(HttpMethod.Post, delivery.Url)
        {
            Content = new StringContent(delivery.PayloadJson, Encoding.UTF8)
        };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        request.Headers.TryAddWithoutValidation("X-Webhook-Id", delivery.Id);
        request.Headers.TryAddWithoutValidation("X-Timestamp", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString());
        if (!string.IsNullOrEmpty(signature))
            request.Headers.TryAddWithoutValidation("X-Signature", $"sha256={signature}");

        return request;
    }
}
