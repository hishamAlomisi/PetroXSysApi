namespace PetroX.Api.Infrastructure;

public sealed record UserPermission(string ObjectName, string ControlName, bool Allowed);

public sealed record UserContext(long UserId, string UserName, string DisplayName, string PermissionGroupName, string FundName, long PermissionGroupId, IReadOnlyList<UserPermission> Permissions, int DisplayDecimalPlaces = 3)
{
    internal string NumberMask => DisplayDecimalPlaces == 0 ? "#,##0" : "#,##0." + new string('#', DisplayDecimalPlaces);
    public string DisplayNumber(decimal value) => Math.Round(value, DisplayDecimalPlaces, MidpointRounding.AwayFromZero)
        .ToString(NumberMask, System.Globalization.CultureInfo.InvariantCulture);

    public void Demand(string formName, string controlName = "")
    {
        if (!BackendPermissionRegistry.CanOpen(this, formName))
            throw new ApiException(4030, "ليس لديك صلاحية فتح هذه الشاشة.", null, 403);
        // Desktop applayPermissions builds a blacklist from every explicit denied control.
        if (Permissions.Any(p => p.ObjectName.Equals(formName, StringComparison.OrdinalIgnoreCase) &&
            p.ControlName.Equals(controlName, StringComparison.OrdinalIgnoreCase) && !p.Allowed))
            throw new ApiException(4030, "ليس لديك صلاحية لتنفيذ هذه العملية.", null, 403);
    }
}
