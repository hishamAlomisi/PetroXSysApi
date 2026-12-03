#nullable disable
namespace PetroX.Api.Reports
{
	public class CurrencyInfo
	{
		public enum Currencies
		{
			Syria,
			UAE,
			SaudiArabia,
			Tunisia,
			Gold,
			USA,
			SaudiArabia2,
			USA2,
			yemen,
			Empty
		}

		public int CurrencyID { get; set; }

		public string CurrencyCode { get; set; }

		public bool IsCurrencyNameFeminine { get; set; }

		public string EnglishCurrencyName { get; set; }

		public string EnglishPluralCurrencyName { get; set; }

		public string Arabic1CurrencyName { get; set; }

		public string Arabic2CurrencyName { get; set; }

		public string Arabic310CurrencyName { get; set; }

		public string Arabic1199CurrencyName { get; set; }

		public byte PartPrecision { get; set; }

		public bool IsCurrencyPartNameFeminine { get; set; }

		public string EnglishCurrencyPartName { get; set; }

		public string EnglishPluralCurrencyPartName { get; set; }

		public string Arabic1CurrencyPartName { get; set; }

		public string Arabic2CurrencyPartName { get; set; }

		public string Arabic310CurrencyPartName { get; set; }

		public string Arabic1199CurrencyPartName { get; set; }

