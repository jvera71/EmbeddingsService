using System.Text.Json;
using EmbeddingsService.Common;
using EmbeddingsService.Configuration;
using EmbeddingsService.Data;
using EmbeddingsService.Domain;
using EmbeddingsService.Embeddings;
using EmbeddingsService.Jobs;
using EmbeddingsService.Scheduling;
using EmbeddingsService.Webhooks;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Api;

/// <summary>Registro de los endpoints HTTP del servicio (Minimal API).</summary>
public static class EmbeddingsApi
{
    public static IEndpointRouteBuilder MapEmbeddingsApi(this IEndpointRouteBuilder app)
    {
        // Todos los endpoints /v1 exigen autenticación (el handler de API key admite todo
        // cuando Auth:Enabled = false). /health queda fuera de este grupo y es público.
        var v1 = app.MapGroup("/v1/embeddings").RequireAuthorization();

        v1.MapPost("/", GenerateImmediateAsync)
            .WithName("GenerateImmediate")
            .WithSummary("Genera un embedding de forma inmediata (síncrona).");

        v1.MapPost("/jobs", CreateJobAsync)
            .WithName("CreateJob")
            .WithSummary("Encola una generación de embeddings en segundo plano.");

        v1.MapGet("/jobs", GetJobsBatchAsync)
            .WithName("GetJobsBatch")
            .WithSummary("Consulta el estado de varios jobs por lote (?ids=a,b,c).");

        v1.MapGet("/jobs/{jobId}", GetJobAsync)
            .WithName("GetJob")
            .WithSummary("Consulta el estado y el resultado de un job.");

        v1.MapPut("/jobs/{jobId}/webhook", UpdateWebhookAsync)
            .WithName("UpdateJobWebhook")
            .WithSummary("Registra o actualiza la URL de webhook de un job.");

        // POST /v1/webhooks/test — fuera del grupo /v1/embeddings pero también autenticado.
        app.MapPost("/v1/webhooks/test", TestWebhookAsync)
            .RequireAuthorization()
            .WithName("TestWebhook")
            .WithSummary("Envía una notificación de webhook de prueba.");

        return app;
    }

