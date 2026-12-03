using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Data.SqlClient;
using Microsoft.Reporting.NETCore;
using PetroX.Api.Features.Printing;
using PetroX.Api.Features.AccountingBackend;
using PetroX.Api.Infrastructure;
using PetroX.Api.Infrastructure.Backend;
using PetroX.Api.Reports;
using PetroX.Api.Services;

namespace PetroX.Api.Features.DocumentPrinting;

public sealed partial class BackendDocumentPrintService(Db db,IConfiguration config,IWebHostEnvironment environment)
{
    private static readonly SemaphoreSlim Slots=new(2);
    private static readonly HashSet<string> Templates=["buy-bill","import-bill","return-bill","special-buy","sale-bill","mixed-journal","simple-trade","account-directory","account-directory-plain","account-closure","account-closure-plain"];
    public async Task<PdfResult> StationAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)=>await RenderAsync(await StationDataAsync(kind,entryId,actor,ct),kind+"-"+entryId+".pdf",ct);
    public async Task<PdfResult> JournalAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)=>await RenderAsync(await JournalDataAsync(kind,entryId,actor,ct),"journal-"+kind+"-"+entryId+".pdf",ct);
    public async Task<PdfResult> TradeAsync(string kind,long entryId,UserContext actor,CancellationToken ct=default)=>await RenderAsync(await TradeDataAsync(kind,entryId,actor,ct),"trade-"+kind+"-"+entryId+".pdf",ct);
    public async Task<PdfResult> AccountDirectoryAsync(AccountDirectoryPrintFilter filter,UserContext actor,CancellationToken ct=default)=>await RenderAsync(await AccountDirectoryDataAsync(filter,actor,ct),"account-directory.pdf",ct);
    public async Task<PdfResult> ClosureAsync(ClosurePrintFilter filter,UserContext actor,AccountingService accounting,CancellationToken ct=default)=>await RenderAsync(await ClosureDataAsync(filter,actor,accounting,ct),"account-closure.pdf",ct);
    private async Task<PdfResult> RenderAsync(DocumentPrintData data,string fileName,CancellationToken ct)
    {
        if(!OperatingSystem.IsWindows())throw new ApiException(5032,"طباعة القوالب الأصلية تتطلب خادم Windows.",null,503);
        if(!Templates.Contains(data.Template))throw new ApiException(4000,"قالب المستند غير معتمد.","template");
        if(data.Rows.Count==0)throw new ApiException(4004,"لا توجد بيانات مستند للطباعة.");
        if(data.Rows.Count>config.GetValue("Printing:MaximumRows",10000))throw new ApiException(4000,"المستند كبير للطباعة؛ حدد سجلات أقل.");
        var path=Path.Combine(environment.ContentRootPath,"Features","DocumentPrinting","Templates",data.Template+".rdlc");
        if(!File.Exists(path))throw new ApiException(5032,"قالب المستند غير مثبت على الخادم.",null,503);
        await Slots.WaitAsync(ct);
        try
        {
            return await Task.Run(()=>
            {
                ct.ThrowIfCancellationRequested();var document=XDocument.Load(path);
                var dataset=document.Descendants().First(x=>x.Name.LocalName=="DataSet");var datasetName=dataset.Attribute("Name")!.Value;
                var fields=dataset.Descendants().Where(x=>x.Name.LocalName=="DataField").Select(x=>x.Value).Distinct().ToArray();
                using var table=new DataTable(datasetName);foreach(var field in fields)table.Columns.Add(field,typeof(string));
                foreach(var source in data.Rows){var row=table.NewRow();foreach(var field in fields)row[field]=source.GetValueOrDefault(field,"");table.Rows.Add(row);}
                using var report=new LocalReport{ReportPath=path,EnableExternalImages=true};report.DataSources.Add(new ReportDataSource(datasetName,table));
                var allowed=document.Descendants().Where(x=>x.Name.LocalName=="ReportParameter").Select(x=>x.Attribute("Name")!.Value).ToHashSet();
                report.SetParameters(data.Parameters.Where(p=>allowed.Contains(p.Key)).Select(p=>new ReportParameter(p.Key,p.Value)));
                // Both unchanged voucher bodies are 19.02527 cm wide. Reserve enough A4
                // width to prevent a second page containing only the right-hand edge.
                var bytes=report.Render("PDF",data.Template is "simple-trade" or "mixed-journal"?"<DeviceInfo><MarginRight>0.97cm</MarginRight></DeviceInfo>":null);
                ct.ThrowIfCancellationRequested();return new PdfResult(fileName,"application/pdf",Convert.ToBase64String(bytes));
            },ct);
        }
        finally{Slots.Release();}
    }
    private Dictionary<string,string> Parameters(string title,UserContext actor)=>new()
    {
        ["arabicName"]=config["Printing:ArabicName"]??"بترو إكس",["englishName"]=config["Printing:EnglishName"]??"PetroX",
        ["arabicAddress"]=config["Printing:ArabicAddress"]??"",["englishAddress"]=config["Printing:EnglishAddress"]??"",
        ["tell"]=config["Printing:Telephone"]??"",["image_param"]=config["Printing:ReportImage"]??"",["reportTitle"]=title,["userName"]=actor.UserName
    };
    private DocumentPrintData Data(string template,string title,object snapshot,IReadOnlyList<IReadOnlyDictionary<string,string>> rows,UserContext actor)=>new(template,title,BackendSql.Version(snapshot),rows,Parameters(title,actor));
    private static string S(IReadOnlyDictionary<string,object> row,string key)=>BackendSql.Text(row.GetValueOrDefault(key));
    private static decimal N(IReadOnlyDictionary<string,object> row,string key)=>decimal.TryParse(S(row,key),NumberStyles.Number,CultureInfo.InvariantCulture,out var n)?n:0;
    private static long I(IReadOnlyDictionary<string,object> row,string key)=>long.TryParse(S(row,key),out var id)?id:0;
    private static string Date(IReadOnlyDictionary<string,object> row,string key)=>DateTime.TryParse(S(row,key),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var d)?d.ToString("dd/MM/yyyy",CultureInfo.InvariantCulture):S(row,key);
    private static string Time(IReadOnlyDictionary<string,object> row,string key)=>DateTime.TryParse(S(row,key),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind,out var d)?d.ToString("dd/MM/yyyy HH:mm",CultureInfo.InvariantCulture):S(row,key);
    private static async Task<IReadOnlyList<IReadOnlyDictionary<string,object>>> Rows(SqlConnection c,SqlTransaction t,string sql,CancellationToken ct,params (string Name,object Value)[] parameters)
    {await using var command=BackendSql.Command(c,t,sql);foreach(var (name,value) in parameters)command.Parameters.AddWithValue(name,value);return await BackendSql.RowsAsync(command,ct);}
    private static async Task DemandAccounts(SqlConnection c,SqlTransaction t,IEnumerable<long> accounts,UserContext actor,CancellationToken ct)
    {var denied=await LookupService.LoadForbiddenAccountIdsAsync(c,t,actor,"report",ct);if(accounts.Any(denied.Contains))throw new ApiException(4030,"ليس لديك صلاحية عرض حسابات المستند.","entryId",403);}
    private static async Task<string> Name(SqlConnection c,SqlTransaction t,string family,long id,CancellationToken ct)
    {
        if(id==0)return "";var (table,column)=family switch{"accounts"=>("tblAccounts","AccountName"),"materials"=>("tblMaterials","materialName"),"currencies"=>("tblCurrencies","CurrencyName"),"pumps"=>("tblPumps","pumpName"),"workers"=>("tblWorkers","workerName"),"users"=>("tblUsers","UserName"),_=>throw new InvalidOperationException("Fixed lookup family required")};
        var rows=await Rows(c,t,$"SELECT {column} value FROM dbo.{table} WHERE id=@id",ct,("@id",id));return rows.Count==0?"":S(rows[0],"value");
    }
    private static string MoneyWords(decimal amount,string currency)
    {
        var type=currency.Contains("دولار")?CurrencyInfo.Currencies.USA:currency.Contains("سعودي")?CurrencyInfo.Currencies.SaudiArabia:currency.Contains("يمني")?CurrencyInfo.Currencies.yemen:currency.Contains("ذهب")||currency.Contains("فضة")?CurrencyInfo.Currencies.Gold:CurrencyInfo.Currencies.Empty;
        return new ToWord(amount,new CurrencyInfo(type)).ConvertToArabic();
    }
}
