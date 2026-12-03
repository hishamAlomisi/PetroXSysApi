using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Services;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    private sealed record DocumentDefinition(string Form, string Table, string Type, string RowsTable, string RowsKey, string MovementMethod);
    private static DocumentDefinition Document(string kind) => kind switch
    {
        "purchases" => new("frmBuies", "tblBuiesEntries", "فاتورة مشتريات", "tblBuiesEntriesDetails", "BuyEntryID", "فاتورة مشتريات"),
        "supplies" => new("frmImportMaterials", "tblImportEntries", "فاتورة توريد مشتقات", "tblImportEntriesDetails", "BuyEntryID", "توريد مشتقات نفطية"),
        "sales-returns" => new("frmReturnsMaterials", "tblStation_ReturnEntries", "فاتورة مرتجع مبيعات", "tblStation_ReturnDetails", "EntryID", "مرتجع مبيعات"),
        "special-purchases" => new("frmSpecialBuies", "tblBuyMaterials", "فاتورة مشتريات مشتقات", "tblAjoor", "EntryID", "شراء مشتقات نفطية"),
        "opening-stock" => new("frmFirstAmountMaterials", "tblFirstAmountMaterials", "رصيد افتتاحي مشتقات نفطية", "", "", "رصيد افتتاحي مشتقات نفطية"),
        "settlements" => new("frmSettlement", "tblSettlement", "تسوية المخزون", "", "", "تسوية مخزون واردة"),
        "price-changes" => new("frmChangePrices", "tblChangePrice", "فارق تغيير اسعار البيع", "", "", ""),
        "quick-sales" => new("frmDailySalse2", "tblStation_Entries", "عمليات البيع اليومية", "tblStation_DailySalse", "st_EntryID", ""),
        _ => throw new ApiException(4040, "نوع العملية غير موجود.", "kind", 404)
    };
    private static decimal Money(decimal amount) => decimal.Round(amount, 4, MidpointRounding.AwayFromZero);
    private static async Task<StationStockDto> StockCoreAsync(SqlConnection connection, SqlTransaction? transaction, long materialId, long excludedEntry, CancellationToken ct)
    {
        await using var command = Command(connection, transaction, "SELECT m.id,COALESCE(m.materialPrice,0) salePrice,COALESCE(s.quantity,0) quantity,COALESCE(p.price,0) buyPrice FROM dbo.tblMaterials m OUTER APPLY(SELECT SUM(quitity) quantity FROM dbo.tblStation_EntriesDetails WHERE materialID=m.id AND EntryID<>@entry) s OUTER APPLY(SELECT TOP(1) price FROM dbo.tblStation_EntriesDetails WHERE materialID=m.id AND EntryID<>@entry AND quitity>0 ORDER BY id DESC) p WHERE m.id=@id");
        Id(command,"@id",materialId); Id(command,"@entry",excludedEntry); await using var reader=await command.ExecuteReaderAsync(ct);
        if(!await reader.ReadAsync(ct)) throw new ApiException(4040,"المادة غير موجودة.","materialId",404);
        var dto=new StationStockDto(materialId,Decimal(reader["quantity"]),Decimal(reader["salePrice"]),Decimal(reader["buyPrice"]),""); return dto with{Version=Version(dto)};
    }
    public async Task<StationStockDto> StockAsync(long materialId, string kind, long entryId, UserContext actor, CancellationToken ct)
    {
        actor.Demand(Document(kind).Form); Positive(materialId,"materialId"); if(entryId<0) throw new ApiException(4000,"رقم السجل غير صالح.","entryId");
        await using var connection=await db.OpenAsync(ct); if(entryId>0) await DocumentCoreAsync(connection,null,kind,entryId,actor,ct);
        return await StockCoreAsync(connection,null,materialId,entryId,ct);
    }
    private static async Task DemandJournalAccountAsync(SqlConnection connection,SqlTransaction? transaction,UserContext actor,long accountId,decimal amount,CancellationToken ct)
    {
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,amount<0?"debit":"credit",ct);
        if(denied.Contains(accountId)) throw new ApiException(4030,"ليس لديك صلاحية استخدام الحساب المحدد.","accountId",403);
    }
    private static async Task<decimal> RateAsync(SqlConnection connection,SqlTransaction transaction,long currencyId,CancellationToken ct)
    {
        Positive(currencyId,"currencyId"); await using var command=Command(connection,transaction,"SELECT ExchangePrice FROM dbo.tblCurrencies WITH(UPDLOCK,HOLDLOCK) WHERE id=@id"); Id(command,"@id",currencyId); var raw=await command.ExecuteScalarAsync(ct);
        if(raw is null or DBNull || Decimal(raw)<=0) throw new ApiException(4000,"العملة غير موجودة أو سعر الصرف غير صالح.","currencyId"); return Decimal(raw);
    }
    private static async Task JournalAsync(SqlConnection connection,SqlTransaction transaction,long entryId,long accountId,decimal amount,long currencyId,decimal rate,string notes,UserContext actor,CancellationToken ct)
    {
        amount=Money(amount); if(amount==0)return; await AccountAsync(connection,transaction,accountId,ct); await DemandJournalAccountAsync(connection,transaction,actor,accountId,amount,ct);
        await using var command=Command(connection,transaction,"INSERT dbo.tblEntriesDetails(ParentID,Amount,CurrencyID,MCAmount,AccountID,Notes,CostCenterID,UserID,EnterTime) VALUES(@entry,@amount,@currency,@main,@account,@notes,0,@user,@time)");
        Id(command,"@entry",entryId); Number(command,"@amount",amount); Id(command,"@currency",currencyId); Number(command,"@main",amount*rate,8); Id(command,"@account",accountId); Text(command,"@notes",notes); Id(command,"@user",actor.UserId); Text(command,"@time",DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss",CultureInfo.InvariantCulture),25); await command.ExecuteNonQueryAsync(ct);
    }
    private static async Task BalancedAsync(SqlConnection connection,SqlTransaction transaction,long entryId,CancellationToken ct)
    {
        await using var command=Command(connection,transaction,"SELECT COALESCE(SUM(CONVERT(decimal(28,4),Amount)),0),COALESCE(SUM(CONVERT(decimal(28,4),MCAmount)),0) FROM dbo.tblEntriesDetails WHERE ParentID=@id"); Id(command,"@id",entryId); await using var reader=await command.ExecuteReaderAsync(ct); await reader.ReadAsync(ct);
        if(Math.Abs(Decimal(reader[0]))>0.0001m || Math.Abs(Decimal(reader[1]))>0.001m) throw new ApiException(4091,"القيد المحاسبي غير متوازن؛ لم تُحفظ العملية.",null,409);
    }
    private static async Task<long> EntryAsync(SqlConnection connection,SqlTransaction transaction,DocumentDefinition definition,long entryId,DateOnly date,string notes,UserContext actor,CancellationToken ct)
    {
        await OpenPeriodAsync(connection,transaction,date,ct);
        await using var command=Command(connection,transaction,entryId==0
            ? "INSERT dbo.tblEntries(EntryNumber,DocNumber,DocType,DocID,TheDate,Notes,UserID,Debited,Prints,EnterTime,TheYear) OUTPUT INSERTED.ID VALUES(0,0,@type,0,@date,@notes,@user,1,'0',@time,@year)"
            : "UPDATE dbo.tblEntries SET TheDate=@date,Notes=@notes,UserID=@user,EnterTime=@time,TheYear=@year OUTPUT INSERTED.ID WHERE ID=@id AND DocType=@type");
        Id(command,"@id",entryId); Text(command,"@type",definition.Type,50); Date(command,"@date",date.ToDateTime(TimeOnly.MinValue)); Text(command,"@notes",notes); Id(command,"@user",actor.UserId); Text(command,"@time",DateTime.Now.ToString("O",CultureInfo.InvariantCulture),50); Text(command,"@year",date.Year.ToString(CultureInfo.InvariantCulture),50);
        var id=Long(await command.ExecuteScalarAsync(ct)??DBNull.Value); if(id<=0)throw new ApiException(4091,"تغيرت هوية الفاتورة؛ لم تُحفظ العملية.",null,409); return id;
    }
    private static async Task NumberEntryAsync(SqlConnection connection,SqlTransaction transaction,long entryId,long documentId,CancellationToken ct)
    {
        await using var command=Command(connection,transaction,"UPDATE dbo.tblEntries SET DocID=@doc,DocNumber=@doc,EntryNumber=@doc WHERE ID=@id"); Id(command,"@doc",documentId); Id(command,"@id",entryId); if(await command.ExecuteNonQueryAsync(ct)!=1)throw new ApiException(4091,"تعذر ترقيم الفاتورة.",null,409);
    }
    private static async Task StockRowAsync(SqlConnection connection,SqlTransaction transaction,long entryId,long materialId,long storageId,decimal quantity,decimal price,CancellationToken ct)
    {
        if(quantity==0)return; await using var command=Command(connection,transaction,"INSERT dbo.tblStation_EntriesDetails(materialID,storageID,quitity,price,EntryID) VALUES(@material,@storage,@quantity,@price,@entry)"); Id(command,"@material",materialId); Id(command,"@storage",storageId); Number(command,"@quantity",quantity,3); Number(command,"@price",price); Id(command,"@entry",entryId); await command.ExecuteNonQueryAsync(ct);
    }
    private static async Task ClearDetailsAsync(SqlConnection connection,SqlTransaction transaction,DocumentDefinition definition,long entryId,long docId,CancellationToken ct)
    {
        await using var command=Command(connection,transaction,"DELETE dbo.tblEntriesDetails WHERE ParentID=@entry; DELETE dbo.tblStation_EntriesDetails WHERE EntryID=@entry;"+(definition.RowsTable.Length==0?"":$" DELETE dbo.{definition.RowsTable} WHERE {definition.RowsKey}=@rowKey;")); Id(command,"@entry",entryId); Id(command,"@rowKey",definition.RowsKey=="BuyEntryID"?docId:entryId); await command.ExecuteNonQueryAsync(ct);
    }
    private static async Task<StationDocumentDto> DocumentCoreAsync(SqlConnection connection,SqlTransaction? transaction,string kind,long entryId,UserContext actor,CancellationToken ct)
    {
        var definition=Document(kind); await using var command=Command(connection,transaction,$"SELECT e.ID journalEntryId,e.DocID documentId,e.TheDate,e.Notes entryNotes,e.UserID ownerId,d.* FROM dbo.tblEntries e JOIN dbo.{definition.Table} d ON d.EntryID=e.ID WHERE e.ID=@id AND e.DocType=@type"); Id(command,"@id",entryId); Text(command,"@type",definition.Type,50);
        IReadOnlyDictionary<string,object> header; DateOnly date; string notes; long docId;
        await using(var reader=await command.ExecuteReaderAsync(ct))
        {
            if(!await reader.ReadAsync(ct))throw new ApiException(4040,"السجل غير موجود.","entryId",404);
            date=DateOnly.FromDateTime(Convert.ToDateTime(reader["TheDate"],CultureInfo.InvariantCulture)); notes=String(reader["entryNotes"]); docId=Long(reader["documentId"]);
            header=Enumerable.Range(0,reader.FieldCount).ToDictionary(reader.GetName,i=>reader.IsDBNull(i)?(object)"":reader.GetValue(i),StringComparer.OrdinalIgnoreCase);
        }
        var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,transaction,actor,"report",ct);
        await using var journalCommand=Command(connection,transaction,"SELECT AccountID,Amount,CurrencyID,MCAmount,COALESCE(Notes,'') notes FROM dbo.tblEntriesDetails WHERE ParentID=@id ORDER BY id"); Id(journalCommand,"@id",entryId); var journal=new List<StationJournalDto>();
        await using(var reader=await journalCommand.ExecuteReaderAsync(ct))while(await reader.ReadAsync(ct)){var account=Long(reader[0]); if(denied.Contains(account))throw new ApiException(4030,"ليس لديك صلاحية الاطلاع على حسابات هذا السجل.",null,403);journal.Add(new(account,Decimal(reader[1]),Long(reader[2]),Decimal(reader[3]),String(reader[4])));}
        await using var rowCommand=Command(connection,transaction,definition.RowsTable.Length==0?"SELECT materialID,quitity quantity,price FROM dbo.tblStation_EntriesDetails WHERE EntryID=@id ORDER BY id":$"SELECT * FROM dbo.{definition.RowsTable} WHERE {definition.RowsKey}=@id ORDER BY id"); Id(rowCommand,"@id",definition.RowsKey is "BuyEntryID" or "st_EntryID"?docId:entryId); var rows=await BackendSql.RowsAsync(rowCommand,ct);
        var allocations=await ReadAllocationsAsync(connection,transaction,kind,entryId,ct);
        await using var later=Command(connection,transaction,"SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.tblStation_EntriesDetails n JOIN dbo.tblStation_EntriesDetails old ON n.materialID=old.materialID WHERE old.EntryID=@id AND n.EntryID>@id) OR EXISTS(SELECT 1 FROM dbo.tblChangePrice n JOIN dbo.tblStation_EntriesDetails old ON n.materialID=old.materialID WHERE old.EntryID=@id AND n.EntryID>@id) THEN 1 ELSE 0 END"); Id(later,"@id",entryId); var hasLater=Long(await later.ExecuteScalarAsync(ct)??DBNull.Value)>0;
        if(kind=="quick-sales")
        {await using var quick=Command(connection,transaction,"SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.tblStation_DailySalse n JOIN dbo.tblStation_DailySalse o ON o.pumpID=n.pumpID AND o.materialID=n.materialID WHERE o.st_EntryID=@doc AND n.st_EntryID>@doc) OR EXISTS(SELECT 1 FROM dbo.tblAmanatSpend WHERE lastSellEntryID>@id) THEN 1 ELSE 0 END");Id(quick,"@doc",docId);Id(quick,"@id",entryId);hasLater=Long(await quick.ExecuteScalarAsync(ct)??DBNull.Value)>0;}
        if(kind=="price-changes")
        {await using var price=Command(connection,transaction,"SELECT CASE WHEN EXISTS(SELECT 1 FROM dbo.tblChangePrice WHERE materialID=@material AND EntryID>@id) OR EXISTS(SELECT 1 FROM dbo.tblStation_EntriesDetails WHERE materialID=@material AND EntryID>@id) OR EXISTS(SELECT 1 FROM dbo.tblBuyMaterials WHERE materialID=@material AND EntryID>@id) THEN 1 ELSE 0 END");Id(price,"@material",Long(header["materialID"]));Id(price,"@id",entryId);hasLater=Long(await price.ExecuteScalarAsync(ct)??DBNull.Value)>0;}
        var dto=new StationDocumentDto(entryId,docId,kind,date,notes,header,rows,journal,allocations,!hasLater,"");await using var savedStock=Command(connection,transaction,"SELECT id,materialID,storageID,quitity,price FROM dbo.tblStation_EntriesDetails WHERE EntryID=@id ORDER BY id");Id(savedStock,"@id",entryId);var stockRows=await BackendSql.RowsAsync(savedStock,ct);return dto with{Version=Version(new{dto,stockRows})};
    }
    public async Task<StationDocumentDto> GetDocumentAsync(string kind,long entryId,UserContext actor,CancellationToken ct)
    {actor.Demand(Document(kind).Form);Positive(entryId,"entryId");await using var connection=await db.OpenAsync(ct);return await DocumentCoreAsync(connection,null,kind,entryId,actor,ct);}
    public async Task<StationPage<StationDocumentDto>> DocumentsAsync(string kind,DateOnly? from,DateOnly? to,int page,int pageSize,UserContext actor,CancellationToken ct)
    {
        var definition=Document(kind);actor.Demand(definition.Form);if(page<1||pageSize is<1 or>100||from.HasValue&&to.HasValue&&from>to||to==DateOnly.MaxValue)throw new ApiException(4000,"الفترة أو الصفحة غير صحيحة.","page");
        await using var connection=await db.OpenAsync(ct); var denied=await LookupService.LoadForbiddenAccountIdsAsync(connection,null,actor,"report",ct);
        var filter=" WHERE e.DocType=@type AND (@from IS NULL OR e.TheDate>=@from) AND (@to IS NULL OR e.TheDate<@to)";
        if(denied.Count>0)filter+=" AND NOT EXISTS(SELECT 1 FROM dbo.tblEntriesDetails j WHERE j.ParentID=e.ID AND j.AccountID IN("+string.Join(",",denied.Select((_,i)=>"@deny"+i))+"))";
        await using var command=Command(connection,null,"SELECT paged.ID FROM (SELECT e.ID,ROW_NUMBER() OVER(ORDER BY CAST(e.TheDate AS date),e.DocNumber,e.ID) RowNumber FROM dbo.tblEntries e"+filter+") paged WHERE paged.RowNumber>@offset AND paged.RowNumber<=@offset+@size ORDER BY paged.RowNumber; SELECT COUNT_BIG(*) FROM dbo.tblEntries e"+filter); Text(command,"@type",definition.Type,50); BackendSql.Parameter(command,"@from",SqlDbType.DateTime2,from?.ToDateTime(TimeOnly.MinValue));BackendSql.Parameter(command,"@to",SqlDbType.DateTime2,to?.AddDays(1).ToDateTime(TimeOnly.MinValue));Id(command,"@offset",(long)(page-1)*pageSize);Id(command,"@size",pageSize);var index=0;foreach(var value in denied)Id(command,"@deny"+index++,value);
        var ids=new List<long>();long total;await using(var reader=await command.ExecuteReaderAsync(ct)){while(await reader.ReadAsync(ct))ids.Add(Long(reader[0]));await reader.NextResultAsync(ct);await reader.ReadAsync(ct);total=Long(reader[0]);}var result=new List<StationDocumentDto>();foreach(var id in ids)result.Add(await DocumentCoreAsync(connection,null,kind,id,actor,ct));return new(result,total,page,pageSize);
    }
    private static async Task<StationDocumentDto?> BeforeEditAsync(SqlConnection connection,SqlTransaction transaction,string kind,long id,string? version,bool confirm,UserContext actor,CancellationToken ct)
    {
        if(id==0)return null;Positive(id,"entryId");Confirm(confirm);var old=await DocumentCoreAsync(connection,transaction,kind,id,actor,ct);VersionIs(version,old.Version);await OpenPeriodAsync(connection,transaction,old.Date,ct);
        if(!old.CanEdit)throw new ApiException(4091,"لا يمكن تعديل أو إلغاء حركة مخزون لها حركات لاحقة.",null,409);
        foreach(var journal in old.Journal)await DemandJournalAccountAsync(connection,transaction,actor,journal.AccountId,journal.Amount,ct);return old;
    }
}



