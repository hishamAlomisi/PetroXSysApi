#nullable disable
// Compatible domain logic copied from PetroX frmDailySalse3 payment distribution.
namespace PetroX.Api.Features.DailySales.Compatibility
{
	public sealed class DailySalesPaymentLine
	{
		private decimal amount;

		public long AccountId { get; set; }

		public decimal Amount
		{
			get
			{
				return amount;
			}
			set
			{
				amount = DailySalesPaymentPlan.Round(value);
			}
		}

		public DailySalesPaymentKind Kind { get; set; }

		public string Note { get; set; } = string.Empty;

		public DailySalesPaymentLine()
		{
		}

		public DailySalesPaymentLine(long accountId, decimal amount, DailySalesPaymentKind kind, string note = null)
		{
			AccountId = accountId;
			Amount = amount;
			Kind = kind;
			Note = (note ?? string.Empty).Trim();
		}

		public DailySalesPaymentLine Clone()
		{
			return new DailySalesPaymentLine(AccountId, Amount, Kind, Note);
		}
	}
}

