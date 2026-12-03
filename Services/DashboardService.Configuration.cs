using System.Data;
using System.Globalization;
using Microsoft.Data.SqlClient;
using PetroX.Api.Features.Dashboard;
using PetroX.Api.Features.Reports;
using PetroX.Api.Features.SystemBackend;
using PetroX.Api.Infrastructure;
using static PetroX.Api.Infrastructure.Backend.BackendSql;

namespace PetroX.Api.Services;

public sealed partial class DashboardService
{
    private async Task<DashboardResult> ApplyConfigurationAsync(SqlConnection c,DashboardResult raw,IReadOnlyList<SystemSnapshot> definitions,UserContext actor,ResolvedPeriod period,CancellationToken ct)
    {
        var values=new List<DashboardConfiguredValue>();
        foreach(var definition in definitions)
        {
            var fields=definition.Values;var source=Text(fields["SourceKind"]);var key=Text(fields["BuiltinKey"]);var title=Text(fields["Title"]);var unit=raw.Currency;
            var points=new List<DashboardValuePoint>();
            if(source=="Accounts")
            {
                var accounts=await SystemRows(c,"SELECT id,accountNumber,fatherNumber,accountName FROM dbo.tblAccounts;",ct);
                var roots=(long[])fields["accountIds"];var selected=new HashSet<long>();var children=accounts.GroupBy(x=>Text(x["fatherNumber"]).Trim()).ToDictionary(g=>g.Key,g=>g.ToArray());var byId=accounts.ToDictionary(x=>Id(x["id"]));var pending=new Stack<long>(roots);
                while(pending.TryPop(out var id)){if(!byId.TryGetValue(id,out var account))throw new ApiException(4090,"أحد حسابات الإحصائية لم يعد موجوداً؛ عدّل اختيار الحسابات.","accountIds",409);if(!selected.Add(id))continue;if(children.TryGetValue(Text(account["accountNumber"]).Trim(),out var descendents))foreach(var child in descendents)pending.Push(Id(child["id"]));}
                var amounts=new Dictionary<long,decimal>();
                foreach(var batch in selected.Order().Chunk(1000))
                {
                    using var cmd=new SqlCommand("SELECT v.AccountID,SUM(CONVERT(decimal(28,8),v.exchangeAmount)) AS amount FROM dbo.vewMain2 v WHERE v.AccountID IN ("+string.Join(",",batch.Select((_,i)=>"@a"+i))+")"+period.BeforeEnd("v.theDate")+" GROUP BY v.AccountID;",c);
                    for(int i=0;i<batch.Length;i++)Parameter(cmd,"@a"+i,SqlDbType.BigInt,batch[i]);period.Bind(cmd);
                    foreach(var row in await RowsAsync(cmd,ct))amounts[Id(row["AccountID"])]=Amount(row["amount"]);
                }
                points.AddRange(accounts.Where(a=>selected.Contains(Id(a["id"]))).OrderBy(a=>Text(a["accountNumber"]),StringComparer.Ordinal).Select(a=>new DashboardValuePoint(Text(a["accountName"]),Text(a["accountNumber"]),NumberText(amounts.GetValueOrDefault(Id(a["id"]))))));
            }
            else if(source=="Tanks")
            {
                unit="لتر";
                var tanks=await SystemRows(c,"SELECT t.tankName,m.materialName,t.capacityLiters,COALESCE(SUM(CASE WHEN q.direction=1 THEN q.quantityLiters ELSE -q.quantityLiters END),0) AS Liters FROM dbo.tblStation_Tanks t LEFT JOIN dbo.tblMaterials m ON m.id=t.materialID LEFT JOIN dbo.tblStation_TankMovements q ON q.tankID=t.id AND q.materialID=t.materialID GROUP BY t.id,t.tankName,m.materialName,t.capacityLiters ORDER BY t.tankName,t.id;",ct);
                points.AddRange(tanks.Select(t=>new DashboardValuePoint(Text(t["tankName"]),Text(t["materialName"]),Text(t["Liters"]),Text(t["capacityLiters"]))));
            }
            else if(source=="Stock")
            {
                unit="لتر";
                var stocks=await SystemRows(c,"SELECT m.materialName,a.AccountName AS StorageName,SUM(CONVERT(decimal(28,8),ed.quitity)) AS Quantity FROM dbo.tblStation_EntriesDetails ed INNER JOIN dbo.tblEntries en ON en.id=ed.EntryID INNER JOIN dbo.tblMaterials m ON m.id=ed.materialID LEFT JOIN dbo.tblAccounts a ON a.id=ed.storageID GROUP BY m.materialName,a.AccountName UNION ALL SELECT m.materialName,N'أمانات • '+a.AccountName,SUM(CONVERT(decimal(28,8),s.quantity)) FROM dbo.tblAmanatStore s INNER JOIN dbo.tblMaterials m ON m.id=s.materialID INNER JOIN dbo.tblAccounts a ON a.id=s.accountID GROUP BY m.materialName,a.AccountName HAVING SUM(s.quantity)<>0;",ct);
                points.AddRange(stocks.Select(s=>new DashboardValuePoint(Text(s["materialName"]),Text(s["StorageName"]),Text(s["Quantity"]))));
            }
            else if(key.StartsWith("metric:",StringComparison.Ordinal)&&int.TryParse(key[7..],out var metric)&&metric>=0&&metric<raw.Metrics.Count)
            {var amount=raw.Metrics[metric].Value;if(amount.HasValue){if(metric is 1 or 3 or 4 or 7)amount=-amount;points.Add(new(title,"",NumberText(amount.Value)));}}
            else
            {
                switch(key)
                {
                    case "section:sales":unit="لتر";points.AddRange((raw.DailySales??[]).Select(p=>new DashboardValuePoint(p.Date.ToString("yyyy-MM-dd"),"",NumberText(p.Liters))));break;
                    case "section:payments":points.AddRange((raw.Payments??[]).Select(p=>new DashboardValuePoint(p.Name,"",NumberText(p.Amount))));break;
                    case "section:debts":points.AddRange((raw.DebtAges??[]).Select(p=>new DashboardValuePoint(p.Name,"",NumberText(p.Amount))));break;
                    case "section:pumps":unit="قراءة";points.AddRange((raw.Pumps??[]).Select(p=>new DashboardValuePoint(p.Name,p.Fuel+" • "+p.Status,p.Reading.HasValue?NumberText(p.Reading.Value):"")));break;
                    case "section:shifts":unit="";points.AddRange((raw.Operations??[]).Select(p=>new DashboardValuePoint(p.Title,p.Subtitle+" • "+p.Status,"")));break;
                }
            }
            if(Boolean(fields["IsDebit"]))points=points.Select(p=>decimal.TryParse(p.Value,NumberStyles.Number,CultureInfo.InvariantCulture,out var amount)?p with{Value=NumberText(-amount)}:p).ToList();
            var total=points.Any(p=>p.Value.Length==0)?"":NumberText(points.Sum(p=>Amount(p.Value)));
            values.Add(new(definition.Id,title,Text(fields["DisplayKind"]),source,key,unit,total,points,Text(fields["Description"])) { IconKey=Text(fields["IconKey"]) });
        }
        var latest=await system!.VisibleDashboardAsync(actor,ct);var latestIds=latest.Select(x=>x.Id).ToHashSet();values.RemoveAll(x=>!latestIds.Contains(x.Id));var keys=values.Select(x=>x.BuiltinKey).ToHashSet();
        var metrics=raw.Metrics.Select((m,i)=>{var item=values.FirstOrDefault(x=>x.BuiltinKey=="metric:"+i);return item is null?m with{Value=null}:m with{Title=item.Title,Value=item.Value.Length==0?null:Amount(item.Value),Unit=item.Unit,Note=item.Description};}).ToArray();
        return raw with {Metrics=metrics,DailySales=keys.Contains("section:sales")?raw.DailySales:null,FuelStocks=keys.Contains("section:tanks")?raw.FuelStocks:null,Pumps=keys.Contains("section:pumps")?raw.Pumps:null,Payments=keys.Contains("section:payments")?raw.Payments:null,Operations=keys.Contains("section:shifts")?raw.Operations:null,DebtAges=keys.Contains("section:debts")?raw.DebtAges:null,ConfiguredItems=values};
    }
    private static string NumberText(decimal number)=>number.ToString(CultureInfo.InvariantCulture);
    private static async Task<IReadOnlyList<IReadOnlyDictionary<string,object>>> SystemRows(SqlConnection c,string sql,CancellationToken ct){using var cmd=new SqlCommand(sql,c){CommandTimeout=90};return await RowsAsync(cmd,ct);}
}
