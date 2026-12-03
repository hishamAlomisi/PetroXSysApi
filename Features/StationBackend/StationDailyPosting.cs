using System.Data;
using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.DailySales;
namespace PetroX.Api.Features.StationBackend;
// Extracted verbatim stock/row/read posting from API3. Both sales screens share the event-safe MERGE.
internal static class StationDailyPosting
{
    private static SqlCommand Command(string sql, SqlConnection connection, SqlTransaction transaction) => new(sql,connection,transaction){CommandTimeout=90};
    private static void Decimal(SqlCommand command,string name,decimal value){var p=command.Parameters.Add(name,SqlDbType.Decimal);p.Precision=28;p.Scale=8;p.Value=value;}
    internal static async Task WriteStockAsync(SqlConnection connection,SqlTransaction transaction,long entryId,IReadOnlyList<DailySalesRow> rows,CancellationToken ct)
    {
        foreach(var row in rows)
        {
            await using var command=Command("INSERT dbo.tblStation_EntriesDetails(materialID,storageID,quitity,price,EntryID) VALUES(@material,@storage,-CONVERT(float,@quantity),CONVERT(float,@cost),@entry); IF EXISTS(SELECT 1 FROM dbo.tblMaterialsPrices WHERE materialID=@material) UPDATE dbo.tblMaterialsPrices SET lastPrice=CONVERT(float,@cost) WHERE materialID=@material; ELSE INSERT dbo.tblMaterialsPrices(materialID,lastPrice) VALUES(@material,CONVERT(float,@cost));",connection,transaction);
            command.Parameters.Add("@material",SqlDbType.BigInt).Value=row.MaterialId;command.Parameters.Add("@storage",SqlDbType.BigInt).Value=row.StorageId;command.Parameters.Add("@entry",SqlDbType.BigInt).Value=entryId;Decimal(command,"@quantity",row.SoldQuantity);Decimal(command,"@cost",row.CostPrice);await command.ExecuteNonQueryAsync(ct);
        }
    }
    internal static async Task WriteRowsAsync(SqlConnection connection,SqlTransaction transaction,long document,IReadOnlyList<DailySalesRow> rows,bool edit,CancellationToken ct)
    {
        if(!edit)
        {
            foreach(var row in rows){await using var command=Command("INSERT dbo.tblStation_DailySalse(st_EntryID,pumpID,materialID,perRead,currentRead,deff,price,totalAmount,workerID,amanat) VALUES(@station,@pump,@material,CONVERT(float,@previous),CONVERT(float,@current),CONVERT(float,@quantity),CONVERT(float,@price),CONVERT(float,@amount),@worker,CONVERT(float,@amanat));",connection,transaction);RowParameters(command,document,row,"");await command.ExecuteNonQueryAsync(ct);}return;
        }
        var sql=new StringBuilder("DECLARE @TankDailySaleRows TABLE(rowOrder bigint IDENTITY(1,1),st_EntryID bigint,pumpID bigint,materialID bigint,perRead float,currentRead float,deff float,price float,totalAmount float,workerID bigint,amanat float);\n");
        await using var merge=Command("",connection,transaction);merge.Parameters.Add("@st_EntryID",SqlDbType.BigInt).Value=document;
        for(var i=0;i<rows.Count;i++){var suffix=i.ToString(CultureInfo.InvariantCulture);sql.Append($"INSERT @TankDailySaleRows VALUES(@station{suffix},@pump{suffix},@material{suffix},@previous{suffix},@current{suffix},@quantity{suffix},@price{suffix},@amount{suffix},@worker{suffix},@amanat{suffix});\n");RowParameters(merge,document,rows[i],suffix);}
        sql.Append("""
            SELECT id,st_EntryID,pumpID,materialID,perRead,currentRead INTO #Station_DailySaleEditBefore FROM dbo.tblStation_DailySalse WHERE st_EntryID=@st_EntryID;
            ;WITH Existing AS(SELECT id,pumpID,materialID,ROW_NUMBER() OVER(PARTITION BY pumpID,materialID ORDER BY id) rowPosition FROM dbo.tblStation_DailySalse WHERE st_EntryID=@st_EntryID),
            Replacement AS(SELECT *,ROW_NUMBER() OVER(PARTITION BY pumpID,materialID ORDER BY rowOrder) rowPosition FROM @TankDailySaleRows),
            SalesRowPlan AS(SELECT r.*,e.id savedID FROM Replacement r LEFT JOIN Existing e ON e.pumpID=r.pumpID AND e.materialID=r.materialID AND e.rowPosition=r.rowPosition)
            MERGE dbo.tblStation_DailySalse target USING SalesRowPlan source ON target.id=source.savedID
            WHEN MATCHED THEN UPDATE SET perRead=source.perRead,currentRead=source.currentRead,deff=source.deff,price=source.price,totalAmount=source.totalAmount,workerID=source.workerID,amanat=source.amanat
            WHEN NOT MATCHED BY TARGET THEN INSERT(st_EntryID,pumpID,materialID,perRead,currentRead,deff,price,totalAmount,workerID,amanat) VALUES(source.st_EntryID,source.pumpID,source.materialID,source.perRead,source.currentRead,source.deff,source.price,source.totalAmount,source.workerID,source.amanat)
            WHEN NOT MATCHED BY SOURCE AND target.st_EntryID=@st_EntryID THEN DELETE;
            DROP TABLE #Station_DailySaleEditBefore;
            """);merge.CommandText=sql.ToString();await merge.ExecuteNonQueryAsync(ct);
    }
    private static void RowParameters(SqlCommand command,long document,DailySalesRow row,string suffix)
    {command.Parameters.Add("@station"+suffix,SqlDbType.BigInt).Value=document;command.Parameters.Add("@pump"+suffix,SqlDbType.BigInt).Value=row.PumpId;command.Parameters.Add("@material"+suffix,SqlDbType.BigInt).Value=row.MaterialId;command.Parameters.Add("@worker"+suffix,SqlDbType.BigInt).Value=row.WorkerId;Decimal(command,"@previous"+suffix,row.PreviousRead);Decimal(command,"@current"+suffix,row.CurrentRead!.Value);Decimal(command,"@quantity"+suffix,row.SoldQuantity);Decimal(command,"@price"+suffix,row.Price);Decimal(command,"@amount"+suffix,row.TotalAmount);Decimal(command,"@amanat"+suffix,row.Amanat);}
    internal static async Task RefreshPumpReadsAsync(SqlConnection connection,SqlTransaction transaction,IEnumerable<DailySalesRow> rows,CancellationToken ct)
    {
        foreach(var group in rows.GroupBy(r=>new{r.PumpId,r.MaterialId})){await using var command=Command("UPDATE p SET currentRead=COALESCE((SELECT TOP 1 d.currentRead FROM dbo.tblStation_DailySalse d WHERE d.pumpID=p.ID AND d.materialID=p.materialID ORDER BY d.ID DESC),CONVERT(float,@fallback)) FROM dbo.tblPumps p WHERE p.ID=@pump AND p.materialID=@material;",connection,transaction);command.Parameters.Add("@pump",SqlDbType.BigInt).Value=group.Key.PumpId;command.Parameters.Add("@material",SqlDbType.BigInt).Value=group.Key.MaterialId;Decimal(command,"@fallback",group.First().PreviousRead);await command.ExecuteNonQueryAsync(ct);}
    }

}
