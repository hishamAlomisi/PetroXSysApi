namespace PetroX.Api.Infrastructure;

public sealed class ApiException(int statusCode, string message, string? field = null, int httpStatus = 400) : Exception(message)
{
    public int StatusCode { get; } = statusCode;
    public string? Field { get; } = field;
    public int HttpStatus { get; } = httpStatus;
    public object? Details { get; init; }
}
