using System.Data;
using Microsoft.Data.SqlClient;

namespace PetroX.Api.Infrastructure.Backend;

public enum PostingAccountRole { Sales, InventoryAsset, CostOfSales, SalesReturns, FuelPriceDifference }

/// <summary>Resolves reviewed account roles under the caller's transaction, never from cache or unstable IDs.</summary>
public static class PostingAccountResolver
{
    public static async Task<long> ResolveAsync(SqlConnection connection,SqlTransaction? transaction,PostingAccountRole role,CancellationToken ct=default)
    {
        var (column,defaultNumber,prefix)=role switch
        {
            PostingAccountRole.Sales => ("SalesAccountNumber","431","43"),
            PostingAccountRole.InventoryAsset => ("","12375","1237"),
            PostingAccountRole.CostOfSales => ("CostOfSalesAccountNumber","328","32"),
            PostingAccountRole.SalesReturns => ("SalesReturnsAccountNumber","326","32"),
            PostingAccountRole.FuelPriceDifference => ("FuelPriceDifferenceAccountNumber","329","32"),
            _ => throw new ArgumentOutOfRangeException(nameof(role))
        };
        var number=defaultNumber;
        if(column.Length>0)
        {
            using var settings=BackendSql.Command(connection,transaction,"IF OBJECT_ID(N'dbo.tblBasicSystemSettings',N'U') IS NULL SELECT CAST(NULL AS nvarchar(150)); ELSE SELECT "+column+" FROM dbo.tblBasicSystemSettings WITH(HOLDLOCK) WHERE id=1;");
            number=BackendSql.Text(await settings.ExecuteScalarAsync(ct)).Trim();
            if(number.Length==0)throw new ApiException(4096,"حدد حساباً صالحاً في التهيئة الأساسية قبل تنفيذ العملية: "+column,column,409);
        }
        if(!number.StartsWith(prefix,StringComparison.Ordinal))throw new ApiException(4096,"حساب الترحيل لا ينتمي إلى المجموعة المطلوبة؛ راجع التهيئة الأساسية.",column.Length==0?"inventoryAccount":column,409);
        using var command=BackendSql.Command(connection,transaction,"SELECT TOP 2 a.id,a.accountType FROM dbo.tblAccounts a WITH(HOLDLOCK) WHERE LTRIM(RTRIM(a.accountNumber))=@number AND EXISTS(SELECT 1 FROM dbo.tblAccounts p WITH(HOLDLOCK) WHERE p.accountNumber=a.fatherNumber);");
        BackendSql.Parameter(command,"@number",SqlDbType.NVarChar,number,150);
        var rows=await BackendSql.RowsAsync(command,ct);
        if(rows.Count!=1||BackendSql.Text(rows[0]["accountType"]).Trim()!="فرعي")throw new ApiException(4096,"حساب الترحيل غير موجود أو مكرر أو ليس حساباً فرعياً صالحاً: "+number,column.Length==0?"inventoryAccount":column,409);
        return BackendSql.Id(rows[0]["id"]);
    }
}
