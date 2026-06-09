using EmbeddingsService.Api;
using EmbeddingsService.Configuration;

namespace EmbeddingsService.Tests;

public sealed class InputValidatorTests
{
    private static readonly LimitsOptions Limits = new() { MaxInputLength = 10, MaxBatchSize = 3 };

    [Fact]
    public void ValidateSingle_null_or_empty_is_invalid_input()
    {
        Assert.Equal("invalid_input", InputValidator.ValidateSingle(null, Limits)!.Code);
        Assert.Equal("invalid_input", InputValidator.ValidateSingle("   ", Limits)!.Code);
    }

    [Fact]
    public void ValidateSingle_too_long_is_input_too_large()
    {
        Assert.Equal("input_too_large", InputValidator.ValidateSingle(new string('x', 11), Limits)!.Code);
    }

    [Fact]
    public void ValidateSingle_valid_returns_null()
    {
        Assert.Null(InputValidator.ValidateSingle("ok", Limits));
    }

    [Fact]
    public void ValidateBatch_empty_is_invalid_input()
    {
        Assert.Equal("invalid_input", InputValidator.ValidateBatch(Array.Empty<string>(), Limits)!.Code);
    }

    [Fact]
    public void ValidateBatch_too_many_is_batch_too_large()
    {
        var inputs = new[] { "a", "b", "c", "d" };
        Assert.Equal("batch_too_large", InputValidator.ValidateBatch(inputs, Limits)!.Code);
    }

    [Fact]
    public void ValidateBatch_one_too_long_is_input_too_large()
    {
        var inputs = new[] { "ok", new string('x', 11) };
        Assert.Equal("input_too_large", InputValidator.ValidateBatch(inputs, Limits)!.Code);
    }

    [Fact]
    public void ValidateBatch_valid_returns_null()
    {
        Assert.Null(InputValidator.ValidateBatch(new[] { "a", "b" }, Limits));
    }
}
