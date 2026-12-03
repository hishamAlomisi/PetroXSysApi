#nullable disable
// Compatible domain logic copied from PetroX frmDailySalse3 payment distribution.
using System;
using System.Collections.Generic;
using System.Linq;

namespace PetroX.Api.Features.DailySales.Compatibility
{
	public sealed class DailySalesPaymentPlan
	{
		private decimal invoiceTotal;

		public decimal InvoiceTotal
		{
			get
			{
				return invoiceTotal;
			}
			set
			{
				invoiceTotal = Round(value);
			}
		}

		public List<DailySalesPaymentLine> Lines { get; private set; }

		public long? DifferenceAccountId { get; set; }

		public decimal CashTotal => Sum(DailySalesPaymentKind.Cash);

		public decimal BankTotal => Sum(DailySalesPaymentKind.Bank);

		public decimal CreditTotal => Sum(DailySalesPaymentKind.Credit);

		public decimal AllocatedTotal => Round(Lines.Where((DailySalesPaymentLine l) => l != null).Sum((DailySalesPaymentLine l) => l.Amount));

		public decimal Remaining => Round(InvoiceTotal - AllocatedTotal);

		public DailySalesPaymentPlan()
		{
			Lines = new List<DailySalesPaymentLine>();
		}

		public DailySalesPaymentPlan(decimal invoiceTotal)
			: this()
		{
			InvoiceTotal = invoiceTotal;
		}

		public static decimal Round(decimal value)
		{
			return Math.Round(value, 4, MidpointRounding.AwayFromZero);
		}

		public DailySalesPaymentPlan Clone()
		{
			DailySalesPaymentPlan dailySalesPaymentPlan = new DailySalesPaymentPlan(InvoiceTotal)
			{
				DifferenceAccountId = DifferenceAccountId
			};
			foreach (DailySalesPaymentLine line in Lines)
			{
				dailySalesPaymentPlan.Lines.Add(line?.Clone());
			}
			return dailySalesPaymentPlan;
		}

		public string Validate(IEnumerable<DailySalesPaymentAccount> accounts)
		{
			if (accounts == null)
			{
				return "دليل الحسابات غير متاح.";
			}
			List<DailySalesPaymentAccount> accounts2 = accounts.ToList();
			return Validate(DailySalesPaymentAccountCatalog.Filter(accounts2, DailySalesPaymentKind.Cash), DailySalesPaymentAccountCatalog.Filter(accounts2, DailySalesPaymentKind.Bank), DailySalesPaymentAccountCatalog.Filter(accounts2, DailySalesPaymentKind.Credit), DailySalesPaymentAccountCatalog.DifferenceAccounts(accounts2));
		}

		public string Validate(IEnumerable<DailySalesPaymentAccount> cash, IEnumerable<DailySalesPaymentAccount> bank, IEnumerable<DailySalesPaymentAccount> credit, IEnumerable<DailySalesPaymentAccount> difference)
		{
			string text = ValidateAmounts();
			if (text.Length != 0)
			{
				return text;
			}
			Dictionary<long, DailySalesPaymentAccount> dictionary = Index(cash);
			Dictionary<long, DailySalesPaymentAccount> dictionary2 = Index(bank);
			Dictionary<long, DailySalesPaymentAccount> dictionary3 = Index(credit);
			foreach (DailySalesPaymentLine line in Lines)
			{
				Dictionary<long, DailySalesPaymentAccount> dictionary4 = ((line.Kind == DailySalesPaymentKind.Cash) ? dictionary : ((line.Kind == DailySalesPaymentKind.Bank) ? dictionary2 : dictionary3));
				if (!dictionary4.TryGetValue(line.AccountId, out var value) || !DailySalesPaymentAccountCatalog.IsAllowed(value, line.Kind))
				{
					return "اختر حساب\u064bا فرعي\u064bا صالح\u064bا لكل مبلغ من التبويب المناسب.";
				}
			}
			if (Remaining != 0m)
			{
				if (!DifferenceAccountId.HasValue)
				{
					return "حدد حساب الزيادة أو العجز قبل الحفظ لأن المبلغ المتبقي ليس صفر\u064bا.";
				}
				if (!Index(difference).TryGetValue(DifferenceAccountId.Value, out var value2) || !DailySalesPaymentAccountCatalog.IsPostingAccount(value2))
				{
					return "اختر حساب\u064bا فرعي\u064bا صالح\u064bا للزيادة أو العجز.";
				}
			}
			return string.Empty;
		}

