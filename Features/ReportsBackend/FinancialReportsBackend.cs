using System.Data;
using System.Globalization;
using System.Text.RegularExpressions;

namespace PetroX.Api.Features.ReportsBackend;

// Preserves the original financial-position hierarchy and reference markers.
internal static class FinancialReportsBackend
{
internal static DataTable BuildReport(FinancialSession session, string level, string dateFilter)
		{
			Dictionary<string, DataTable> cache = new Dictionary<string, DataTable>(StringComparer.Ordinal);
			DataTable dataTable = ReadTable(session, cache, "select accountslist from tblAccountsGroups where id=5");
			string excludedAccounts = "0";
			if (dataTable.Rows.Count > 0 && dataTable.Rows[0][0].ToString() != "" && dataTable.Rows[0][0].ToString() != " ")
			{
				excludedAccounts = dataTable.Rows[0][0].ToString()!;
			}
			string text = "";
			string text2 = "";
			int num = 0;
			DataTable dataTable2 = new DataTable();
			dataTable2.Columns.Add("كلي");
			dataTable2.Columns.Add("جزئي");
			dataTable2.Columns.Add("اسم الحساب");
			dataTable2.Columns.Add("رقم الحساب");
			dataTable2.Columns.Add(" المستوى");
			text = "";
			DataTable dataTable3 = new DataTable();
			DataTable dataTable4 = new DataTable();
			DataTable dataTable5 = new DataTable();
			DataTable dataTable6 = new DataTable();
			new DataTable();
			DataTable dataTable7 = new DataTable();
			DataTable dataTable8 = new DataTable();
			text2 = "SELECT accountname,accountnumber from tblaccounts where tblaccounts.fathernumber=0 ";
			dataTable8 = ReadTable(session, cache, text2);
			if (dataTable8.Rows.Count > 0)
			{
				for (int i = 0; i < dataTable8.Rows.Count; i++)
				{
					num = Convert.ToInt32(dataTable8.Rows[i]["accountnumber"].ToString());
					dataTable4 = SearchAccounts(session, cache, excludedAccounts, dataTable8.Rows[i]["accountname"].ToString()!);
					if (dataTable4.Rows.Count <= 0)
					{
						continue;
					}
					dataTable2.Rows.Add();
					dataTable2.Rows[dataTable2.Rows.Count - 1][2] = dataTable4.Rows[0]["accountname"].ToString();
					dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable4.Rows[0]["accountnumber"].ToString();
					dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "1";
					dataTable3 = ReadTable(session, cache, "select * from tblaccounts where fathernumber=" + dataTable4.Rows[0]["accountnumber"]);
					if (dataTable3.Rows.Count > 0)
					{
						switch (level)
						{
						default:
							if (!(level == "5th"))
							{
								break;
							}
							goto case "AllLevels";
						case "AllLevels":
						case "2nd":
						case "3rd":
						case "4th":
						{
							for (int j = 0; j < dataTable3.Rows.Count; j++)
							{
								dataTable2.Rows.Add();
								dataTable2.Rows[dataTable2.Rows.Count - 1][2] = dataTable3.Rows[j]["accountname"].ToString();
								dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable3.Rows[j]["accountnumber"].ToString();
								text = "accountnumber in(" + dataTable3.Rows[0]["accountnumber"].ToString();
								dataTable5 = ReadTable(session, cache, "select * from tblaccounts where fathernumber=" + dataTable3.Rows[j]["accountnumber"]);
								if (dataTable5.Rows.Count > 0)
								{
									switch (level)
									{
									default:
										if (!(level == "5th"))
										{
											break;
										}
										goto case "AllLevels";
									case "AllLevels":
									case "3rd":
									case "4th":
									{
										dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "2";
										for (int k = 0; k < dataTable5.Rows.Count; k++)
										{
											dataTable2.Rows.Add();
											dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "------ " + dataTable5.Rows[k]["accountname"].ToString();
											dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable5.Rows[k]["accountnumber"].ToString();
											text = text + "," + dataTable5.Rows[k]["accountnumber"].ToString();
											dataTable6 = ReadTable(session, cache, "select * from tblaccounts where fathernumber=" + dataTable5.Rows[k]["accountnumber"]);
											if (dataTable6.Rows.Count > 0)
											{
												if (level == "AllLevels" || level == "4th" || level == "5th")
												{
													dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "3";
													for (int l = 0; l < dataTable6.Rows.Count; l++)
													{
														dataTable2.Rows.Add();
														dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "-------------------" + dataTable6.Rows[l]["accountname"].ToString();
														dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable6.Rows[l]["accountnumber"].ToString();
														text = text + "," + dataTable6.Rows[l]["accountnumber"].ToString();
														dataTable7 = ReadTable(session, cache, "select * from tblaccounts where fathernumber=" + dataTable6.Rows[l]["accountnumber"]);
														if (dataTable7.Rows.Count > 0)
														{
															if (level == "AllLevels" || level == "5th")
															{
																dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "5";
																for (int m = 0; m < dataTable7.Rows.Count; m++)
																{
																	dataTable2.Rows.Add();
																	dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "---------------------------" + dataTable7.Rows[m]["accountname"].ToString();
																	dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable7.Rows[m]["accountnumber"].ToString();
																	dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "4";
																	text = text + "," + dataTable7.Rows[m]["accountnumber"].ToString();
																}
															}
															dataTable2.Rows.Add();
															dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "-------------------إجمالي " + dataTable6.Rows[l]["accountname"].ToString();
															dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable6.Rows[l]["accountnumber"].ToString();
															dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "55";
														}
														else
														{
															dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "66";
														}
													}
												}
												dataTable2.Rows.Add();
												dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "------  إجمالــي " + dataTable5.Rows[k]["accountname"].ToString();
												dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable5.Rows[k]["accountnumber"].ToString();
												dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "11";
											}
											else
											{
												dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "66";
											}
										}
										break;
									}
									}
									dataTable2.Rows.Add();
									dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "<< إجمالــي " + dataTable3.Rows[j]["accountname"].ToString() + ">>";
									dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable3.Rows[j]["accountnumber"].ToString();
									dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "22";
								}
								else
								{
									dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "66";
								}
								text += ") and";
							}
							break;
						}
						}
					}
					else
					{
						text = "";
					}
					dataTable2.Rows.Add();
					dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "اجمــــالي " + dataTable8.Rows[i]["accountname"].ToString();
					dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable8.Rows[i]["accountnumber"].ToString();
					dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "12";
					dataTable4.Clear();
					dataTable3.Clear();
					dataTable5.Clear();
					dataTable6.Clear();
				}
				dataTable2.Rows.Add();
				dataTable2.Rows[dataTable2.Rows.Count - 1][2] = "الاجـــمالي ";
				dataTable2.Rows[dataTable2.Rows.Count - 1][3] = dataTable8.Rows[0]["accountnumber"].ToString();
				dataTable2.Rows[dataTable2.Rows.Count - 1][4] = "15";
				ApplyValues(session, dataTable2, dateFilter);
				return dataTable2;
			}
			return dataTable2;
		}

