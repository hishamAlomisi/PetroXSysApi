using System.Text.Json;
using System.Text.RegularExpressions;
using PetroX.Api.Infrastructure;

namespace PetroX.Api.Features.DisplaySettings;

/// <summary>Web appearance is independent of the Desktop/Flutter preference payload.</summary>
public static partial class WebDisplaySettingsContract
{
    public static readonly string[] Sections = ["input", "notes", "saveButton", "otherButton", "gridHeader", "gridRow", "screenTitle", "checkbox", "otherElements", "mainHeader"];
    private static readonly HashSet<string> StyleProperties = ["font", "background", "margin", "padding", "border", "radius", "height", "showIcon", "iconSize"];
    private static readonly HashSet<string> FieldProperties = [.. StyleProperties, "labelFont", "labelBackground"];
    private static readonly HashSet<string> NotesProperties = [.. FieldProperties, "labelAlignment"];
    private static readonly HashSet<string> FontProperties = ["family", "size", "color", "bold", "italic", "underline", "strike"];
    private static readonly HashSet<string> CheckboxProperties = ["font", "accent", "size", "margin", "padding"];
    private static readonly HashSet<string> Sides = ["top", "right", "bottom", "left"];
    private static readonly HashSet<string> BorderProperties = ["color", "style", "width"];
    private static readonly HashSet<string> BorderStyles = ["solid", "dashed", "dotted", "double", "none"];

    public static JsonElement Defaults()
    {
        using var stream = typeof(WebDisplaySettingsContract).Assembly.GetManifestResourceStream("PetroX.Api.WebAppearanceDefaults.json")
            ?? throw new InvalidOperationException("Web appearance defaults are missing.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    public static string ValidateAndSerialize(JsonElement appearance)
    {
        const string root = "webAppearance";
        void Invalid(string path, string message) => throw new ApiException(4000, message, path);
        void Object(JsonElement value, string path, HashSet<string> properties)
        {
            if (value.ValueKind != JsonValueKind.Object) Invalid(path, "أدخل إعدادات عرض ويب صحيحة.");
            foreach (var property in value.EnumerateObject())
                if (!properties.Contains(property.Name)) Invalid(path + "." + property.Name, "إعداد عرض ويب غير معروف.");
        }
        JsonElement Required(JsonElement value, string name, string path)
        {
            if (!value.TryGetProperty(name, out var found)) throw new ApiException(4000, "إعداد عرض ويب مفقود: " + name, path + "." + name);
            return found;
        }
        decimal Number(JsonElement value, string path, decimal min, decimal max)
        {
            if (value.ValueKind != JsonValueKind.Number || !value.TryGetDecimal(out var n) || n < min || n > max)
                throw new ApiException(4000, $"اختر قيمة من {min} إلى {max}.", path);
            return n;
        }
        string Text(JsonElement value, string path)
        {
            if (value.ValueKind != JsonValueKind.String) throw new ApiException(4000, "أدخل قيمة نصية صحيحة.", path);
            return value.GetString()!;
        }
        void Color(JsonElement value, string path)
        {
            if (!HexColor().IsMatch(Text(value, path))) Invalid(path, "اختر لوناً صحيحاً بصيغة #RRGGBB.");
        }
        void Boolean(JsonElement value, string path)
        {
            if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False)) Invalid(path, "اختر قيمة صحيحة للخيار.");
        }
        void Font(JsonElement value, string path)
        {
            Object(value, path, FontProperties);
            var family = Text(Required(value, "family", path), path + ".family");
            if (family.Length is < 1 or > 80 || !FontFamily().IsMatch(family) || string.IsNullOrWhiteSpace(family)) Invalid(path + ".family", "اختر اسماً صحيحاً للخط.");
            Number(Required(value, "size", path), path + ".size", 7, 72);
            Color(Required(value, "color", path), path + ".color");
            foreach (var b in new[] { "bold", "italic", "underline" }) Boolean(Required(value, b, path), path + "." + b);
            // Existing stored web preferences predate strike-through; keep them valid.
            if (value.TryGetProperty("strike", out var strike)) Boolean(strike, path + ".strike");
        }
        void Spacing(JsonElement value, string path)
        {
            Object(value, path, Sides);
            foreach (var side in Sides) Number(Required(value, side, path), path + "." + side, 0, 64);
        }
        if (appearance.ValueKind != JsonValueKind.Object) Invalid(root, "أدخل إعدادات عرض ويب صحيحة.");
        if (appearance.GetRawText().Length > 32768) Invalid(root, "إعدادات عرض الويب أكبر من الحجم المسموح.");
        Object(appearance, root, new HashSet<string>(Sections));
        foreach (var section in Sections)
        {
            var path = root + "." + section;
            // Older saved settings gain this section in the browser on their next save.
            if ((section is "otherElements" or "mainHeader") && !appearance.TryGetProperty(section, out _)) continue;
            if (section == "checkbox")
            {
                // Stored seven-section appearances remain valid until the next web save.
                if (!appearance.TryGetProperty(section, out var checkbox)) continue;
                Object(checkbox, path, CheckboxProperties);
                Font(Required(checkbox, "font", path), path + ".font");
                Color(Required(checkbox, "accent", path), path + ".accent");
                Number(Required(checkbox, "size", path), path + ".size", 12, 48);
                Spacing(Required(checkbox, "padding", path), path + ".padding");
                Spacing(Required(checkbox, "margin", path), path + ".margin");
                continue;
            }
            var style = Required(appearance, section, root);
            Object(style, path, section == "notes" ? NotesProperties : section == "input" ? FieldProperties : StyleProperties);
            Font(Required(style, "font", path), path + ".font");
            Color(Required(style, "background", path), path + ".background");
            Boolean(Required(style, "showIcon", path), path + ".showIcon");
            // Earlier saved appearances have no icon size and remain valid unchanged.
            if (style.TryGetProperty("iconSize", out var iconSize)) Number(iconSize, path + ".iconSize", 8, 96);
            Spacing(Required(style, "padding", path), path + ".padding");
            Spacing(Required(style, "margin", path), path + ".margin");
            Number(Required(style, "radius", path), path + ".radius", 0, 40);
            Number(Required(style, "height", path), path + ".height", 24, 400);
            var border = Required(style, "border", path);
            Object(border, path + ".border", BorderProperties);
            Color(Required(border, "color", path + ".border"), path + ".border.color");
            Number(Required(border, "width", path + ".border"), path + ".border.width", 0, 6);
            if (!BorderStyles.Contains(Text(Required(border, "style", path + ".border"), path + ".border.style"))) Invalid(path + ".border.style", "اختر نمطاً صحيحاً لحدود الجدول أو العنصر.");
            if (section is "input" or "notes")
            {
                Font(Required(style, "labelFont", path), path + ".labelFont");
                Color(Required(style, "labelBackground", path), path + ".labelBackground");
            }
            if (section == "notes" && Text(Required(style, "labelAlignment", path), path + ".labelAlignment") is not ("top" or "center" or "bottom")) Invalid(path + ".labelAlignment", "اختر محاذاة أعلى أو وسط أو أسفل لعنوان الملاحظات.");
        }
        return appearance.GetRawText();
    }

    [GeneratedRegex("^#[0-9a-fA-F]{6}$", RegexOptions.CultureInvariant)] private static partial Regex HexColor();
    [GeneratedRegex("^[\\p{L}\\p{N} ._-]+$", RegexOptions.CultureInvariant)] private static partial Regex FontFamily();
}
