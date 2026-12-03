using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Reporting.NETCore;
using PetroX.Api.Features.Printing;
using PetroX.Api.Features.Reports;
using PetroX.Api.Infrastructure;
using PetroX.Api.Reports;

namespace PetroX.Api.Services;

/// <summary>Renders the original, unchanged dataAcess RDLC layouts to PDF.</summary>
public sealed class PrintService(VoucherService vouchers, StatementService statements, IConfiguration config, IWebHostEnvironment environment, DailySalesService? dailySales = null)
{
    private static readonly SemaphoreSlim PrintSlots = new(2);
    private static readonly HashSet<string> Templates = ["simpleTiesRpt", "ReceiveFundRpt", "rptAllAccounts", "rptAllAccountsByOneCurrency", "rptOneAccountTotal", "rptOneDetails1", "rptOneDetails2", "rpt_saleBill"];

    public async Task<PdfResult> DailySaleAsync(long entryId,UserContext user,CancellationToken ct)
    {
        user.Demand(DailySalesService.Form,"buttonX7");
        var sale=await (dailySales??throw new InvalidOperationException("Daily sales service missing.")).GetAsync(entryId,user,ct);
        string Format(decimal value)=>value==0?"":user.DisplayNumber(value);
        var rows=new List<Dictionary<string,string>>();
        foreach(var row in sale.Rows)
            rows.Add(new(){["param0"]=sale.CurrencyName,["param1"]=row.PumpName,["param2"]=row.MaterialName,["param3"]=Format(row.PreviousRead),["param4"]=Format(row.CurrentRead??0),["param5"]=Format(row.SoldQuantity),["param6"]=Format(row.Price),["param7"]=Format(row.TotalAmount),["param8"]=row.WorkerName,["param9"]=Format(row.TotalQuantity),["param10"]=user.UserName,["param11"]=DateTime.Now.ToString(CultureInfo.CurrentCulture),["param12"]=sale.Notes,["param13"]=sale.DifferenceAccountName,["param14"]=sale.Payments.Select(p=>p.AccountId).Distinct().Count()>1?"تدفيع متعدد":sale.AccountName,["param15"]=Format(sale.Remaining),["param16"]=Format(sale.PayAmount),["param17"]=Format(row.Amanat),["param18"]=Format(sale.BillTotal),["param19"]=sale.Date.ToDateTime(TimeOnly.MinValue).ToString(CultureInfo.CurrentCulture),["param20"]=sale.DocumentId.ToString(CultureInfo.InvariantCulture)});
        foreach(var total in sale.MaterialTotals)
            rows.Add(new(){["param0"]=sale.CurrencyName,["param2"]="اجمالي ال"+total.MaterialName,["param5"]=Format(total.SoldQuantity),["param6"]=Format(total.SoldQuantity==0?0:total.TotalAmount/total.SoldQuantity),["param7"]=Format(total.TotalAmount),["param9"]=Format(total.TotalQuantity),["param17"]=Format(total.Amanat),["param18"]=Format(sale.BillTotal),["param20"]=sale.DocumentId.ToString(CultureInfo.InvariantCulture)});
        return await RenderAsync("rpt_saleBill",rows,"عمليات البيع اليومية","daily-sale-"+entryId+".pdf",ct);
    }

