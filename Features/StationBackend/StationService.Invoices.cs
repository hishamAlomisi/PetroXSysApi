using Microsoft.Data.SqlClient;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using static PetroX.Api.Features.StationBackend.StationSql;

namespace PetroX.Api.Features.StationBackend;

public sealed partial class StationService
{
    public Task<StationDocumentDto> SaveInvoiceAsync(string kind,long entryId,StationInvoiceWrite request,UserContext actor,string key,CancellationToken ct)
    {
        if(kind is not("purchases" or "supplies" or "sales-returns"))throw new ApiException(4040,"نوع الفاتورة غير موجود.","kind",404);
        var definition=Document(kind);actor.Demand(definition.Form,entryId==0?"buttonX6":"buttonX9");Positive(request.AccountId,"accountId");Quantity(request.PayAmount,"payAmount",true,4);var notes=Optional(request.Notes,"notes",10000);var driver=Optional(request.DriverName,"driverName",500);var truck=Optional(request.TruckNumber,"truckNumber",150);var supplierNotes=Optional(request.SupplierNotes,"supplierNotes",10000);var receiver=Optional(request.ReceiverName,"receiverName",500);var method=Required(request.PaymentMethod,"paymentMethod",50);
        if(method is not("نقد" or "آجل"))throw new ApiException(4000,"طريقة الدفع يجب أن تكون نقد أو آجل.","paymentMethod");
        NoNullItems(request.TankAllocations,"tankAllocations");NoNullItems(request.Rows,"rows");if(request.Rows is null||request.Rows.Count is <1 or >500||request.Rows.Select(x=>x.MaterialId).Distinct().Count()!=request.Rows.Count)throw new ApiException(4000,"أدخل مواد الفاتورة دون تكرار.","rows");foreach(var row in request.Rows){Positive(row.MaterialId,"materialId");Quantity(row.Quantity,"quantity");Quantity(row.Price,"price",false,4);}
        var total=Money(request.Rows.Sum(x=>Money(x.Quantity*x.Price)));var remaining=Money(total-request.PayAmount);if(method=="نقد"&&request.PayAmount==0)throw new ApiException(4000,"اختر آجل عند عدم الدفع.","paymentMethod");if(remaining!=0&&request.PayAmount!=0&&!request.ConfirmDifference)throw new ApiException(4090,"أكد ترحيل فرق قيمة الفاتورة إلى حساب الفارق.","confirmDifference",409);
        if(kind!="sales-returns")Positive(request.SupplierAccountId,"supplierAccountId");
        var differenceAccount=kind=="sales-returns"?(request.DifferenceAccountId>0?request.DifferenceAccountId:request.AccountId):request.SupplierAccountId;
        return writes.ExecuteAsync(actor,$"station:{kind}:{(entryId == 0 ? "create" : "edit")}:{entryId}",key,request,async(connection,transaction,token)=>
        {
            await LockAsync(connection,transaction,EventsLock,token);var old=await BeforeEditAsync(connection,transaction,kind,entryId,request.Version,request.Confirm,actor,token);if(old is null||old.Date!=request.Date)DifferentDate(request.Date,request.ConfirmDifferentDate);var rate=await RateAsync(connection,transaction,request.CurrencyId,token);await AccountAsync(connection,transaction,request.AccountId,token);if(kind!="sales-returns")await AccountAsync(connection,transaction,request.SupplierAccountId,token);
            var materials=new Dictionary<long,MaterialDto>();var prices=new Dictionary<long,decimal>();foreach(var row in request.Rows.OrderBy(x=>x.MaterialId)){materials[row.MaterialId]=await ReadOneAsync(connection,transaction,MaterialsSql+" WHERE id=@id",row.MaterialId,Material,token);prices[row.MaterialId]=(await StockCoreAsync(connection,transaction,row.MaterialId,entryId,token)).BuyPrice;}
            var id=await EntryAsync(connection,transaction,definition,entryId,request.Date,notes,actor,token);long docId=old?.DocumentId??0;
            if(old is not null)await ClearDetailsAsync(connection,transaction,definition,id,docId,token);
            if(kind=="sales-returns")
            {
                await using var command=Command(connection,transaction,docId==0?"INSERT dbo.tblStation_ReturnEntries(EntryID,billTotal,payAmount,PaidAmount,currencyID,pushType,pushAccountID,note,deffAccountID) OUTPUT INSERTED.id VALUES(@entry,@total,@pay,@remaining,@currency,@method,@account,@notes,@difference)":"UPDATE dbo.tblStation_ReturnEntries SET billTotal=@total,payAmount=@pay,PaidAmount=@remaining,currencyID=@currency,pushType=@method,pushAccountID=@account,note=@notes,deffAccountID=@difference OUTPUT INSERTED.id WHERE id=@doc AND EntryID=@entry");BindHeader(command);docId=Long(await command.ExecuteScalarAsync(token)??DBNull.Value);
            }
            else
            {
                await using var command=Command(connection,transaction,docId==0?$"INSERT dbo.{definition.Table}(billtotal,puyAmount,PaidAmount,currencyId,pushType,pushAccountID,moredAccountID,driverName,trakNumber,moredNote,receiverName,EntryID) OUTPUT INSERTED.id VALUES(@total,@pay,@remaining,@currency,@method,@account,@supplier,@driver,@truck,@supplierNotes,@receiver,@entry)":$"UPDATE dbo.{definition.Table} SET billtotal=@total,puyAmount=@pay,PaidAmount=@remaining,currencyId=@currency,pushType=@method,pushAccountID=@account,moredAccountID=@supplier,driverName=@driver,trakNumber=@truck,moredNote=@supplierNotes,receiverName=@receiver OUTPUT INSERTED.id WHERE id=@doc AND EntryID=@entry");BindHeader(command);Id(command,"@supplier",request.SupplierAccountId);Text(command,"@driver",driver,500);Text(command,"@truck",truck,150);Text(command,"@supplierNotes",supplierNotes);Text(command,"@receiver",receiver,500);docId=Long(await command.ExecuteScalarAsync(token)??DBNull.Value);
            }
            void BindHeader(SqlCommand command){Id(command,"@entry",id);Id(command,"@doc",docId);Number(command,"@total",total);Number(command,"@pay",request.PayAmount);Number(command,"@remaining",remaining);Id(command,"@currency",request.CurrencyId);Text(command,"@method",method,50);Id(command,"@account",request.AccountId);Text(command,"@notes",notes);Id(command,"@difference",differenceAccount);}
            if(docId<=0)throw new ApiException(4091,"تعذر حفظ رأس الفاتورة.",null,409);await NumberEntryAsync(connection,transaction,id,docId,token);decimal totalCost=0;
            foreach(var row in request.Rows)
            {
                var storage=materials[row.MaterialId].StorageAccountId;var stockPrice=kind=="sales-returns"?prices[row.MaterialId]:row.Price;
                if(kind=="sales-returns"&&request.SeparateReturnStorage){await using var account=Command(connection,transaction,"SELECT id FROM dbo.tblAccounts WITH(UPDLOCK,HOLDLOCK) WHERE AccountName=@name AND AccountType='فرعي'");Text(account,"@name","راجع "+materials[row.MaterialId].Name,250);var rows=new List<long>();await using(var reader=await account.ExecuteReaderAsync(token))while(await reader.ReadAsync(token))rows.Add(Long(reader[0]));if(rows.Count!=1)throw new ApiException(4091,"أضف حساباً فرعياً واحداً باسم راجع المادة قبل الحفظ.","separateReturnStorage",409);storage=rows[0];}
                await StockRowAsync(connection,transaction,id,row.MaterialId,storage,row.Quantity,stockPrice,token);
                if(kind=="sales-returns")
                {
                    var cost=Money(row.Quantity*stockPrice);totalCost+=cost;await using var command=Command(connection,transaction,"INSERT dbo.tblStation_ReturnDetails(EntryID,materialID,quantity,salePrice,buyPrice,totalSaleAmount,totalBuyAmount) VALUES(@entry,@material,@quantity,@price,@costPrice,@total,@cost)");BindRow(command);Number(command,"@costPrice",stockPrice);Number(command,"@cost",cost);await command.ExecuteNonQueryAsync(token);if(request.SeparateReturnStorage)await JournalAsync(connection,transaction,id,storage,-cost,request.CurrencyId,rate,notes,actor,token);
                }
                else
                {await using var command=Command(connection,transaction,$"INSERT dbo.{definition.RowsTable}(materialID,quantity,price,total,BuyEntryID) VALUES(@material,@quantity,@price,@total,@doc)");BindRow(command);Id(command,"@doc",docId);await command.ExecuteNonQueryAsync(token);await using var price=Command(connection,transaction,"IF EXISTS(SELECT 1 FROM dbo.tblMaterialsPrices WITH(UPDLOCK,HOLDLOCK) WHERE materialID=@material) UPDATE dbo.tblMaterialsPrices SET lastPrice=@price WHERE materialID=@material ELSE INSERT dbo.tblMaterialsPrices(materialID,lastPrice) VALUES(@material,@price)");Id(price,"@material",row.MaterialId);Number(price,"@price",row.Price);await price.ExecuteNonQueryAsync(token);}
                void BindRow(SqlCommand command){Id(command,"@entry",id);Id(command,"@material",row.MaterialId);Number(command,"@quantity",row.Quantity,3);Number(command,"@price",row.Price);Number(command,"@total",Money(row.Quantity*row.Price));}
            }
            if(kind=="sales-returns"){if(!request.SeparateReturnStorage)await JournalAsync(connection,transaction,id,PostingAccountRole.InventoryAsset,-totalCost,request.CurrencyId,rate,notes,actor,token);await JournalAsync(connection,transaction,id,PostingAccountRole.CostOfSales,totalCost,request.CurrencyId,rate,notes,actor,token);await JournalAsync(connection,transaction,id,PostingAccountRole.SalesReturns,-total,request.CurrencyId,rate,notes,actor,token);}
            else await JournalAsync(connection,transaction,id,PostingAccountRole.InventoryAsset,-total,request.CurrencyId,rate,notes,actor,token);
            await JournalAsync(connection,transaction,id,request.AccountId,request.PayAmount==0?total:request.PayAmount,request.CurrencyId,rate,notes,actor,token);if(request.PayAmount!=0&&remaining!=0)await JournalAsync(connection,transaction,id,differenceAccount,remaining,request.CurrencyId,rate,notes,actor,token);
            await ReplaceAllocationsAsync(connection,transaction,kind,id,request.Date,request.Rows.ToDictionary(x=>x.MaterialId,x=>x.Quantity),request.TankAllocations,actor,key,notes,token);await BalancedAsync(connection,transaction,id,token);return await DocumentCoreAsync(connection,transaction,kind,id,actor,token);
        },["materials","tanks","pumps","reports"],ct);
    }
}



