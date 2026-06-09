using System.Diagnostics;
using Serilog.Core;
using Serilog.Events;

namespace EmbeddingsService.Diagnostics;

/// <summary>Añade el <c>TraceId</c> de la actividad actual a los logs para correlación.</summary>
public sealed class TraceIdEnricher : ILogEventEnricher
{
    public void Enrich(LogEvent logEvent, ILogEventPropertyFactory propertyFactory)
    {
        var traceId = Activity.Current?.TraceId;
        if (traceId.HasValue && traceId.Value != default)
            logEvent.AddPropertyIfAbsent(propertyFactory.CreateProperty("TraceId", traceId.Value.ToString()));
    }
}
