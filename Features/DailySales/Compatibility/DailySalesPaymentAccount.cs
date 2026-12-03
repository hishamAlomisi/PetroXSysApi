#nullable disable
// Compatible domain logic copied from PetroX frmDailySalse3 payment distribution.
using System;

namespace PetroX.Api.Features.DailySales.Compatibility
{
	public sealed class DailySalesPaymentAccount
	{
		public long Id { get; set; }

		public string Number { get; set; }

		public string Name { get; set; }

		public string ParentNumber { get; set; }

		public string AccountType { get; set; }

		public bool IsLeaf { get; set; }

		public string DisplayName => Name + " (" + Number + ")";

		public bool IsSubsidiary => string.Equals((AccountType ?? string.Empty).Trim(), "فرعي", StringComparison.Ordinal);

		public DailySalesPaymentAccount()
		{
			Number = string.Empty;
			Name = string.Empty;
			ParentNumber = string.Empty;
			AccountType = "فرعي";
			IsLeaf = true;
		}

		public DailySalesPaymentAccount(long id, string number, string name, string parentNumber, string accountType = "فرعي", bool isLeaf = true)
			: this()
		{
			Id = id;
			Number = (number ?? string.Empty).Trim();
			Name = (name ?? string.Empty).Trim();
			ParentNumber = (parentNumber ?? string.Empty).Trim();
			AccountType = (accountType ?? string.Empty).Trim();
			IsLeaf = isLeaf;
		}
	}
}

