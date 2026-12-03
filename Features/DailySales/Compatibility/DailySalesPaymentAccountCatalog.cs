#nullable disable
// Compatible domain logic copied from PetroX frmDailySalse3 payment distribution.
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Linq;

namespace PetroX.Api.Features.DailySales.Compatibility
{
	public static class DailySalesPaymentAccountCatalog
	{
		public static List<DailySalesPaymentAccount> FromDataTable(DataTable table)
		{
			if (table == null)
			{
				throw new ArgumentNullException("table");
			}
			string[] array = new string[5] { "id", "accountNumber", "accountName", "fatherNumber", "accountType" };
			string[] array2 = array;
			foreach (string text in array2)
			{
				if (!table.Columns.Contains(text))
				{
					throw new ArgumentException("Missing account column: " + text, "table");
				}
			}
			List<DailySalesPaymentAccount> list = new List<DailySalesPaymentAccount>();
			foreach (DataRow row in table.Rows)
			{
				if (row.RowState != DataRowState.Deleted)
				{
					long id = Convert.ToInt64(row["id"], CultureInfo.InvariantCulture);
					list.Add(new DailySalesPaymentAccount(id, Text(row, "accountNumber"), Text(row, "accountName"), Text(row, "fatherNumber"), Text(row, "accountType")));
				}
			}
			HashSet<string> hashSet = new HashSet<string>(list.Select((DailySalesPaymentAccount a) => a.ParentNumber), StringComparer.Ordinal);
			foreach (DailySalesPaymentAccount item in list)
			{
				item.IsLeaf = !hashSet.Contains(item.Number);
			}
			return list;
		}

		public static List<DailySalesPaymentAccount> Filter(IEnumerable<DailySalesPaymentAccount> accounts, DailySalesPaymentKind kind)
		{
			if (accounts == null)
			{
				throw new ArgumentNullException("accounts");
			}
			return (from a in accounts
				where IsAllowed(a, kind)
				group a by a.Id into g
				select g.First()).OrderBy((DailySalesPaymentAccount a) => a.Number, StringComparer.Ordinal).ThenBy((DailySalesPaymentAccount a) => a.Name, StringComparer.CurrentCulture).ToList();
		}

		public static List<DailySalesPaymentAccount> DifferenceAccounts(IEnumerable<DailySalesPaymentAccount> accounts)
		{
			return Filter(accounts, DailySalesPaymentKind.Credit);
		}

		public static bool IsPostingAccount(DailySalesPaymentAccount account)
		{
			return account != null && account.Id > 0 && account.IsSubsidiary && account.IsLeaf && !string.IsNullOrWhiteSpace(account.Number) && account.Number != "0";
		}

		public static bool IsAllowed(DailySalesPaymentAccount account, DailySalesPaymentKind kind)
		{
			if (!IsPostingAccount(account))
			{
				return false;
			}
			string text = (account.ParentNumber ?? string.Empty).Trim();
			switch (kind)
			{
			case DailySalesPaymentKind.Cash:
				return text == "1211";
			case DailySalesPaymentKind.Bank:
				return text == "1212" || text == "1213";
			case DailySalesPaymentKind.Credit:
				return true;
			default:
				return false;
			}
		}

		private static string Text(DataRow row, string column)
		{
			return Convert.ToString(row[column], CultureInfo.InvariantCulture).Trim();
		}
	}
}

