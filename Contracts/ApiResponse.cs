using System.Text.Json.Serialization;
namespace PetroX.Api.Contracts;

public sealed record ApiError(int Code, string Message, string? Field = null);

public sealed record ApiResponse(bool Status, IReadOnlyList<string> Messages, IReadOnlyList<ApiError> Errors, object? Data, [property: JsonPropertyName("status_code")] int StatusCode)
{
    public static ApiResponse Success(object? data, IEnumerable<string>? messages = null, int statusCode = 2000) =>
        new(true, (messages ?? []).ToArray(), [], data, statusCode);
    public static ApiResponse Failure(int code, string message, string? field = null, object? data = null) =>
        new(false, [message], [new(code, message, field)], data, code);
}
