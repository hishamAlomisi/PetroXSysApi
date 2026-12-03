using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Lookups;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;

namespace PetroX.Api.Services;

public sealed class LookupService(Db db, BackendCache cache)
{
    public async Task<IReadOnlyList<AccountTreeOption>> AccountTreeAsync(UserContext actor, CancellationToken ct = default)
    {
        actor.Demand("frmAccountsReports");
        await using var connection = await db.OpenAsync(ct);
        var forbidden = await LoadForbiddenAccountIdsAsync(connection, null, actor, "report", ct);
        var accounts = await AllAccountsAsync(ct);
        var byNumber = accounts.GroupBy(a => a.Number).ToDictionary(g => g.Key, g => g.First());
        var visible = new HashSet<long>();
        foreach (var leaf in accounts.Where(a => a.Type == "فرعي" && !forbidden.Contains(a.Id) && byNumber.ContainsKey(a.Father)))
        {
            var current = leaf;
            var visited = new HashSet<long>();
            while (visited.Add(current.Id))
            {
                visible.Add(current.Id);
                if (!byNumber.TryGetValue(current.Father, out var parent) || parent.Id == current.Id) break;
                current = parent;
            }
        }
        return accounts.Where(a => visible.Contains(a.Id)).Select(a => new AccountTreeOption(a.Id, a.Number, a.Name,
            byNumber.TryGetValue(a.Father, out var parent) && parent.Id != a.Id && visible.Contains(parent.Id) ? parent.Id : null,
            a.Type, a.Type == "فرعي", a.BranchId)).ToList();
    }

    public async Task<IReadOnlyList<AccountOption>> AccountsAsync(UserContext actor, string purpose = "report", CancellationToken ct = default)
    {
        await using var connection = await db.OpenAsync(ct);
        var forbidden = await LoadForbiddenAccountIdsAsync(connection, null, actor, purpose, ct);
        var accounts = await AllAccountsAsync(ct);
        var numbers = accounts.Select(a => a.Number).ToHashSet(StringComparer.Ordinal);
        return accounts.Where(a => a.Type == "فرعي" && numbers.Contains(a.Father) && !forbidden.Contains(a.Id))
            .Select(a => new AccountOption(a.Id, a.Number, a.Name, 0, a.Type)).ToArray();
    }
    public async Task<IReadOnlyList<AccountTreeOption>> HierarchyAccountsAsync(UserContext actor,string purpose="report",CancellationToken ct=default)
    {
        var forbidden=await GetForbiddenAccountIdsAsync(actor,purpose,ct);var accounts=await AllAccountsAsync(ct);var byNumber=accounts.GroupBy(a=>a.Number).ToDictionary(g=>g.Key,g=>g.First());
        return accounts.Where(a=>a.Number!="0"&&!forbidden.Contains(a.Id)).Select(a=>new AccountTreeOption(a.Id,a.Number,a.Name,byNumber.TryGetValue(a.Father,out var parent)&&parent.Id!=a.Id?parent.Id:null,a.Type,a.Type=="فرعي")).ToArray();
    }

    public async Task<IReadOnlyList<AccountOption>> ParentAccountsAsync(UserContext actor, CancellationToken ct)
    {
        actor.Demand("frm_accounts");
        var denied = await GetForbiddenAccountIdsAsync(actor, "report", ct);
        var accounts = await AllAccountsAsync(ct);
        return accounts.Where(a => a.Type == "رئيسي" && !denied.Contains(a.Id))
            .OrderBy(a => a.Number, StringComparer.Ordinal)
            .Select(a => new AccountOption(a.Id, a.Number, a.Name, 0, a.Type)).ToArray();
    }

    public async Task<IReadOnlyList<AccountOption>> FundsAsync(UserContext actor, CancellationToken ct = default)
    {
        var accounts = await AllAccountsAsync(ct);
        var numbers = accounts.Select(a => a.Number).ToHashSet(StringComparer.Ordinal);
        var all = string.IsNullOrEmpty(actor.PermissionGroupName) || actor.PermissionGroupName == "مدراء النظام";
        return accounts.Where(a => a.Type == "فرعي" && a.Number.StartsWith("1211", StringComparison.Ordinal) && numbers.Contains(a.Father) && (all || a.Name == actor.FundName))
            .Select(a => new AccountOption(a.Id, a.Number, a.Name, 0, a.Type)).ToArray();
    }

