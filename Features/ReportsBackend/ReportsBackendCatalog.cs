using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.ReportsBackend;

public static class ReportsBackendCatalog
{
    public static readonly IReadOnlyList<BackendReportDefinition> Definitions =
    [
        Define("trial-balance", "ميزان المراجعة", "frm_TrialBalance", "accounting",
            ["dateMode", "date", "from", "to", "level", "hideZero", "accountIds"],
            [new(0, "ميزان المراجعة")], true),
        Define("monthly-balances", "تقرير الأرصدة الشهرية للحسابات", "frm_MonthAmounts", "accounting",
            ["year"], [new(0, "الأرصدة الشهرية")], false),
        Define("amanat", "تقرير الأمانات", "frmAmanatReport", "station",
            ["dateMode", "date", "from", "to", "reportKind", "accountId", "materialId", "pumpId"],
            [new(0, "الكميات المتبقية"), new(1, "إجمالي الوارد والمنصرف"), new(2, "تفاصيل الوارد"), new(3, "تفاصيل المنصرف")], true),
        Define("tanks", "تقرير كميات الخزانات", "frm_TankQuantityReport", "station",
            ["dateMode", "date", "from", "to", "reportKind", "materialId", "tankId"],
            [new(0, "تقرير إجمالي"), new(1, "إجمالي وارد ومنصرف"), new(2, "تقرير تفصيلي")], true),
        Define("station-sales", "تقرير حركة المبيعات", "frmReports", "station",
            ["dateMode","date","from","to","reportKind","materialId","storageAccountId","pumpId","workerId","timeId","groupTotals"],
            [new(0,"إجمالي المبيعات"),new(1,"تفاصيل المبيعات"),new(2,"إجمالي الكميات"),new(3,"تفاصيل الكميات")], true),
        Define("station-purchases", "تقرير حركة المشتريات", "frmBuyReports", "station",
            ["dateMode","date","from","to","reportKind","materialId","storageAccountId","supplierAccountId","groupTotals"],
            [new(0,"إجمالي المشتريات"),new(1,"تفاصيل المشتريات")], true),
        Define("station-daily", "تقرير عام الحركة اليومية", "frmGeneralReport", "station",
            ["dateMode","date","from","to","reportKind","materialId","storageAccountId","groupTotals"],
            [new(0,"إجمالي الحركة"),new(1,"تفاصيل الحركة"),new(2,"تفاصيل الوارد"),new(3,"تفاصيل المنصرف")], true),
        Define("station-stock", "تقرير المخزون", "frmStoreReport", "station",
            ["dateMode","date","from","to","reportKind","materialId","storageAccountId"],
            [new(0,"إجمالي كميات وقيمة المخزون"),new(1,"إجمالي الكميات"),new(2,"الوارد والمنصرف")], true),
        Define("station-costs", "تقرير أجور وتكاليف شراء المشتقات", "frmAjoorReprt", "station",
            ["dateMode","date","from","to","reportKind","materialId","supplierAccountId","groupTotals"],
            [new(0,"إجمالي الأجور"),new(1,"تفاصيل الأجور")], true),
        Define("financial-position","قائمة المركز المالي","frm_MoniesCenterMenu","accounting",
            ["dateMode","date","from","to","level"],[new(0,"قائمة المركز المالي")],true),
        Define("general-ledger","تقرير دفتر الأستاذ العام","frm_ProfessorNoteBook","accounting",
            ["dateMode","date","from","to","accountId","currencyId","permissionGroupId"],[new(0,"دفتر الأستاذ العام")],true),
        Define("cash-movement","نقدية الصندوق","frm_FoundAmounts","accounting",
            ["dateMode","date","from","to","accountId","currencyId","documentType","reportKind","groupByAccount","groupByDocument","groupByDate"],
            [new(0,"تفاصيل نقدية الصندوق"),new(1,"نقدية الصندوق مجمعة")],true),
        Define("currency-trades","تقرير البيع والشراء","frm_SellsAndBuyReports","accounting",
            ["dateMode","date","from","to","accountId","accountGroupId","currencyId","reportKind"],
            [new(0,"شراء تفصيلي"),new(1,"شراء إجمالي"),new(2,"بيع تفصيلي"),new(3,"بيع إجمالي")],true),
        Define("branch-accounts","تقرير كشف حساب تجميع حسب الفروع","frm_BranchesAccountingReport","accounting",
            ["dateMode","date","from","to","accountId","accountIds","currencyId","permissionGroupId","reportKind","side","includeUnassigned","mergeProfitLoss","hideIncomeExpense"],
            [new(0,"أرصدة الفروع لكل عملة"),new(1,"إجمالي الحسابات لكل عملة"),new(2,"أرصدة الفروع بعملة واحدة"),new(3,"أرصدة الفروع بجميع العملات")],true),
        Define("currency-differences","تقرير حسابات الفوارق","frm_CurrenciesExchDeffReport","accounting",
            ["dateMode","date","from","to","accountId","accountIds","currencyId","permissionGroupId","reportKind","noPreviousAmount"],
            [new(0,"كشف تفصيلي"),new(1,"كشف مجمع باليوم")],true),
        Define("profit-loss","قائمة الأرباح والخسائر","frm_arbahLock","accounting",
            ["dateMode","date","from","to","level","permissionGroupId"],[new(0,"الأرباح والخسائر")],true),
        Define("overdue-accounts","الحسابات المديونة المتأخرة","frm_madeenShow","accounting",
            ["date","accountId","accountIds"],[new(0,"ديون تجاوزت 30 يوماً")],false),
        Define("operation-history","استعلام العمليات","frm_History","administration",
            ["dateMode","date","from","to","userId","documentType","operationType","historyId","reportKind"],
            [new(0,"العمليات"),new(1,"تفاصيل التغيير")],false)
    ];

