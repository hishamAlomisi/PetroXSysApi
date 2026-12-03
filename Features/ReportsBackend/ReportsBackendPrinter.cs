using System.Data;
using System.Globalization;
using System.Xml.Linq;
using Microsoft.Reporting.NETCore;
using PetroX.Api.Features.Printing;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.ReportsBackend;

public sealed class ReportsBackendPrinter(ReportsBackendService service, IConfiguration config, IWebHostEnvironment environment)
{
    private static readonly SemaphoreSlim Slots = new(2);
    public async Task<PdfResult> PrintAsync(string key, BackendReportFilter filter, UserContext actor, CancellationToken ct=default)
    {
        var d=ReportsBackendCatalog.Find(key);
        if(!d.PdfSupported)throw new ApiException(4001,"الطباعة غير متاحة لهذا التقرير.","reportKey");
        if(!OperatingSystem.IsWindows())throw new ApiException(5032,"طباعة التقارير تتطلب خادم Windows.",null,503);
        var loaded=await service.LoadAsync(d,filter,actor,true,ct);
        using var source=loaded.Data;
        if(filter.RowIndexes is not null)
        {
            if(filter.RowIndexes.Any(i=>i>=source.Rows.Count))throw new ApiException(4001,"أحد صفوف الطباعة غير موجود؛ حدّث التقرير.","rowIndexes");
            var selected=source.Clone();foreach(int index in filter.RowIndexes.Distinct().OrderBy(i=>i))selected.ImportRow(source.Rows[index]);
            source.Clear();foreach(DataRow row in selected.Rows)source.ImportRow(row);selected.Dispose();
        }
        if(source.Rows.Count==0)throw new ApiException(4004,"لا توجد سجلات للطباعة ضمن الفلترة المحددة.");
        if(source.Rows.Count>config.GetValue("Printing:MaximumRows",10000))throw new ApiException(4001,"التقرير كبير للطباعة؛ اختر فترة أقصر.");
        bool generic=loaded.Template=="backend-table.rdlc";
        string path=Path.Combine(environment.ContentRootPath,"Features","ReportsBackend","Templates",generic?"tank-details.rdlc":loaded.Template!);
        if(!File.Exists(path))throw new ApiException(5032,"قالب التقرير غير مثبت على الخادم.",null,503);
        await Slots.WaitAsync(ct);
        try
        {
            return await Task.Run(()=>
            {
                ct.ThrowIfCancellationRequested();
                var document=XDocument.Load(path);
                if(generic)PrepareTableDocument(document,source,key,filter);
                var dataset=document.Descendants().First(e=>e.Name.LocalName=="DataSet");
                var fields=dataset.Descendants().Where(e=>e.Name.LocalName=="Field").Select(e=>new
                { Name=e.Elements().Single(x=>x.Name.LocalName=="DataField").Value,
                  Type=e.Elements().FirstOrDefault(x=>x.Name.LocalName=="TypeName")?.Value ?? "System.String" }).ToArray();
                using var table=new DataTable(dataset.Attribute("Name")!.Value);
                foreach(var field in fields)table.Columns.Add(field.Name,field.Type=="System.Decimal"?typeof(decimal):field.Type=="System.DateTime"?typeof(DateTime):typeof(string));
                foreach(DataRow r in source.Rows)
                {
                    var values=Map(key,r,loaded,actor);
                    var row=table.NewRow();
                    foreach(var field in fields)
                    {
                        if(!values.TryGetValue(field.Name,out var value))
                        {
                            // The original trial template declares many unused model fields.
                            if(key!="trial-balance")throw new InvalidOperationException("Missing required report field: "+field.Name);
                            value="";
                        }
                        row[field.Name]=value??DBNull.Value;
                    }
                    table.Rows.Add(row);
                }
                using var report=new LocalReport();
                foreach (var format in document.Descendants().Where(e => e.Name.LocalName == "Format" &&
                    System.Text.RegularExpressions.Regex.IsMatch(e.Value, @"^(?:[NnFf]\d+|[#,]*0\.[0#]+)$")))
                    format.Value = actor.NumberMask;
                using var definition = new MemoryStream();
                document.Save(definition);
                definition.Position = 0;
                report.LoadReportDefinition(definition);
                report.EnableExternalImages=true;
                report.DataSources.Add(new ReportDataSource(table.TableName,table));
                var known=new Dictionary<string,string>
                {
                    ["Title"]=loaded.Title,["Filters"]=config["Printing:ArabicName"]??"PetroX",
                    ["Period"]=loaded.Title,["reportTitle"]=loaded.Title,["userName"]=actor.UserName,
                    ["arabicName"]=config["Printing:ArabicName"]??"PetroX",["englishName"]=config["Printing:EnglishName"]??"PetroX",
                    ["arabicAddress"]=config["Printing:ArabicAddress"]??"",["englishAddress"]=config["Printing:EnglishAddress"]??"",
                    ["tell"]=config["Printing:Telephone"]??"",["image_param"]=config["Printing:ReportImage"]??""
                };
                var allowed=document.Descendants().Where(e=>e.Name.LocalName=="ReportParameter").Select(e=>e.Attribute("Name")!.Value).ToHashSet();
                report.SetParameters(known.Where(p=>allowed.Contains(p.Key)).Select(p=>new ReportParameter(p.Key,p.Value)));
                byte[] bytes=report.Render("PDF");ct.ThrowIfCancellationRequested();
                return new PdfResult(key+"-"+filter.ReportKind+".pdf","application/pdf",Convert.ToBase64String(bytes));
            },ct);
        }
        finally{Slots.Release();}
    }

