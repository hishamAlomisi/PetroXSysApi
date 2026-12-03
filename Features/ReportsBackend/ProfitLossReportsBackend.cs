using System.Data;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.ReportsBackend;

// Preserves the active desktop profit/loss hierarchy, markers, prefix sums and footer formula.
internal static class ProfitLossReportsBackend
{
    internal sealed class ProfitRequest { internal string Level="4th";internal bool IncludeValues=true;internal required Func<decimal,string> DisplayNumber; }
    internal sealed class ProfitResult { internal DataTable Table=new();internal string UserFilter="",ExpenseFilter="",IncomeFilter="";internal decimal LastAmount,Expenses,Income;internal HashSet<int> RedRows=[]; }
    internal static string NumericKey(object? value) {string text=Convert.ToString(value,CultureInfo.InvariantCulture)??"";return decimal.TryParse(text,NumberStyles.Number,CultureInfo.InvariantCulture,out var number)?number.ToString("G29",CultureInfo.InvariantCulture):text;}
    private static DataRow RootAccount(ProfitSession session,string name,string excluded)=>session.Accounts.Rows.Cast<DataRow>().FirstOrDefault(r=>Convert.ToString(r["AccountName"])!.Contains(name,StringComparison.Ordinal)&&!session.Excluded.Contains(Convert.ToInt64(r["ID"])))
        ??throw new ApiException(4004,"لم يوجد الحساب الرئيسي المطلوب للتقرير: "+name);
		private static List<DataRow> FindChildren(DataTable accounts, string number)
		{
			string text = NumericKey(number);
			List<DataRow> list = new List<DataRow>();
			foreach (DataRow row in accounts.Rows)
			{
				if (NumericKey(row["fathernumber"]) == text)
				{
					list.Add(row);
				}
			}
			return list;
		}
		private static int Depth(string level)
		{
			int result;
			switch (level)
			{
			default:
				result = 4;
				break;
			case "3rd":
				result = 3;
				break;
			case "2nd":
				result = 2;
				break;
			case "1st":
				result = 1;
				break;
			}
			return result;
		}
		private static void AddRow(DataTable table, string name, string number, string level)
		{
			table.Rows.Add(DBNull.Value, DBNull.Value, name, number, level);
		}
		internal static ProfitResult BuildProfitReport(ProfitSession session, ProfitRequest request)
		{
			ProfitResult profitResult = new ProfitResult();
			profitResult.UserFilter = "";
			DataTable table = session.GetTable("select accountslist from tblAccountsGroups where id=5");
			string excluded = ((table.Rows.Count == 0 || table.Rows[0][0].ToString()! == "" || table.Rows[0][0].ToString()! == " ") ? "0" : table.Rows[0][0].ToString()!);
			DataRow dataRow = RootAccount(session, "المصروفات", excluded);
			DataRow dataRow2 = RootAccount(session, "الإيرادات", excluded);
			DataTable table2 = session.GetTable("select * from tblaccounts");
			int num = Depth(request.Level);
			List<string> list = new List<string>();
			HashSet<string> hashSet = new HashSet<string>();
			List<string> list2 = new List<string>();
			DataRow[] array = new DataRow[2] { dataRow, dataRow2 };
			foreach (DataRow dataRow3 in array)
			{
				if (dataRow3["fathernumber"].ToString()! != "0" || dataRow3["accountreference"].ToString()! != "حساب الأرباح والخسائر" || num < 2)
				{
					continue;
				}
				string text = dataRow3["accountnumber"].ToString()!;
				if (hashSet.Add(NumericKey(text)))
				{
					list.Add(text);
				}
				if (num < 3)
				{
					continue;
				}
				foreach (DataRow item in FindChildren(table2, text))
				{
					string text2 = item["accountnumber"].ToString()!;
					if (hashSet.Add(NumericKey(text2)))
					{
						list.Add(text2);
					}
					if (num < 4)
					{
						continue;
					}
					foreach (DataRow item2 in FindChildren(table2, text2))
					{
						string text3 = item2["accountnumber"].ToString()!;
						if (hashSet.Add(NumericKey(text3)))
						{
							list.Add(text3);
						}
						foreach (DataRow item3 in FindChildren(table2, text3))
						{
							list2.Add(item3["accountnumber"].ToString()!);
						}
					}
				}
			}
			Dictionary<string, DataTable> dictionary = new Dictionary<string, DataTable>();
			if (list.Count > 0)
			{
				StringBuilder stringBuilder = new StringBuilder("SET NOCOUNT ON;");
				foreach (string item4 in list)
				{
					stringBuilder.Append("select * from tblaccounts where fathernumber=").Append(item4).Append(" ;");
				}
				DataSet dataSet = session.GetDataSet(stringBuilder.ToString()!);
				for (int j = 0; j < list.Count; j++)
				{
					dictionary[NumericKey(list[j])] = dataSet.Tables[j];
				}
			}
			HashSet<string> hashSet2 = new HashSet<string>();
			if (list2.Count > 0)
			{
				DataTable table3 = session.GetTable("select DISTINCT accountnumber from view1 where accountnumber in(" + string.Join(",", list2) + ") " + profitResult.UserFilter);
				foreach (DataRow row in table3.Rows)
				{
					hashSet2.Add(NumericKey(row[0]));
				}
			}
			profitResult.Table = new DataTable();
			string[] array2 = new string[5] { "الحالة", "القيمة الجزئية", "اسم الحساب", "رقم الحساب", " المستوى" };
			foreach (string columnName in array2)
			{
				profitResult.Table.Columns.Add(columnName);
			}
			profitResult.ExpenseFilter = AddSection(profitResult.Table, dataRow, income: false, num, dictionary, hashSet2);
			profitResult.IncomeFilter = AddSection(profitResult.Table, dataRow2, income: true, num, dictionary, hashSet2);
			AddRow(profitResult.Table, "الاجـــمالي ", dataRow2["accountnumber"].ToString()!, "15");
			if (request.IncludeValues)
			{
				FillProfitValues(session, profitResult, request);
			}
			return profitResult;
		}
		private static string AddSection(DataTable table, DataRow root, bool income, int depth, Dictionary<string, DataTable> children, HashSet<string> present)
		{
			string text = root["accountnumber"].ToString()!;
			string result = "";
			if (root["fathernumber"].ToString()! == "0" && root["accountreference"].ToString()! == "حساب الأرباح والخسائر")
			{
				AddRow(table, income ? "     الأيـــــــــــــرادات" : " المصـــــــروفات", text, "1");
				result = "view1.accountnumber in(" + text;
				if (depth >= 2 && children.TryGetValue(NumericKey(text), out var value))
				{
					foreach (DataRow row in value.Rows)
					{
						string text2 = row["accountnumber"].ToString()!;
						AddRow(table, row["accountname"].ToString()!, text2, "2");
						result = result + "," + text2;
						if (depth >= 3 && children.TryGetValue(NumericKey(text2), out var value2))
						{
							foreach (DataRow row2 in value2.Rows)
							{
								string text3 = row2["accountnumber"].ToString()!;
								AddRow(table, "------" + row2["accountname"], text3, "3");
								result = result + "," + text3;
								if (depth >= 4 && children.TryGetValue(NumericKey(text3), out var value3))
								{
									foreach (DataRow row3 in value3.Rows)
									{
										string text4 = row3["accountnumber"].ToString()!;
										if (present.Contains(NumericKey(text4)))
										{
											AddRow(table, "                       " + row3["accountname"], text4, "4");
											result = result + "," + text4;
										}
									}
								}
								AddRow(table, (income ? "------(إجمالــي " : "------( إجمالــي ") + row2["accountname"]?.ToString()! + ")", text3, "11");
							}
						}
						AddRow(table, (income ? "<<إجمالــي " : "<< إجمالــي ") + row["accountname"]?.ToString()! + ">>", text2, "22");
					}
				}
				result += ")";
			}
			AddRow(table, income ? "اجمــــالي الإيرادات" : "اجمــــالي المصروفات", text, income ? "13" : "12");
			return result;
		}
		private static void FillProfitValues(ProfitSession session, ProfitResult result, ProfitRequest request)
		{
            Dictionary<string,decimal> dictionary=[];HashSet<string> hashSet2=[];
            foreach(string number in result.Table.Rows.Cast<DataRow>().Where(r=>r[4].ToString()! is not ("1" or "2" or "3")).Select(r=>r[3].ToString()!).Distinct())
            {
                var matches=session.Ledger.Where(v=>v.Number.StartsWith(number,StringComparison.Ordinal)).ToArray();
                dictionary[number]=matches.Sum(v=>v.Amount);if(matches.Length==0)hashSet2.Add(number);
            }
            for (int j = 0; j < result.Table.Rows.Count; j++)
			{
				session.CancellationToken.ThrowIfCancellationRequested();
				DataRow dataRow2 = result.Table.Rows[j];
				string text2 = dataRow2[4].ToString()!;
				if (text2 == "1" || text2 == "2" || text2 == "3")
				{
					continue;
				}
				decimal num = (result.LastAmount = dictionary[dataRow2[3].ToString()!]);
				if (num == 0m)
				{
					if (hashSet2.Contains(dataRow2[3].ToString()!))
					{
						dataRow2[1] = "";
					}
				}
				else if (text2 == "12" || text2 == "13")
				{
					dataRow2[0] = ((num < 0m) ? ("(" + request.DisplayNumber(-num) + ")") : request.DisplayNumber(num));
					dataRow2[1] = ((num < 0m) ? "-" : "+");
					if (num < 0m)
					{
						result.RedRows.Add(j);
					}
					if (text2 == "12")
					{
						result.Expenses = num;
					}
					else
					{
						result.Income = num;
					}
				}
				else if (text2 == "15")
				{
					decimal num2 = result.Income + result.Expenses;
					dataRow2[0] = ((num2 < 0m) ? ("(" + request.DisplayNumber(-num2) + ")") : request.DisplayNumber(num2));
					dataRow2[1] = ((num2 < 0m) ? "-" : "+");
					if (num2 < 0m)
					{
						result.RedRows.Add(j);
					}
				}
				else
				{
					dataRow2[0] = ((num < 0m) ? "-" : "+");
					dataRow2[1] = ((num < 0m) ? ("(" + request.DisplayNumber(-num) + ")") : request.DisplayNumber(num));
					if (num < 0m)
					{
						result.RedRows.Add(j);
					}
				}
			}
			
		}
}
internal sealed record ProfitSession(DataTable Accounts,string ExcludedSource,HashSet<long> Excluded,IReadOnlyList<FinancialLedgerValue> Ledger,IReadOnlyCollection<string> PresentNumbers,CancellationToken CancellationToken)
{
    internal DataTable GetTable(string sql)
    {
        CancellationToken.ThrowIfCancellationRequested();
        if(sql=="select accountslist from tblAccountsGroups where id=5") {var groups=new DataTable();groups.Columns.Add("accountslist");groups.Rows.Add(ExcludedSource);return groups;}
        if(sql=="select * from tblaccounts")return Accounts.Copy();
        if(sql.StartsWith("select DISTINCT accountnumber from view1",StringComparison.OrdinalIgnoreCase))
        {
            var rows=new DataTable();rows.Columns.Add("accountnumber");foreach(string number in PresentNumbers)rows.Rows.Add(number);return rows;
        }
        throw new InvalidOperationException("Unexpected source profit/loss hierarchy lookup.");
    }
    internal DataSet GetDataSet(string sql)
    {
        CancellationToken.ThrowIfCancellationRequested();var result=new DataSet();
        foreach(Match match in Regex.Matches(sql,@"where fathernumber=([0-9]+)",RegexOptions.IgnoreCase))
        {
            var children=Accounts.Clone();foreach(DataRow row in Accounts.Rows)if(ProfitLossReportsBackend.NumericKey(row["FatherNumber"])==ProfitLossReportsBackend.NumericKey(match.Groups[1].Value))children.ImportRow(row);result.Tables.Add(children);
        }
        return result;
    }
}
