using System.Threading.Channels;
using EmbeddingsService.Configuration;
using Microsoft.Extensions.Options;

namespace EmbeddingsService.Jobs;

/// <summary>
/// Implementación de <see cref="IJobQueue"/> con un <see cref="Channel{T}"/> acotado.
/// Para escalado horizontal se sustituiría por un broker externo (RabbitMQ, Service Bus...).
/// </summary>
public sealed class ChannelJobQueue : IJobQueue
{
    private readonly Channel<string> _channel;

    public ChannelJobQueue(IOptions<WorkerOptions> options)
    {
        var capacity = Math.Max(1, options.Value.QueueCapacity);
        _channel = Channel.CreateBounded<string>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = false,
            SingleWriter = false
        });
    }

    public ValueTask<bool> TryEnqueueAsync(string jobId, CancellationToken ct)
    {
        // No bloqueante: devuelve false si la cola está llena. El JobDispatcher controla
        // el ritmo y reintenta en el siguiente ciclo, usando la BD como buffer durable.
        return ValueTask.FromResult(_channel.Writer.TryWrite(jobId));
    }

    public IAsyncEnumerable<string> DequeueAllAsync(CancellationToken ct)
        => _channel.Reader.ReadAllAsync(ct);

    /// <summary>Número de jobs actualmente en la cola en memoria (para métricas).</summary>
    public int Count => _channel.Reader.Count;
}
