using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;

namespace PetroX.Api.Infrastructure;

internal sealed record AccountCeilingState(long EntryId, bool HasLimits);

internal static class AccountCeilingGuard
{
    private const string StartSql = """
        SELECT AccountID,Amount INTO #PetroXLimits
        FROM (SELECT AccountID,Amount,ROW_NUMBER() OVER(PARTITION BY AccountID ORDER BY ID DESC) AS rn
              FROM dbo.tblAccountsSlating WITH(HOLDLOCK)) AS limits WHERE rn=1;
        CREATE UNIQUE CLUSTERED INDEX IX_PetroXLimits ON #PetroXLimits(AccountID);
        CREATE TABLE #PetroXBefore(ID bigint NOT NULL PRIMARY KEY,ParentID bigint,AccountID bigint,Amount float,MCAmount float,Debited int);
        CREATE TABLE #PetroXNewEntries(LastID bigint NOT NULL);
        CREATE TABLE #PetroXDebits(EntryID bigint NOT NULL,AccountID bigint NOT NULL,Debit decimal(38,16) NOT NULL);
        CREATE TABLE #PetroXExcluded(EntryID bigint NOT NULL PRIMARY KEY);
        IF @entry=0
            INSERT #PetroXNewEntries SELECT ISNULL(MAX(ID),0) FROM dbo.tblEntries WITH(UPDLOCK,HOLDLOCK);
        ELSE
            INSERT #PetroXBefore SELECT d.ID,d.ParentID,d.AccountID,d.Amount,d.MCAmount,ISNULL(e.Debited,0)
            FROM dbo.tblEntriesDetails AS d JOIN #PetroXLimits AS l ON l.AccountID=d.AccountID
            JOIN dbo.tblEntries AS e ON e.ID=d.ParentID
            WHERE d.Amount<0 AND d.ParentID=@entry OPTION(RECOMPILE);
        SELECT COUNT_BIG(*) FROM #PetroXLimits;
        """;

    private const string PendingSql = """
        ;WITH changed AS (
            SELECT DISTINCT d.ParentID,d.AccountID
            FROM dbo.tblEntriesDetails AS d JOIN #PetroXLimits AS l ON l.AccountID=d.AccountID
            JOIN dbo.tblEntries AS e ON e.ID=d.ParentID
            LEFT JOIN #PetroXBefore AS b ON b.ID=d.ID
            WHERE d.Amount<0 AND (@entry IS NULL OR d.ParentID=@entry OR
                  (@entry=0 AND d.ParentID>(SELECT LastID FROM #PetroXNewEntries)))
              AND (b.ID IS NULL OR b.ParentID<>d.ParentID OR b.AccountID<>d.AccountID OR
                   d.Amount<>b.Amount OR d.MCAmount<>b.MCAmount OR (b.Debited=0 AND e.Debited<>0))
        )
        INSERT #PetroXDebits
        SELECT c.ParentID,c.AccountID,-SUM(CONVERT(decimal(38,16),d.MCAmount))
        FROM changed AS c JOIN dbo.tblEntriesDetails AS d ON d.ParentID=c.ParentID AND d.AccountID=c.AccountID
        WHERE d.Amount<0 GROUP BY c.ParentID,c.AccountID OPTION(RECOMPILE);
        """;

    private const string ReviewSql = """
        ;WITH candidates AS (
            SELECT p.AccountID,l.Amount AS Ceiling,SUM(p.Debit) AS Debit
            FROM #PetroXDebits AS p JOIN #PetroXLimits AS l ON l.AccountID=p.AccountID
            GROUP BY p.AccountID,l.Amount
        )
        SELECT c.AccountID,ISNULL(a.AccountName,N''),CONVERT(float,c.Ceiling),
               CONVERT(float,b.Balance),CONVERT(float,c.Debit)
        FROM candidates AS c LEFT JOIN dbo.tblAccounts AS a ON a.ID=c.AccountID
        CROSS APPLY (
            SELECT ISNULL(SUM(CONVERT(decimal(38,16),v.MCAmount)),0) AS Balance
            FROM dbo.vewMain2 AS v WITH(HOLDLOCK)
            WHERE v.AccountID=c.AccountID
              AND NOT EXISTS(SELECT 1 FROM #PetroXExcluded AS x WHERE x.EntryID=v.EntryID)
              AND NOT EXISTS(SELECT 1 FROM #PetroXDebits AS p WHERE p.AccountID=c.AccountID AND p.EntryID<>0 AND p.EntryID=v.EntryID)
        ) AS b
        ORDER BY c.AccountID;
        """;