		public List<DailySalesPaymentLine> GetAggregatedLines()
		{
			EnsureValidAmounts();
			return (from l in Lines
				group l by new { l.Kind, l.AccountId, Note = (l.Note ?? string.Empty).Trim() } into g
				select new DailySalesPaymentLine(g.Key.AccountId, g.Sum((DailySalesPaymentLine l) => l.Amount), g.Key.Kind, g.Key.Note)).ToList();
		}

		public Dictionary<long, decimal> GetPaymentTotalsByAccount()
		{
			EnsureValidAmounts();
			return (from l in Lines
				group l by l.AccountId).ToDictionary((IGrouping<long, DailySalesPaymentLine> g) => g.Key, (IGrouping<long, DailySalesPaymentLine> g) => Round(g.Sum((DailySalesPaymentLine l) => l.Amount)));
		}

		public List<DailySalesPaymentPosting> GetAccountingPostings()
		{
			EnsureValidAmounts();
			List<DailySalesPaymentPosting> list = (from l in Lines
				select new DailySalesPaymentPosting
				{
					AccountId = l.AccountId,
					Amount = -l.Amount,
					Kind = l.Kind,
					IsDifference = false,
					Note = l.Note
				}).ToList();
			if (Remaining != 0m)
			{
				if (!DifferenceAccountId.HasValue || DifferenceAccountId.Value <= 0)
				{
					throw new InvalidOperationException("A nonzero remainder requires a difference account.");
				}
				list.Add(new DailySalesPaymentPosting
				{
					AccountId = DifferenceAccountId.Value,
					Amount = -Remaining,
					Kind = null,
					IsDifference = true
				});
			}
			return list;
		}

		private decimal Sum(DailySalesPaymentKind kind)
		{
			return Round(Lines.Where((DailySalesPaymentLine l) => l != null && l.Kind == kind).Sum((DailySalesPaymentLine l) => l.Amount));
		}

		private string ValidateAmounts()
		{
			if (InvoiceTotal < 0m)
			{
				return "إجمالي الفاتورة لا يمكن أن يكون سالب\u064bا.";
			}
			foreach (DailySalesPaymentLine line in Lines)
			{
				if (line == null || line.AccountId <= 0)
				{
					return "حدد حساب\u064bا لكل مبلغ مدخل.";
				}
				if (!Enum.IsDefined(typeof(DailySalesPaymentKind), line.Kind))
				{
					return "نوع توزيع المبلغ غير صالح.";
				}
				if (line.Amount <= 0m)
				{
					return "يجب أن يكون كل مبلغ مدخل أكبر من صفر.";
				}
			}
			return string.Empty;
		}

		private void EnsureValidAmounts()
		{
			string text = ValidateAmounts();
			if (text.Length != 0)
			{
				throw new InvalidOperationException(text);
			}
		}

		private static Dictionary<long, DailySalesPaymentAccount> Index(IEnumerable<DailySalesPaymentAccount> accounts)
		{
			return (from a in accounts ?? Enumerable.Empty<DailySalesPaymentAccount>()
				where a != null
				group a by a.Id).ToDictionary((IGrouping<long, DailySalesPaymentAccount> g) => g.Key, (IGrouping<long, DailySalesPaymentAccount> g) => g.First());
		}
	}
}

