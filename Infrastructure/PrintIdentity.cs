using System;
using System.Text.RegularExpressions;

namespace PetroX.Printing
{
    internal static class PrintIdentity
    {
        internal static string Upgrade(string key, string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return value;
            string compact = Regex.Replace(value.Trim(), @"[\sـ]+", "").ToLowerInvariant();
            switch (key)
            {
                case "ArabicName":
                    if (Regex.IsMatch(compact, @"^(هولوجرام|هولوغرام|هوهوجرام)(سوفت)?(للبرمجيات)?$") || compact == "خبراءسوفتللبرمجيات") return "خبراء سوفت";
                    break;
                case "EnglishName":
                    if (Regex.IsMatch(compact, @"^hologram(soft)?(forsoftware)?$") || compact == "expertssoftforsoftware") return "Experts Soft";
                    break;
                case "ArabicAddress":
                    if (compact == "اليمن-صنعاء") return "اليمن - صنعاء - شارع الخمسين";
                    break;
                case "EnglishAddress":
                    if (compact.Replace("’", "'").Replace("'", "") == "yemen-sanaa") return "Yemen - Sana'a - 50th Street";
                    break;
                case "Telephone":
                    if (Regex.IsMatch(compact, @"^(?:778555598|01/?675333)(?:-(?:778555598|01/?675333))?$") || compact == "775288883") return "967775288883 - 967773996167";
                    break;
            }
            return value;
        }
    }
}
