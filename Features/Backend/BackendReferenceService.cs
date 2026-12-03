using System.Data;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;

namespace PetroX.Api.Features.Backend;

public sealed class BackendReferenceService(Db db, BackendCache cache, LookupService lookups)
{
    private sealed record ReferenceDefinition(string Sql, string Family);
    // Only fixed, reviewed reference queries are accepted. Live stock, balances and
    // pump readings are deliberately absent; mutation services read those under locks.
    private static readonly IReadOnlyDictionary<string, ReferenceDefinition> Definitions = new Dictionary<string, ReferenceDefinition>(StringComparer.Ordinal)
    {
        ["pumps"] = new("SELECT id AS Id,pumpName AS Name,materialID AS MaterialId,portsCount AS PortsCount FROM dbo.tblPumps ORDER BY pumpName,id", "pumps"),
        ["materials"] = new("SELECT id AS Id,materialName AS Name,storageID AS StorageId FROM dbo.tblMaterials ORDER BY materialName,id", "materials"),
        ["workers"] = new("SELECT id AS Id,workerName AS Name,workTime AS WorkTimeId,accountID AS AccountId FROM dbo.tblWorkers ORDER BY workerName,id", "workers"),
        ["work-times"] = new("SELECT id AS Id,workTime AS Name FROM dbo.tblWorkTimes ORDER BY id", "work-times"),
        ["tanks"] = new("SELECT id AS Id,tankName AS Name,materialID AS MaterialId,capacityLiters AS CapacityLiters FROM dbo.tblStation_Tanks ORDER BY tankName,id", "tanks"),
        ["branches"] = new("SELECT ID AS Id,UserGroupName AS Name FROM dbo.tblUserGroup ORDER BY UserGroupName,ID", "branches"),
        ["account-groups"] = new("SELECT ID AS Id,AccountsGroupName AS Name FROM dbo.tblAccountsGroups ORDER BY AccountsGroupName,ID", "account-groups"),
        ["user-groups"] = new("SELECT ID AS Id,GroupName AS Name FROM dbo.tbl_PermissionsGroup ORDER BY GroupName,ID", "user-groups")
        ,["users"] = new("SELECT ID AS Id,UserName AS Name,UserGroupID AS BranchId FROM dbo.tblUsers ORDER BY UserName,ID", "permissions")
        ,["dashboard-items"] = new("SELECT ID AS Id,Title AS Name FROM dbo.tblDashboardItems ORDER BY SortOrder,ID", "settings")
        ,["settings"] = new("SELECT * FROM dbo.tblBasicSystemSettings WHERE id=1", "settings")
        ,["permissions"] = new("SELECT ID AS Id,ObjectName AS Form,thevalues AS Control FROM dbo.tblPermissions ORDER BY ID", "permissions")
    };

    public async Task<object> GetAsync(string family, UserContext actor, string purpose = "report", CancellationToken ct = default)
    {
        if(family=="times")family="work-times";
        if (family == "accounts") return await lookups.AccountsAsync(actor, purpose, ct);
        if (family == "account-numbers") return await lookups.HierarchyAccountsAsync(actor,purpose,ct);
        if (family == "account-parents") return await lookups.ParentAccountsAsync(actor,ct);
        if (family == "account-tree") return await lookups.HierarchyAccountsAsync(actor,purpose,ct);
        if (family == "permission-groups") family="user-groups";
        if (family == "reports") return await cache.GetAsync(db.CacheScope,"reports","definitions",_=>Task.FromResult(Features.ReportsBackend.ReportsBackendCatalog.Definitions),ct);
        if (family == "dashboard-items") actor.Demand("frm_DashboardItems");
        if (family == "permissions") actor.Demand("frm_permissions");
        if (family == "currencies") return await lookups.CurrenciesAsync(ct);
        if (!Definitions.TryGetValue(family, out var definition)) throw new ApiException(4040, "قائمة البيانات المطلوبة غير موجودة.", "family", 404);
        return await cache.GetAsync<IReadOnlyList<IReadOnlyDictionary<string, object>>>(db.CacheScope, definition.Family, "backend-reference", async token =>
        {
            await using var connection = await db.OpenAsync(token);
            await using var command = BackendSql.Command(connection, null, definition.Sql, 30);
            return await BackendSql.RowsAsync(command, token);
        }, ct);
    }

    public async Task<BackendRefreshResult> RefreshAsync(BackendRefreshRequest request, UserContext actor, CancellationToken ct = default)
    {
        var requested = request.Families is { Count: > 0 } ? request.Families : new[] { "accounts", "currencies", "pumps", "materials", "workers", "work-times", "tanks", "branches", "account-groups", "user-groups" };
        if (requested.Count > BackendCache.Families.Length || requested.Any(f => string.IsNullOrEmpty(f) || !BackendCache.Families.Contains(f, StringComparer.Ordinal)))
            throw new ApiException(4000, "حدد أسماء قوائم الكاش الصحيحة.", "families");
        var families = requested.Distinct(StringComparer.Ordinal).ToArray();
        cache.Invalidate(db.CacheScope, families);
        var refreshed = new List<string>();
        foreach (var family in families)
        {
            await GetAsync(family, actor, "report", ct);
            refreshed.Add(family);
        }
        return new(refreshed, cache.Status(db.CacheScope, families));
    }
}

public sealed record BackendRefreshRequest(IReadOnlyList<string>? Families = null);
public sealed record BackendRefreshResult(IReadOnlyList<string> Reloaded, IReadOnlyList<BackendCacheState> State);