    private Dictionary<string,object?> Map(string key,DataRow r,LoadedBackendReport loaded,UserContext actor)
    {
        var values=new Dictionary<string,object?>();
        string Cell(object value)
        {
            if (value is decimal or double or float) return actor.DisplayNumber(Convert.ToDecimal(value,CultureInfo.InvariantCulture));
            string text = ReportsBackendService.Text(value);
            return ReportsBackendService.ProjectedDecimal(text, out decimal amount) ? actor.DisplayNumber(amount) : text;
        }
        if(key=="trial-balance")
        {
            for(int i=0;i<9;i++)values["param"+i]=Cell(r[i]);
            values["param9"]=loaded.Summary.GetValueOrDefault("balanced") is true?"1":"0";
            values["username"]=actor.UserName;values["type"]=loaded.Title;
        }
        else if(key=="tanks")
        {
            var map=new Dictionary<string,string>{["TankName"]="اسم الخزان",["MaterialName"]="اسم المادة",
                ["Balance"]="الكمية المتبقية",["Incoming"]="إجمالي وارد",["Outgoing"]="إجمالي منصرف",
                ["MovementType"]="نوع الحركة",["Quantity"]="الكمية",["MovementDate"]="التاريخ",["MovementMethod"]="طريقة الحركة"};
            foreach(var pair in map)if(r.Table.Columns.Contains(pair.Value))values[pair.Key]=r[pair.Value];
        }
        else if(key=="amanat")
        {
            string[] fields=loaded.ReportKind switch
            {
                0=>["AccountName","MaterialName","Balance","Unit"],
                1=>["AccountName","MaterialName","Incoming","Outgoing","Balance","Unit"],
                2=>["Id","AccountName","MaterialName","Quantity","InterestRate","InterestQuantity","Unit","Date","Notes","UserName","EnteredAt"],
                _=>["Id","AccountName","PumpName","WorkerName","MaterialName","Quantity","Unit","TargetName","CarType","CarNumber","DriverName","DriverPhone","SpendNumber","Date","Notes","UserName","EnteredAt"]
            };
            if(r.Table.Columns.Count!=fields.Length)throw new InvalidOperationException("Amanat query/print schema mismatch.");
            for(int i=0;i<fields.Length;i++)values[fields[i]]=Cell(r[i]);
        }
        else if(key=="currency-differences")
        {
            bool summary = ReportsBackendService.Text(r["rowType"]) is "total" or "closing";
            string Money(string column, bool blankZero)
            {
                var amount = Convert.ToDecimal(r[column],CultureInfo.InvariantCulture);
                return blankZero && amount==0 ? "" : actor.DisplayNumber(amount);
            }
            values["maden"]=Money("مدين",!summary);
            values["daen"]=Money("دائن",!summary);
            values["total"]=Money("الرصيد",false);
            values["statue"]=r["حالته"];
            values["currency"]=r["العملة"];
            values["notes"]=r["البيان"];
            values["accountname"]=r["المستند"];
            values["date"]=r["التاريخ"];
            values["username"]=actor.UserName;
            values["time"]=DateTime.Today.ToString("dd/MM/yyyy",CultureInfo.InvariantCulture);
            values["type"]=loaded.Template=="currency-differences-detail.rdlc" ? "تقرير فوارق صرف العملات (مع رصيد تفصيلي)" : "تقرير فوارق صرف العملات";
            values["ExchangeNameA"]=config["Printing:ArabicName"]??"بترو إكس";
            values["ExchangeNameE"]=config["Printing:EnglishName"]??"PetroX";
            values["AddressA"]=config["Printing:ArabicAddress"]??"";
            values["AddressE"]=config["Printing:EnglishAddress"]??"";
            values["Tell"]=config["Printing:Telephone"]??"";
        }
        else if(loaded.Template=="backend-table.rdlc")
            for(int i=0;i<r.Table.Columns.Count;i++)values["C"+i]=Cell(r[i]);
        return values;
    }

