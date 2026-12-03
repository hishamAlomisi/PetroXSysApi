namespace PetroX.Api.Features.Messages;

public sealed record MessageDeviceRequest(string? Name);
public sealed record MessageDeviceDto(string DeviceId, string Token);
public sealed record MessageLeaseRequest(string Version, string? LeaseToken = null);
public sealed record MessageDeliveryRequest(string Version, string LeaseToken, string DeliveryKey);
public sealed record MessageAttemptRequest(string Version, string LeaseToken, string RequestId, IReadOnlyList<string> DeliveryKeys);
public sealed record PendingMessageDto(
    IReadOnlyDictionary<string, object?> Message,
    IReadOnlyDictionary<string, object?> Notification,
    string AccountName, IReadOnlyList<string> Phones, string Version,
    IReadOnlyList<string> DeliveredKeys, IReadOnlyList<string> RequiredDeliveryKeys,
    string SignedAmount, string SignedBalance, bool IsDebit, string GroupName = "");
public sealed record MessageClaimDto(string LeaseToken, int LeaseSeconds, PendingMessageDto Row);
public sealed record MessageCompletionDto(long Id, int MessageStatus);
