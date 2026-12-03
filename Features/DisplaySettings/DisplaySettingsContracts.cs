using System.Text.Json;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.DisplaySettings;

public sealed record DisplaySettingsResult(JsonElement Preferences, long Revision, DateTime? UpdatedUtc,
    JsonElement? WebAppearance = null, long WebRevision = 0, DateTime? WebUpdatedUtc = null);
public sealed record SaveDisplaySettingsRequest(JsonElement Preferences, long? ExpectedRevision,
    JsonElement? WebAppearance = null, long? ExpectedWebRevision = null);

/// <summary>The wire format matches the .NET Framework DisplayPreferences public properties.</summary>
public static class DisplaySettingsContract
{
    public static readonly string[] Elements = ["Title", "Label", "TextBox", "ComboBox", "GridHeader", "GridCell", "DateTime", "MainMenu", "Button"];
    private static readonly string[] Spacing = ["MarginLeft", "MarginTop", "MarginRight", "MarginBottom", "PaddingLeft", "PaddingTop", "PaddingRight", "PaddingBottom"];
    private static readonly HashSet<string> RootProperties = ["ScreenBackArgb", "GridBackArgb", "FieldBorderArgb", "ButtonColorsConfigured", "ButtonFillAvailableSpace", "FieldLabelAlignment", .. Elements];
    private static readonly HashSet<string> StyleProperties = ["FontFamily", "FontSize", "FontStyle", "ForeArgb", "BackArgb", .. Spacing];

    public static JsonElement Defaults()
    {
        object Style(string family, float size, int fontStyle, int fore, int back, int margin = 0) => new
        {
            FontFamily = family, FontSize = size, FontStyle = fontStyle, ForeArgb = fore, BackArgb = back,
            MarginLeft = margin, MarginTop = margin, MarginRight = margin, MarginBottom = margin,
            PaddingLeft = 0, PaddingTop = 0, PaddingRight = 0, PaddingBottom = 0
        };
        return JsonSerializer.SerializeToElement(new
        {
            ScreenBackArgb = unchecked((int)0xFFF0F0F0), GridBackArgb = -1, FieldBorderArgb = unchecked((int)0xFFA2AFBA),
            ButtonColorsConfigured = false, ButtonFillAvailableSpace = true, FieldLabelAlignment = 0,
            Title = Style("Tahoma", 9, 0, unchecked((int)0xFF000000), 0x00FFFFFF),
            Label = Style("Segoe UI", 9, 0, unchecked((int)0xFF064C4E), unchecked((int)0xFFE6F1EF), 1),
            TextBox = Style("Segoe UI", 9, 0, unchecked((int)0xFF000000), -1, 1),
            ComboBox = Style("Segoe UI", 9, 0, unchecked((int)0xFF000000), -1, 1),
            GridHeader = Style("Segoe UI", 9.75f, 1, unchecked((int)0xFF000000), unchecked((int)0xFFF0F0F0)),
            GridCell = Style("Segoe UI", 9.75f, 0, unchecked((int)0xFF000000), -1),
            DateTime = Style("Segoe UI", 9, 0, unchecked((int)0xFF000000), -1, 1),
            MainMenu = Style("Tajawal", 10.5f, 1, -1, unchecked((int)0xFF051F49)),
            Button = Style("Segoe UI", 9, 0, unchecked((int)0xFF000000), unchecked((int)0xFFF0F0F0))
        });
    }

    public static string ValidateAndSerialize(JsonElement preferences)
    {
        const string field = "preferences";
        void Invalid(string message) => throw new ApiException(4000, message, field);
        int Integer(JsonElement obj, string property)
        {
            if (!obj.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var result))
                throw new ApiException(4000, "إعداد العرض غير صالح: " + property, field);
            return result;
        }
        void Color(JsonElement obj, string property, bool allowTransparent = false)
        {
            var alpha = (uint)Integer(obj, property) >> 24;
            if (alpha != 255 && !(allowTransparent && alpha == 0)) Invalid("اختر لوناً غير شفاف؛ يسمح بالخلفية الشفافة للعناوين وتسميات الحقول فقط.");
        }
        if (preferences.ValueKind != JsonValueKind.Object) Invalid("أدخل إعدادات عرض صحيحة.");
        if (preferences.GetRawText().Length > 65536) Invalid("إعدادات العرض أكبر من الحجم المسموح.");
        foreach (var property in preferences.EnumerateObject())
            if (!RootProperties.Contains(property.Name)) Invalid("إعداد عرض غير معروف: " + property.Name);
        Color(preferences, "ScreenBackArgb"); Color(preferences, "GridBackArgb"); Color(preferences, "FieldBorderArgb");
        if (!preferences.TryGetProperty("ButtonColorsConfigured", out var configured) || configured.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            Invalid("إعداد ألوان الأزرار غير صالح.");
        if (preferences.TryGetProperty("ButtonFillAvailableSpace", out var fill) && fill.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            Invalid("إعداد احتواء مساحة الأزرار غير صالح.");
        if (Integer(preferences, "FieldLabelAlignment") is < 0 or > 3) Invalid("اختر محاذاة صحيحة لتسميات الحقول.");
        foreach (var element in Elements)
        {
            if (!preferences.TryGetProperty(element, out var style) || style.ValueKind != JsonValueKind.Object) Invalid("إعداد عرض مفقود: " + element);
            foreach (var property in style.EnumerateObject())
                if (!StyleProperties.Contains(property.Name)) Invalid("إعداد خط غير معروف: " + property.Name);
            if (!style.TryGetProperty("FontFamily", out var family) || family.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(family.GetString()) || family.GetString()!.Length > 120 || family.GetString()!.Any(char.IsControl)) Invalid("اختر اسماً صحيحاً للخط.");
            if (!style.TryGetProperty("FontSize", out var size) || size.ValueKind != JsonValueKind.Number || !size.TryGetSingle(out var points) || !float.IsFinite(points) || points < 7 || points > 18) Invalid("اختر حجم خط من 7 إلى 18 نقطة.");
            if ((Integer(style, "FontStyle") & ~15) != 0) Invalid("نمط الخط غير صالح.");
            Color(style, "ForeArgb"); Color(style, "BackArgb", element is "Title" or "Label");
            foreach (var spacing in Spacing) if (Integer(style, spacing) is < 0 or > 64) Invalid("قيم الهوامش والمسافة الداخلية يجب أن تكون من 0 إلى 64.");
        }
        return preferences.GetRawText();
    }
}