    private static BackendReportDefinition Define(string key, string title, string form, string domain,
        string[] filters, BackendReportVariant[] variants, bool print) =>
        new(key, title, form, domain, filters, variants, print,
            $"/api/v1/backend/reports/{key}/query", print ? $"/api/v1/backend/reports/{key}/pdf" : null);

    public static BackendReportDefinition Find(string key) => Definitions.FirstOrDefault(x => x.Key == key)
        ?? throw new ApiException(4004, "التقرير المطلوب غير موجود.", "reportKey", 404);

    public static string PermissionControl(string key,bool print=false,bool selected=false) => key switch
    {
        "trial-balance" => print?selected?"btnPrintOne1":"btnPrintAll1":"btnRefersh",
        "monthly-balances" => "button2",
        "amanat" or "station-sales" or "station-purchases" or "station-daily" or "station-stock" or "station-costs" => print?selected?"buttonX2":"buttonX1":"btnMaterialRef",
        "tanks" => print?"btnPrint":"btnShow",
        "financial-position" => print?"button6":"button2",
        "general-ledger" or "branch-accounts" => print?selected?"button7":"button6":"button8",
        "cash-movement" => print?selected?"button4":"button3":"button1",
        "currency-trades" => print?selected?"button7":"button6":"button2",
        "currency-differences" => print?selected?"button4":"button3":"button1",
        "profit-loss" => print?"button6":"button2",
        "operation-history" or "overdue-accounts" => "button2",
        _=>""
    };

    public static string[] MenuControls(string key) => key switch
    {
            "trial-balance" => ["ts7", "ميزانالمراجعةToolStripMenuItem"],
            "monthly-balances" => ["ts6", "تقريرالأرصدةالشهريةللحساباتToolStripMenuItem"],
            // These names are the bound frm_container controls in the desktop source.
            "amanat" => ["الأماناتToolStripMenuItem", "تقاريرالاماناتToolStripMenuItem"],
            "tanks" => ["تقاريرالمحطةToolStripMenuItem", "tankQuantityReportToolStripMenuItem"],
            "station-sales" => ["تقاريرالمحطةToolStripMenuItem","تقريرحركةالمبيعاتToolStripMenuItem"],
            "station-purchases" => ["تقاريرالمحطةToolStripMenuItem","تقريرحركةالمشترياتToolStripMenuItem"],
            "station-daily" => ["تقاريرالمحطةToolStripMenuItem","تقريرعامالحركةاليوميةToolStripMenuItem"],
            "station-stock" => ["تقاريرالمحطةToolStripMenuItem","تقريرالمخزونToolStripMenuItem"],
            "station-costs" => ["تقاريرالمحطةToolStripMenuItem","تقريراجوروتكاليفشراءالمشتقاتToolStripMenuItem"],
            "financial-position" => ["ts7","قائمةالمركزالماليToolStripMenuItem"],
            "general-ledger" => ["ts6","تقريردفترالاستاذالعامToolStripMenuItem"],
            "cash-movement" => ["ts6","نقديةالصندوقToolStripMenuItem"],
            "currency-trades" => ["ts3","تقاريرالبيعوالشراءToolStripMenuItem"],
            "branch-accounts" => ["ts6","تقريركشفحسابتجميعحسبالفروعToolStripMenuItem"],
            "currency-differences" => ["ts6","تقريرفوارقصرفالعملاتToolStripMenuItem"],
            "profit-loss" => ["ts7","قيودالاقفالToolStripMenuItem"],
            "operation-history" => ["ts6","toolStripMenuItem2"],
            _ => []
    };

    internal static void Demand(BackendReportDefinition definition, UserContext actor, bool print = false,bool selected=false)
    {
        foreach (string control in MenuControls(definition.Key)) actor.Demand("frm_container", control);
        actor.Demand(definition.FormName);
        actor.Demand(definition.FormName, PermissionControl(definition.Key,print,selected));
    }
}
