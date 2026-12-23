namespace TRex.GamePilot.Core.Domain;

public sealed record AppError(
    string Code,
    string Message,
    string? Detail = null);

public readonly record struct OperationResult<T>
{
    internal OperationResult(bool isSuccess, T? value, AppError? error)
    {
        IsSuccess = isSuccess;
        Value = value;
        Error = error;
    }

    public bool IsSuccess { get; }

    public bool IsFailure => !IsSuccess;

    public T? Value { get; }

    public AppError? Error { get; }
}

public static class OperationResult
{
    public static OperationResult<T> Success<T>(T value) => new(true, value, null);

    public static OperationResult<T> Failure<T>(string code, string message, string? detail = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new(false, default, new AppError(code, message, detail));
    }

    public static OperationResult<T> Failure<T>(AppError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new(false, default, error);
    }
}