    private static readonly string[] FinancialPrefixes = ["accounting:", "station:", "voucher:", "daily-sales:"];

    internal static bool CanOverride(UserContext actor) =>
        actor.UserId == 3 || actor.UserName == "مدير النظام" || actor.PermissionGroupId == 1 ||
        actor.PermissionGroupName == "مدراء النظام" || actor.Permissions.Any(permission => permission.ControlName == "tS_slating" && permission.Allowed);

    public static async Task<AccountCeilingState?> BeginAsync(SqlConnection connection, SqlTransaction transaction, string operation, CancellationToken ct)
    {
        if (!FinancialPrefixes.Any(prefix => operation.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))) return null;
        await using (var appLock = new SqlCommand("DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource=N'PetroX:account-ceiling-posting',@LockMode='Exclusive',@LockOwner='Transaction',@LockTimeout=30000; SELECT @result;", connection, transaction))
        {
            if (Convert.ToInt32(await appLock.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture) < 0)
                throw new ApiException(4096, "تعذر حجز الحسابات للترحيل؛ أعد المحاولة.", null, 409);
        }
        var entryId = EntryId(operation);
        await using var command = new SqlCommand(StartSql, connection, transaction) { CommandTimeout = 40 };
        command.Parameters.Add("@entry", SqlDbType.BigInt).Value = entryId;
        var count = Convert.ToInt64(await command.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
        return new(entryId, count > 0);
    }

    public static async Task ValidateAsync(AccountCeilingState? state, object request, UserContext actor,
        SqlConnection connection, SqlTransaction transaction, CancellationToken ct)
    {
        if (state is null) return;
        await using (var command = new SqlCommand(PendingSql, connection, transaction) { CommandTimeout = 40 })
        {
            command.Parameters.Add("@entry", SqlDbType.BigInt).Value = state.EntryId;
            await command.ExecuteNonQueryAsync(ct);
        }
        if (state.HasLimits)
        {
            var confirm = request.GetType().GetProperty("ConfirmCreditLimit")?.GetValue(request) is true;
            var violations = new List<string>();
            await using (var command = new SqlCommand(ReviewSql, connection, transaction) { CommandTimeout = 40 })
            await using (var reader = await command.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                {
                    var ceiling = Convert.ToDecimal(reader.GetDouble(2), CultureInfo.InvariantCulture);
                    var balance = Convert.ToDecimal(reader.GetDouble(3), CultureInfo.InvariantCulture);
                    var debit = Convert.ToDecimal(reader.GetDouble(4), CultureInfo.InvariantCulture);
                    var available = ceiling + balance;
                    if (debit <= available) continue;
                    violations.Add($"الحساب «{reader.GetString(1)}» ({reader.GetInt64(0)})\nالسقف: {actor.DisplayNumber(ceiling)}    الرصيد قبل المستند: {actor.DisplayNumber(balance)}\nمدين المستند بالعملة الأساسية: {actor.DisplayNumber(debit)}    مقدار التجاوز: {actor.DisplayNumber(debit - available)}");
                }
            }
            if (violations.Count > 0)
            {
                var message = "تجاوز المستند سقف الحساب المدين.\n\n" + string.Join("\n\n", violations);
                var mayOverride = CanOverride(actor);
                if (!mayOverride) throw new ApiException(4032, message + "\n\nلا تملك صلاحية تجاوز سقف الحساب.", "accountId", 403);
                if (!confirm) throw new ApiException(4092, message + "\n\nهل توافق على تجاوز السقف وحفظ المستند كاملًا؟", "confirmCreditLimit", 409);
            }
        }
        await using var cleanup = new SqlCommand("DROP TABLE #PetroXBefore,#PetroXNewEntries,#PetroXDebits,#PetroXLimits,#PetroXExcluded;", connection, transaction);
        await cleanup.ExecuteNonQueryAsync(ct);
    }

    private static long EntryId(string operation)
    {
        var last = operation.AsSpan(operation.LastIndexOf(':') + 1);
        return long.TryParse(last, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : 0;
    }
}