    private static DataTable ReadTable(FinancialSession session, Dictionary<string, DataTable> cache, string sql)
    {
        session.CancellationToken.ThrowIfCancellationRequested();
        if(sql=="select accountslist from tblAccountsGroups where id=5")
        {
            var groups=new DataTable();groups.Columns.Add("accountslist");groups.Rows.Add(session.ExcludedSource);return groups;
        }
        var result=session.Accounts.Clone();
        string? father=sql.Contains("tblaccounts.fathernumber=0",StringComparison.OrdinalIgnoreCase)?"0":
            Regex.Match(sql,@"where fathernumber=([0-9]+)",RegexOptions.IgnoreCase) is {Success:true} m?m.Groups[1].Value:null;
        if(father is null)throw new InvalidOperationException("Unexpected source financial hierarchy lookup.");
        foreach(DataRow row in session.Accounts.Rows)if(Convert.ToString(row["fathernumber"],CultureInfo.InvariantCulture)==father)result.ImportRow(row);
        return result;
    }
    private static DataTable SearchAccounts(FinancialSession session,Dictionary<string,DataTable> cache,string excludedAccounts,string accountName)
    {
        var result=session.Accounts.Clone();
        foreach(DataRow row in session.Accounts.Rows)
            if(Convert.ToString(row["accountname"])!.Contains(accountName,StringComparison.OrdinalIgnoreCase)&&!session.Excluded.Contains(Convert.ToInt64(row["id"])))result.ImportRow(row);
        return result;
    }
    private static void ApplyValues(FinancialSession session,DataTable output,string dateFilter)
    {
        foreach(DataRow row in output.Rows)
        {
            session.CancellationToken.ThrowIfCancellationRequested();
            string marker=Convert.ToString(row[4])!,number=Convert.ToString(row[3])!;
            decimal amount=session.Ledger.Where(v=>marker switch
            {
                "11" or "12" or "22"=>v.Number.StartsWith(number,StringComparison.Ordinal),
                "15"=>true,"55"=>v.Father==number,_=>v.Number==number
            }).Sum(v=>v.Amount);
            if(amount>0)row[marker is "12" or "15" or "22" or "11" or "55"?0:1]=session.DisplayNumber(amount);
            else if(amount<0)row[marker is "12" or "15" or "22"?0:1]="("+session.DisplayNumber(-amount)+")";
            else{row[0]="";row[1]="";}
        }
    }
}
internal sealed record FinancialLedgerValue(string Number,string Father,decimal Amount);
internal sealed record FinancialSession(DataTable Accounts,string ExcludedSource,HashSet<long> Excluded,IReadOnlyList<FinancialLedgerValue> Ledger,CancellationToken CancellationToken, Func<decimal,string> DisplayNumber);
