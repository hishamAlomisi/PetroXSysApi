#nullable disable
// Compatible domain logic copied from PetroX frmDailySalse3 payment distribution.
namespace PetroX.Api.Features.DailySales.Compatibility
{
	public sealed class DailySalesPaymentPosting
	{
		public long AccountId { get; set; }

		public decimal Amount { get; set; }

		public DailySalesPaymentKind? Kind { get; set; }

		public bool IsDifference { get; set; }

		public string Note { get; set; } = string.Empty;
	}
}