    public Task<IReadOnlyList<CurrencyOption>> CurrenciesAsync(CancellationToken ct = default) => cache.GetAsync<IReadOnlyList<CurrencyOption>>(db.CacheScope, "currencies", "lookup", async token =>
    {
        await using var connection = await db.OpenAsync(token);
        var result = new List<CurrencyOption>();
        await using var command = new SqlCommand("SELECT ID,CurrencyName,ExchangePrice FROM dbo.tblCurrencies ORDER BY ID;", connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token))
            result.Add(new CurrencyOption(Convert.ToInt64(reader["ID"]), Convert.ToString(reader["CurrencyName"]) ?? "",
                reader["ExchangePrice"] is DBNull ? 0 : Convert.ToDecimal(reader["ExchangePrice"], CultureInfo.InvariantCulture), Convert.ToInt64(reader["ID"]) == 1));
        return result.ToArray();
    }, ct);

    private Task<IReadOnlyList<RawAccount>> AllAccountsAsync(CancellationToken ct) => cache.GetAsync<IReadOnlyList<RawAccount>>(db.CacheScope, "accounts", "canonical-lookup", async token =>
    {
        await using var connection = await db.OpenAsync(token);
        var result = new List<RawAccount>();
        await using var command = new SqlCommand("SELECT ID,AccountNumber,AccountName,FatherNumber,AccountType," +
            (await StatementService.HasAccountBranchAsync(connection,token)?"ISNULL(BranchID,0)":"0") +
            " FROM dbo.tblAccounts ORDER BY AccountNumber,ID", connection);
        await using var reader = await command.ExecuteReaderAsync(token);
        while (await reader.ReadAsync(token)) result.Add(new(Convert.ToInt64(reader[0]), Convert.ToString(reader[1]) ?? "", Convert.ToString(reader[2]) ?? "", Convert.ToString(reader[3]) ?? "", Convert.ToString(reader[4]) ?? "", Convert.ToInt64(reader[5])));
        return result.ToArray();
    }, ct);

    private sealed record RawAccount(long Id, string Number, string Name, string Father, string Type, long BranchId);

    public async Task<HashSet<long>> GetForbiddenAccountIdsAsync(UserContext actor, string purpose = "report", CancellationToken ct = default)
    {
        await using var connection = await db.OpenAsync(ct);
        return await LoadForbiddenAccountIdsAsync(connection, null, actor, purpose, ct);
    }

    public static async Task<HashSet<long>> LoadForbiddenAccountIdsAsync(SqlConnection connection, SqlTransaction? transaction, UserContext actor, string purpose, CancellationToken ct)
    {
        var permission = purpose switch
        {
            "debit" => "cmb_from_account", "credit" => "cmb_to_account", "report" => "ShowAccounts",
            _ => throw new ApiException(4000, "غرض قائمة الحسابات غير صحيح.", "purpose")
        };
        var denied = new HashSet<long>();
        if (actor.UserId == 3) return denied;
        await using var command = new SqlCommand("""
            SELECT g.AccountsList FROM dbo.tblAccountsGroups g
            WHERE NOT EXISTS(SELECT 1 FROM dbo.tblProtectedAccountsExceptions ex
              WHERE ex.AccountsGroupID=g.ID AND ex.AuthUserid=@user
                AND ex.pername IN ('AllProcess',@permission));
            """, connection, transaction);
        command.Parameters.Add("@user", SqlDbType.BigInt).Value = actor.UserId;
        command.Parameters.Add("@permission", SqlDbType.VarChar, 30).Value = permission;
        await using var reader = await command.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var list = Convert.ToString(reader[0]) ?? "";
            foreach (var item in list.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                if (long.TryParse(item, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) && id > 0) denied.Add(id);
        }
        return denied;
    }

    private static AccountOption ReadAccount(SqlDataReader reader) => new(Convert.ToInt64(reader["ID"]),
        Convert.ToString(reader["AccountNumber"]) ?? "", Convert.ToString(reader["AccountName"]) ?? "", 0, Convert.ToString(reader["AccountType"]) ?? "");
}