		public CurrencyInfo(Currencies currency)
		{
			switch (currency)
			{
			case Currencies.Syria:
				CurrencyID = 0;
				CurrencyCode = "SYP";
				IsCurrencyNameFeminine = true;
				EnglishCurrencyName = "Syrian Pound";
				EnglishPluralCurrencyName = "Syrian Pounds";
				EnglishCurrencyPartName = "Piaster";
				EnglishPluralCurrencyPartName = "Piasteres";
				Arabic1CurrencyName = "ليرة سورية";
				Arabic2CurrencyName = "ليرتان سوريتان";
				Arabic310CurrencyName = "ليرات سورية";
				Arabic1199CurrencyName = "ليرة سورية";
				Arabic1CurrencyPartName = "قرش";
				Arabic2CurrencyPartName = "قرشان";
				Arabic310CurrencyPartName = "قروش";
				Arabic1199CurrencyPartName = "قرشا\u064b";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = false;
				break;
			case Currencies.UAE:
				CurrencyID = 1;
				CurrencyCode = "AED";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "UAE Dirham";
				EnglishPluralCurrencyName = "UAE Dirhams";
				EnglishCurrencyPartName = "Fils";
				EnglishPluralCurrencyPartName = "Fils";
				Arabic1CurrencyName = "درهم إماراتي";
				Arabic2CurrencyName = "درهمان إماراتيان";
				Arabic310CurrencyName = "دراهم إماراتية";
				Arabic1199CurrencyName = "درهما\u064b إماراتيا\u064b";
				Arabic1CurrencyPartName = "فلس";
				Arabic2CurrencyPartName = "فلسان";
				Arabic310CurrencyPartName = "فلوس";
				Arabic1199CurrencyPartName = "فلسا\u064b";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = false;
				break;
			case Currencies.SaudiArabia:
				CurrencyID = 2;
				CurrencyCode = "SAR";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "Saudi Riyal";
				EnglishPluralCurrencyName = "Saudi Riyals";
				EnglishCurrencyPartName = "Halala";
				EnglishPluralCurrencyPartName = "Halalas";
				Arabic1CurrencyName = "ريال سعودي";
				Arabic2CurrencyName = "ريالان سعودي ";
				Arabic310CurrencyName = "ريالات سعودي ";
				Arabic1199CurrencyName = "ريالا\u064b سعودي ";
				Arabic1CurrencyPartName = "فلس";
				Arabic2CurrencyPartName = "فلسان";
				Arabic310CurrencyPartName = "فلس";
				Arabic1199CurrencyPartName = "فلس";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = true;
				break;
			case Currencies.Tunisia:
				CurrencyID = 3;
				CurrencyCode = "TND";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "Tunisian Dinar";
				EnglishPluralCurrencyName = "Tunisian Dinars";
				EnglishCurrencyPartName = "milim";
				EnglishPluralCurrencyPartName = "millimes";
				Arabic1CurrencyName = "درهم إماراتي";
				Arabic2CurrencyName = "درهمان إماراتيان";
				Arabic310CurrencyName = "دراهم إماراتية";
				Arabic1199CurrencyName = "درهما\u064b إماراتيا\u064b";
				Arabic1CurrencyPartName = "فلس";
				Arabic2CurrencyPartName = "فلسان";
				Arabic310CurrencyPartName = "فلوس";
				Arabic1199CurrencyPartName = "فلسا\u064b";
				PartPrecision = 3;
				IsCurrencyPartNameFeminine = false;
				break;
			case Currencies.Gold:
				CurrencyID = 4;
				CurrencyCode = "XAU";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "Gram";
				EnglishPluralCurrencyName = "Grams";
				EnglishCurrencyPartName = "Milligram";
				EnglishPluralCurrencyPartName = "Milligrams";
				Arabic1CurrencyName = "جرام";
				Arabic2CurrencyName = "جرامان";
				Arabic310CurrencyName = "جرامات";
				Arabic1199CurrencyName = "جراما\u064b";
				Arabic1CurrencyPartName = "ملجرام";
				Arabic2CurrencyPartName = "ملجرامان";
				Arabic310CurrencyPartName = "ملجرامات";
				Arabic1199CurrencyPartName = "ملجراما\u064b";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = false;
				break;
			case Currencies.USA:
				CurrencyID = 5;
				CurrencyCode = "usa";
				IsCurrencyNameFeminine = true;
				EnglishCurrencyName = "Amrecan";
				EnglishPluralCurrencyName = "Amrecan";
				EnglishCurrencyPartName = "Amrecan";
				EnglishPluralCurrencyPartName = "Amrecan";
				Arabic1CurrencyName = "دولار امريكي";
				Arabic2CurrencyName = "اثنان دولار امريكي";
				Arabic310CurrencyName = "دولارات امريكية";
				Arabic1199CurrencyName = "دولار امريكي";
				Arabic1CurrencyPartName = "سنت";
				Arabic2CurrencyPartName = "اثنان سنت";
				Arabic310CurrencyPartName = "سنتات";
				Arabic1199CurrencyPartName = "سنتا\u064f";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = false;
				break;
			case Currencies.SaudiArabia2:
				CurrencyID = 6;
				CurrencyCode = "SAR";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "Saudi Riyal";
				EnglishPluralCurrencyName = "Saudi Riyals";
				EnglishCurrencyPartName = "Halala";
				EnglishPluralCurrencyPartName = "Halalas";
				Arabic1CurrencyName = "فلس";
				Arabic2CurrencyName = "فلسان ";
				Arabic310CurrencyName = "فلسا\u064b ";
				Arabic1199CurrencyName = "فلسا\u064b ";
				Arabic1CurrencyPartName = "فلس";
				Arabic2CurrencyPartName = "فلسان";
				Arabic310CurrencyPartName = "فلس";
				Arabic1199CurrencyPartName = "فلس";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = true;
				break;
			case Currencies.USA2:
				CurrencyID = 7;
				CurrencyCode = "usa";
				IsCurrencyNameFeminine = true;
				EnglishCurrencyName = "Amrecan";
				EnglishPluralCurrencyName = "Amrecan";
				EnglishCurrencyPartName = "Amrecan";
				EnglishPluralCurrencyPartName = "Amrecan";
				Arabic1CurrencyName = "سنت";
				Arabic2CurrencyName = "اثنان سنت";
				Arabic310CurrencyName = "سنتات";
				Arabic1199CurrencyName = "سنتا\u064f";
				Arabic1CurrencyPartName = "سنت";
				Arabic2CurrencyPartName = "اثنان سنت";
				Arabic310CurrencyPartName = "سنتات";
				Arabic1199CurrencyPartName = "سنتا\u064f";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = false;
				break;
			case Currencies.yemen:
				CurrencyID = 8;
				CurrencyCode = "YR";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "yemeni Riyal";
				EnglishPluralCurrencyName = "yemeni Riyals";
				EnglishCurrencyPartName = "Fels";
				EnglishPluralCurrencyPartName = "Fels";
				Arabic1CurrencyName = "ريال يمني";
				Arabic2CurrencyName = "ريالان يمني ";
				Arabic310CurrencyName = "ريالات يمني ";
				Arabic1199CurrencyName = "ريالا\u064b يمني";
				Arabic1CurrencyPartName = "فلس";
				Arabic2CurrencyPartName = "فلسان";
				Arabic310CurrencyPartName = "فلس";
				Arabic1199CurrencyPartName = "فلس";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = true;
				break;
			case Currencies.Empty:
				CurrencyID = 9;
				CurrencyCode = "SAR";
				IsCurrencyNameFeminine = false;
				EnglishCurrencyName = "Saudi Riyal";
				EnglishPluralCurrencyName = "Saudi Riyals";
				EnglishCurrencyPartName = "Halala";
				EnglishPluralCurrencyPartName = "Halalas";
				Arabic1CurrencyName = " ريال";
				Arabic2CurrencyName = "ريالان ";
				Arabic310CurrencyName = "ريالات  ";
				Arabic1199CurrencyName = "ريالا\u064b ";
				Arabic1CurrencyPartName = "فلس";
				Arabic2CurrencyPartName = "فلسان";
				Arabic310CurrencyPartName = "فلس";
				Arabic1199CurrencyPartName = "فلس";
				PartPrecision = 2;
				IsCurrencyPartNameFeminine = true;
				break;
			}
		}
	}
}
