namespace EmbeddingsService.Configuration;

/// <summary>
/// Autenticación de clientes por API Key. Deshabilitada por defecto (opt-in): en producción
/// debe activarse y definir al menos una clave. Deja la puerta abierta a JWT Bearer en el futuro.
/// </summary>
public sealed class AuthOptions
{
    public const string SectionName = "Auth";

    /// <summary>Si está activa, todos los endpoints <c>/v1/*</c> exigen una API key válida.</summary>
    public bool Enabled { get; set; } = false;

    /// <summary>Nombre de la cabecera que transporta la API key.</summary>
    public string HeaderName { get; set; } = "X-Api-Key";

    /// <summary>Claves válidas. Obligatorio que haya al menos una si <see cref="Enabled"/>.</summary>
    public List<string> ApiKeys { get; set; } = new();
}
