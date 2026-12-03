namespace PetroX.Api.Features.Auth;

public sealed record LoginRequest
{
    public string UserName { get; init; } = "";
    public string Password { get; init; } = "";
}

public sealed record InitialPasswordRequest
{
    public string UserName { get; init; } = "";
    public string Password { get; init; } = "";
    public string NewPassword { get; init; } = "";
    public string ConfirmPassword { get; init; } = "";
}