    // The legacy station print methods also contain outdated column-count branches.
    // Export the actual source query schema through the established tank report layout.
    private static void PrepareTableDocument(XDocument document,DataTable source,string key,BackendReportFilter filter)
    {
        var n=document.Root!.Name.Namespace;
        var tablix=document.Descendants(n+"Tablix").Single();
        var body=tablix.Element(n+"TablixBody")!;
        var columns=body.Element(n+"TablixColumns")!;
        var rows=body.Element(n+"TablixRows")!.Elements(n+"TablixRow").ToArray();
        var header=rows[0].Element(n+"TablixCells")!;var detail=rows[1].Element(n+"TablixCells")!;
        var headerCell=new XElement(header.Elements().First());var detailCell=new XElement(detail.Elements().First());
        columns.RemoveNodes();header.RemoveNodes();detail.RemoveNodes();
        var members=tablix.Element(n+"TablixColumnHierarchy")!.Element(n+"TablixMembers")!;
        var member=new XElement(members.Elements().First());members.RemoveNodes();
        var visible=source.Columns.Cast<DataColumn>().Select((c,i)=>(Column:c,Index:i)).Where(x=>!ReportsBackendService.HiddenColumn(key,x.Column,filter)).ToArray();
        bool wide=visible.Length>10;decimal width=wide?40m:27.5m;
        foreach(var (column,index) in visible.Reverse())
        {
            columns.Add(new XElement(n+"TablixColumn",new XElement(n+"Width",(width/visible.Length).ToString("0.#####",CultureInfo.InvariantCulture)+"cm")));
            foreach(var (cells,prototype,isHeader) in new[]{(header,headerCell,true),(detail,detailCell,false)})
            {
                var cell=new XElement(prototype);var text=cell.Descendants(n+"Textbox").Single();
                text.SetAttributeValue("Name",(isHeader?"HeaderC":"DataC")+index);
                text.Descendants(n+"Value").First().Value=isHeader?column.ColumnName:$"=Fields!C{index}.Value";
                foreach(var size in text.Descendants(n+"FontSize"))size.Value=wide?"8pt":"10pt";
                foreach(var format in text.Descendants(n+"Format").ToArray())format.Remove();
                cells.Add(cell);
            }
            members.Add(new XElement(member));
        }
        tablix.Element(n+"DataSetName")!.Value="BackendReportData";tablix.Element(n+"Width")!.Value=width.ToString(CultureInfo.InvariantCulture)+"cm";
        var dataset=document.Descendants(n+"DataSet").Single();dataset.SetAttributeValue("Name","BackendReportData");
        var fields=dataset.Element(n+"Fields")!;fields.RemoveNodes();
        for(int i=0;i<source.Columns.Count;i++)fields.Add(new XElement(n+"Field",new XAttribute("Name","C"+i),new XElement(n+"DataField","C"+i),new XElement(XName.Get("TypeName","http://schemas.microsoft.com/SQLServer/reporting/reportdesigner"),"System.String")));
        foreach(var item in document.Root.Element(n+"Body")!.Element(n+"ReportItems")!.Elements())if(item.Element(n+"Width") is { } w)w.Value=width.ToString(CultureInfo.InvariantCulture)+"cm";
        document.Root.Element(n+"Width")!.Value=width.ToString(CultureInfo.InvariantCulture)+"cm";
        if(wide){var page=document.Root.Element(n+"Page")!;page.Element(n+"PageWidth")!.Value="42cm";page.Element(n+"PageHeight")!.Value="29.7cm";}
    }
}
