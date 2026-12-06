using FluentValidation;

namespace SmartHospital.Application.Common;

/// <summary>Outcome of an operation that can fail for reasons the user should read.</summary>
public class Result
{
    protected Result(string? error) => Error = error;

    public string? Error { get; }
    public bool Succeeded => Error is null;

    public static Result Ok() => new(null);
    public static Result Fail(string error) => new(error);
    public static Result<T> Ok<T>(T value) => new(value, null);
    public static Result<T> Fail<T>(string error) => new(default, error);
}

public sealed class Result<T> : Result
{
    private readonly T? _value;

    internal Result(T? value, string? error) : base(error) => _value = value;

    public T Value => Succeeded ? _value! : throw new InvalidOperationException(Error);
}

public static class ValidationExtensions
{
    /// <summary>Null when valid, otherwise the messages joined into one sentence list.</summary>
    public static string? ErrorFor<T>(this IValidator<T> validator, T instance)
    {
        var result = validator.Validate(instance);
        return result.IsValid ? null : string.Join(" ", result.Errors.Select(e => e.ErrorMessage).Distinct());
    }
}
