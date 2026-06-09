using EmbeddingsService.Configuration;

namespace EmbeddingsService.Api;

/// <summary>Validación de límites de las entradas. Devuelve null si es válida.</summary>
public static class InputValidator
{
    public static ErrorResponse? ValidateSingle(string? input, LimitsOptions limits)
    {
        if (string.IsNullOrWhiteSpace(input))
            return new ErrorResponse("invalid_input", "El campo 'input' es obligatorio.");

        if (input.Length > limits.MaxInputLength)
            return new ErrorResponse("input_too_large",
                $"El texto excede el máximo de {limits.MaxInputLength} caracteres.");

        return null;
    }

    public static ErrorResponse? ValidateBatch(IReadOnlyList<string> inputs, LimitsOptions limits)
    {
        if (inputs.Count == 0)
            return new ErrorResponse("invalid_input", "Debe indicar 'input' o 'inputs' con al menos un texto.");

        if (inputs.Count > limits.MaxBatchSize)
            return new ErrorResponse("batch_too_large",
                $"El lote excede el máximo de {limits.MaxBatchSize} textos.");

        foreach (var input in inputs)
        {
            if (input.Length > limits.MaxInputLength)
                return new ErrorResponse("input_too_large",
                    $"Un texto excede el máximo de {limits.MaxInputLength} caracteres.");
        }

        return null;
    }
}