    public async Task<PdfResult> VoucherAsync(string kind, long entryId, UserContext user, CancellationToken ct)
    {
        kind = kind.Trim().ToLowerInvariant();
        var voucher = await vouchers.GetAsync(kind, entryId, user, ct);
        user.Demand(kind switch { "simple" => "frmSimpleTies", "payment" => "frmSpending", _ => "frmRecivingFound" }, "buttonX1");
        decimal printedAmount = Math.Abs(voucher.Amount);
        var row = new Dictionary<string, string> {
            ["number"] = voucher.DocumentId.ToString(CultureInfo.InvariantCulture),
            ["amount"] = user.DisplayNumber(printedAmount),
            ["currency"] = voucher.CurrencyName, ["accountname"] = kind == "simple" ? voucher.FromAccountName : voucher.AccountName ?? "",
            ["accountname2"] = kind == "simple" ? voucher.ToAccountName : voucher.HandedBy,
            ["notes"] = voucher.Notes, ["date"] = voucher.Date.ToDateTime(TimeOnly.MinValue).ToString(CultureInfo.CurrentCulture),
            ["username"] = voucher.UserName, ["time"] = kind == "simple" ? "" : voucher.EnterTime,
            ["det1"] = kind == "payment" ? "يصرف للاخ:" : "استلمنا من الاخ:",
            ["det2"] = kind == "payment" ? "صرف من حسابه لدينا" : "قبض الى حسابه لدينا",
            ["stringAmount"] = MoneyWords(printedAmount, voucher.CurrencyName)
        };
        return await RenderAsync(kind == "simple" ? "simpleTiesRpt" : "ReceiveFundRpt", [row],
            kind == "simple" ? "سند قيد" : kind == "payment" ? "سند صرف عملاء" : "سند قبض عملاء",
            $"{kind}-{entryId}.pdf", ct);
    }
    public async Task<PdfResult> AllAccountsAsync(AllAccountsFilter filter, UserContext user, CancellationToken ct)
    {
        var selection=(filter as AllAccountsPrintFilter)?.SelectedRowIndexes;
        user.Demand("frmAccountsReports", selection is null ? "btnPrintAll1" : "btnPrintOne1");
        return await RenderReportAsync(Selected(await statements.AllAsync(filter, user, ct, true,selection is not null),selection,(filter as AllAccountsPrintFilter)?.ExpectedSnapshotVersion), user, ct);
    }
    public async Task<PdfResult> AccountAsync(AccountFilter filter, UserContext user, CancellationToken ct)
    {
        var selection=(filter as AccountPrintFilter)?.SelectedRowIndexes;
        user.Demand("frmAccountsReports", selection is null ? "btnPrintAll2" : "btnPrintOne2");
        return await RenderReportAsync(Selected(await statements.SingleAsync(filter, user, ct, true,selection is not null),selection,(filter as AccountPrintFilter)?.ExpectedSnapshotVersion), user, ct);
    }
    private static ReportResult Selected(ReportResult report,IReadOnlyList<int>? selection,string? expected)
    {
        if(selection is null)return report;
        PetroX.Api.Infrastructure.Backend.BackendSql.DemandVersion(expected,report.SnapshotVersion);
        if(selection.Count==0||selection.Count>10000||selection.Any(i=>i<0||i>=report.Rows.Count)||selection.Distinct().Count()!=selection.Count)
            throw new ApiException(4000,"حدد صفوفاً صحيحة من نتيجة الكشف نفسها دون تكرار.","selectedRowIndexes");
        var rows=selection.Order().Select(i=>report.Rows[i]).ToArray();
        return report with{Rows=rows,TotalRows=rows.Length,Page=1,PageSize=rows.Length};
    }
    private Task<PdfResult> RenderReportAsync(ReportResult report, UserContext user, CancellationToken ct)
    {
        var map = new Dictionary<string, string> {
            ["debit"]="maden",["credit"]="daen",["currency"]="currencyName",["accountName"]="accountName",
            ["mcDebit"]="mcMden",["mcCredit"]="mcDaen",["balance"]="amount",["balanceStatus"]="amountType",
            ["documentType"]="processType",["documentNumber"]="processNumber",["date"]="thedate",["notes"]="details"
        };
        var rows = new List<Dictionary<string, string>>();
        foreach (var source in report.Rows)
        {
            var row = new Dictionary<string, string> { ["userName"] = user.UserName, ["title"] = DateTime.Now.ToString(CultureInfo.CurrentCulture) };
            foreach (var field in map) row[field.Value] = source.TryGetValue(field.Key, out var value) ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? "" : "";
            var kind = Convert.ToString(source.GetValueOrDefault("rowKind"));
            bool closing = kind == "closing" || kind == "balance" && (row["amount"] == "الرصيد" || row["currencyName"] == "الرصيد");
            if (closing && string.IsNullOrWhiteSpace(row["details"]))
            {
                decimal debit = Parse(row["maden"]), credit = Parse(row["daen"]);
                string currency = row["currencyName"] is "" or "الرصيد" or "الاجمالي" ? Convert.ToString(source.GetValueOrDefault("sourceCurrency")) ?? "" : row["currencyName"];
                decimal amount = credit - debit;
                if (amount != 0) row["details"] = (amount < 0 ? "الرصيد عليكم " : "الرصيد لكم ") + MoneyWords(Math.Abs(amount), currency);
            }
            foreach (var key in new[] { "maden", "daen", "mcMden", "mcDaen", "amount" })
                if (row.TryGetValue(key, out var text) && decimal.TryParse(text, NumberStyles.Number, CultureInfo.InvariantCulture, out var number))
                    row[key] = user.DisplayNumber(number);
            rows.Add(row);
        }
        return RenderAsync(Path.GetFileNameWithoutExtension(report.Template), rows, report.Title, "statement.pdf", ct);
    }
    private async Task<PdfResult> RenderAsync(string template, IReadOnlyList<Dictionary<string, string>> rows, string title, string fileName, CancellationToken ct)
    {
        if (!OperatingSystem.IsWindows()) throw new ApiException(5032, "خدمة طباعة القوالب الأصلية تتطلب خادم Windows.", null, 503);
        if (!Templates.Contains(template)) throw new ApiException(4000, "قالب الطباعة المطلوب غير معتمد.");
        if (rows.Count == 0) throw new ApiException(4004, "لا توجد سجلات للطباعة ضمن الفلترة المحددة.");
        if (rows.Count > config.GetValue("Printing:MaximumRows", 10000)) throw new ApiException(4000, "الكشف كبير للطباعة دفعة واحدة. حدد فترة أقصر أو عملة محددة.");
        await PrintSlots.WaitAsync(ct);
        try
        {
            return await Task.Run(() =>
            {
                ct.ThrowIfCancellationRequested();
                var path = Path.Combine(environment.ContentRootPath, "Reports/Templates", template + ".rdlc");
                var document = XDocument.Load(path);
                using var table = new DataTable("DataSet1");
                var fields = document.Descendants().Where(e => e.Name.LocalName == "DataField").Select(e => e.Value).Distinct().ToArray();
                foreach (var field in fields) table.Columns.Add(field, typeof(string));
                foreach (var source in rows)
                {
                    var row = table.NewRow();
                    foreach (var field in fields) row[field] = source.GetValueOrDefault(field, "");
                    table.Rows.Add(row);
                }
                using var report = new LocalReport();
                report.ReportPath = path;
                report.EnableExternalImages = true;
                report.DataSources.Add(new ReportDataSource("DataSet1", table));
                var parameters = new Dictionary<string, string> {
                    ["arabicName"]=config["Printing:ArabicName"] ?? "PetroX",["englishName"]=config["Printing:EnglishName"] ?? "PetroX",
                    ["arabicAddress"]=config["Printing:ArabicAddress"] ?? "",["englishAddress"]=config["Printing:EnglishAddress"] ?? "",
                    ["tell"]=config["Printing:Telephone"] ?? "",["image_param"]=config["Printing:ReportImage"] ?? "",
                    ["reportTitle"]=title
                };
                var allowed = document.Descendants().Where(e => e.Name.LocalName == "ReportParameter").Select(e => (string?)e.Attribute("Name")).ToHashSet();
                report.SetParameters(parameters.Where(p => allowed.Contains(p.Key)).Select(p => new ReportParameter(p.Key, p.Value)));
                // These original voucher layouts are 19.02528 cm wide, slightly more
                // than A4 minus two 1 cm margins. Preserve the layout and A4 size while
                // reserving enough width to avoid a second page containing only its edge.
                string? deviceInfo = template is "simpleTiesRpt" or "ReceiveFundRpt"
                    ? "<DeviceInfo><MarginRight>0.97cm</MarginRight></DeviceInfo>" : null;
                var bytes = report.Render("PDF", deviceInfo);
                ct.ThrowIfCancellationRequested();
                return new PdfResult(fileName, "application/pdf", Convert.ToBase64String(bytes));
            }, ct);
        }
        finally { PrintSlots.Release(); }
    }
    private static decimal Parse(string value) => decimal.TryParse(value, NumberStyles.Number, CultureInfo.InvariantCulture, out var parsed) ? parsed : 0m;
    private static string MoneyWords(decimal amount, string currency)
    {
        var type = currency.Contains("دولار") ? CurrencyInfo.Currencies.USA :
            currency.Contains("سعودي") ? CurrencyInfo.Currencies.SaudiArabia :
            currency.Contains("يمني") ? CurrencyInfo.Currencies.yemen :
            currency.Contains("ذهب") || currency.Contains("فضة") ? CurrencyInfo.Currencies.Gold : CurrencyInfo.Currencies.Empty;
        return new ToWord(amount, new CurrencyInfo(type)).ConvertToArabic();
    }
}