    // POST /v1/embeddings
    private static async Task<Results<Ok<ImmediateEmbeddingResponse>, BadRequest<ErrorResponse>, ProblemHttpResult>>
        GenerateImmediateAsync(
            ImmediateEmbeddingRequest request,
            IOllamaScheduler scheduler,
            IOptions<OllamaOptions> options,
            IOptions<LimitsOptions> limits,
            CancellationToken ct)
    {
        var validation = InputValidator.ValidateSingle(request.Input, limits.Value);
        if (validation is not null)
            return TypedResults.BadRequest(validation);

        // Las peticiones inmediatas NO van directas a Ollama: se encolan en ALTA prioridad
        // (preemptando trabajo de fondo) y se sirven de una en una. Timeout acotado.
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.Value.ImmediateMaxWaitSeconds)));

        try
        {
            var result = await scheduler.SubmitAsync(
                request.Input!, request.Model, OllamaPriority.Realtime, timeoutCts.Token);

            return TypedResults.Ok(new ImmediateEmbeddingResponse(
                request.Model ?? options.Value.Model,
                result.Dimensions,
                result.Embedding));
        }
        catch (OllamaQueueFullException)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "Servicio saturado.", detail: "La cola de peticiones inmediatas está llena. Reintente más tarde.");
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status504GatewayTimeout,
                title: "Timeout esperando la generación del embedding.");
        }
        catch (Exception ex)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status503ServiceUnavailable,
                title: "El motor de inferencia no está disponible.", detail: ex.Message);
        }
    }

    // POST /v1/embeddings/jobs
    private static async Task<Results<Accepted<CreateJobResponse>, BadRequest<ErrorResponse>>>
        CreateJobAsync(
            CreateJobRequest request,
            [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
            AppDbContext db,
            IOptions<OllamaOptions> options,
            IOptions<LimitsOptions> limits,
            CancellationToken ct)
    {
        var inputs = NormalizeInputs(request);

        var validation = InputValidator.ValidateBatch(inputs, limits.Value);
        if (validation is not null)
            return TypedResults.BadRequest(validation);

        var key = string.IsNullOrWhiteSpace(idempotencyKey) ? null : idempotencyKey.Trim();

        // Idempotencia: si ya existe un job con esta clave, se devuelve el existente.
        if (key is not null)
        {
            var existing = await db.Jobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.IdempotencyKey == key, ct);
            if (existing is not null)
                return Accepted(existing);
        }

        var now = DateTimeOffset.UtcNow;
        var job = new EmbeddingJob
        {
            Model = string.IsNullOrWhiteSpace(request.Model) ? options.Value.Model : request.Model!,
            InputsJson = AppJson.Serialize(inputs),
            CallbackUrl = request.CallbackUrl,
            MetadataJson = request.Metadata.HasValue ? request.Metadata.Value.GetRawText() : null,
            Status = JobStatus.Pending,
            NextAttemptAt = now,
            IdempotencyKey = key
        };

        // El job queda persistido en estado Pending; el JobDispatcher lo encolará en su próximo
        // ciclo (la BD actúa como buffer durable). No se encola directamente aquí.
        db.Jobs.Add(job);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException) when (key is not null)
        {
            // Carrera: otra petición concurrente con la misma clave insertó primero.
            db.ChangeTracker.Clear();
            var existing = await db.Jobs.AsNoTracking()
                .FirstOrDefaultAsync(j => j.IdempotencyKey == key, ct);
            if (existing is not null)
                return Accepted(existing);
            throw;
        }

        return Accepted(job);

        static Accepted<CreateJobResponse> Accepted(EmbeddingJob j)
        {
            var response = new CreateJobResponse(
                j.Id, j.Status.ToString(), $"/v1/embeddings/jobs/{j.Id}", j.CreatedAt);
            return TypedResults.Accepted(response.StatusUrl, response);
        }
    }

    // GET /v1/embeddings/jobs/{jobId}
    private static async Task<Results<Ok<JobStatusResponse>, NotFound<ErrorResponse>>>
        GetJobAsync(string jobId, AppDbContext db, CancellationToken ct)
    {
        var job = await db.Jobs.AsNoTracking().FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null)
            return TypedResults.NotFound(new ErrorResponse("not_found", "Job no encontrado."));

        return TypedResults.Ok(MapJobStatus(job));
    }

    // GET /v1/embeddings/jobs?ids=a,b,c
    private static async Task<Results<Ok<BatchJobStatusResponse>, BadRequest<ErrorResponse>>>
        GetJobsBatchAsync(string? ids, AppDbContext db, IOptions<LimitsOptions> limits, CancellationToken ct)
    {
        var requested = (ids ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct()
            .ToArray();

        if (requested.Length == 0)
            return TypedResults.BadRequest(new ErrorResponse("invalid_input", "Indique 'ids' separados por comas."));

        if (requested.Length > limits.Value.MaxStatusQueryIds)
            return TypedResults.BadRequest(new ErrorResponse("too_many_ids",
                $"Máximo {limits.Value.MaxStatusQueryIds} ids por consulta."));

        var jobs = await db.Jobs.AsNoTracking()
            .Where(j => requested.Contains(j.Id))
            .ToListAsync(ct);

        var found = jobs.Select(MapJobStatus).ToArray();
        var foundIds = jobs.Select(j => j.Id).ToHashSet();
        var notFound = requested.Where(id => !foundIds.Contains(id)).ToArray();

        return TypedResults.Ok(new BatchJobStatusResponse(found, notFound));
    }

    // PUT /v1/embeddings/jobs/{jobId}/webhook
    private static async Task<Results<Ok<UpdateWebhookResponse>, BadRequest<ErrorResponse>, NotFound<ErrorResponse>>>
        UpdateWebhookAsync(
            string jobId,
            UpdateWebhookRequest request,
            AppDbContext db,
            IOptions<WebhookOptions> webhookOptions,
            CancellationToken ct)
    {
        if (!WebhookUrlValidator.IsAllowed(request.CallbackUrl, webhookOptions.Value, out var reason))
            return TypedResults.BadRequest(new ErrorResponse("invalid_callback_url", reason));

        var job = await db.Jobs.FirstOrDefaultAsync(j => j.Id == jobId, ct);
        if (job is null)
            return TypedResults.NotFound(new ErrorResponse("not_found", "Job no encontrado."));

        job.CallbackUrl = request.CallbackUrl;
        job.UpdatedAt = DateTimeOffset.UtcNow;
        await db.SaveChangesAsync(ct);

        return TypedResults.Ok(new UpdateWebhookResponse(job.Id, request.CallbackUrl!));
    }

    // POST /v1/webhooks/test
    private static async Task<Results<Accepted<WebhookTestResponse>, BadRequest<ErrorResponse>>>
        TestWebhookAsync(
            WebhookTestRequest request,
            AppDbContext db,
            IOptions<WebhookOptions> webhookOptions,
            CancellationToken ct)
    {
        if (!WebhookUrlValidator.IsAllowed(request.CallbackUrl, webhookOptions.Value, out var reason))
            return TypedResults.BadRequest(new ErrorResponse("invalid_callback_url", reason));

        var webhookId = Guid.NewGuid().ToString("n");
        var payload = AppJson.Serialize(new
        {
            webhookId,
            type = "webhook.test",
            message = "Notificación de prueba de EmbeddingsService.",
            timestamp = DateTimeOffset.UtcNow
        });

        db.WebhookDeliveries.Add(new WebhookDelivery
        {
            Id = webhookId,
            JobId = "test",
            Url = request.CallbackUrl!,
            PayloadJson = payload,
            Status = WebhookDeliveryStatus.Pending,
            NextAttemptAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync(ct);

        // El WebhookDispatcher la entregará (firmada) en su próximo ciclo.
        return TypedResults.Accepted($"/v1/embeddings/jobs/test", new WebhookTestResponse(webhookId, "queued"));
    }

    private static JobStatusResponse MapJobStatus(EmbeddingJob job)
    {
        JobResultDto[]? results = null;
        if (job.Status == JobStatus.Completed && job.ResultsJson is not null)
        {
            var parsed = AppJson.Deserialize<EmbeddingResult[]>(job.ResultsJson);
            results = parsed?
                .Select(r => new JobResultDto(r.Input, r.Dimensions, r.Embedding))
                .ToArray();
        }

        var error = job.Status == JobStatus.Failed
            ? new JobErrorDto(job.ErrorCode ?? "error", job.ErrorMessage ?? "Error desconocido")
            : null;

        JsonElement? metadata = null;
        if (!string.IsNullOrWhiteSpace(job.MetadataJson))
        {
            using var doc = JsonDocument.Parse(job.MetadataJson);
            metadata = doc.RootElement.Clone();
        }

        return new JobStatusResponse(
            job.Id, job.Status.ToString(), job.Model,
            job.CreatedAt, job.CompletedAt, results, error, metadata);
    }

    private static string[] NormalizeInputs(CreateJobRequest request)
    {
        var list = new List<string>();
        if (!string.IsNullOrWhiteSpace(request.Input))
            list.Add(request.Input!);
        if (request.Inputs is not null)
            list.AddRange(request.Inputs.Where(s => !string.IsNullOrWhiteSpace(s)));
        return list.ToArray();
    }
}
