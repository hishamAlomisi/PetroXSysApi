namespace PetroX.Api.Infrastructure.Backend;

public sealed record BackendFieldDescriptor(string Name, string Label, string Type = "text", bool Required = false,
    bool ReadOnly = false, string Lookup = "", int? MaximumLength = null, decimal? Minimum = null, decimal? Maximum = null,
    IReadOnlyList<BackendChoice>? Choices = null, IReadOnlyList<BackendFieldDescriptor>? Fields = null);
public sealed record BackendChoice(string Value, string Label);
public sealed record BackendOperationDescriptor(string Id, string Title, string Method, string Route,
    string Kind, IReadOnlyList<BackendFieldDescriptor> Fields, string PermissionControl = "", bool RequiresVersion = false,
    bool RequiresConfirmation = false, IReadOnlyList<string>? AdditionalPermissionControls = null, bool RequiresAdministrator = false);
public sealed record BackendScreenDescriptor(string Id, string Title, string Domain, string PermissionForm,
    IReadOnlyList<string> MenuControls, IReadOnlyList<BackendOperationDescriptor> Operations);
