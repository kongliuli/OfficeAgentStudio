using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Studio.Host.Adapters.Ppt;

public sealed class PptStyleResolver
{
    public readonly record struct ResolvedPlaceholderStyle(
        A.Transform2D? Transform,
        double? FontSizePt,
        bool? Bold,
        string? TextColorHex,
        string? Align);

    private readonly Dictionary<string, string> _colorScheme = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, string> _colorMap = new(StringComparer.OrdinalIgnoreCase);
    private readonly string? _majorFont;
    private readonly string? _minorFont;
    private readonly string? _themeName;

    private PptStyleResolver(
        Dictionary<string, string> colorScheme,
        Dictionary<string, string> colorMap,
        string? majorFont,
        string? minorFont,
        string? themeName = null)
    {
        _colorScheme = colorScheme;
        _colorMap = colorMap;
        _majorFont = majorFont;
        _minorFont = minorFont;
        _themeName = themeName;
    }

    public static PptStyleResolver FromPresentation(PresentationPart? presPart, SlidePart? slidePart = null)
    {
        var masterPart = slidePart?.SlideLayoutPart?.SlideMasterPart
            ?? presPart?.SlideMasterParts.FirstOrDefault();
        var themePart = masterPart?.ThemePart ?? presPart?.ThemePart;
        var colorScheme = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? majorFont = null;
        string? minorFont = null;
        var themeName = NullIfEmpty(themePart?.Theme?.Name?.Value)
            ?? NullIfEmpty(themePart?.Theme?.ThemeElements?.ColorScheme?.Name?.Value);

        var elements = themePart?.Theme?.ThemeElements;
        if (elements?.ColorScheme is { } cs)
        {
            TryAddSchemeColor(colorScheme, "dk1", cs.Dark1Color);
            TryAddSchemeColor(colorScheme, "lt1", cs.Light1Color);
            TryAddSchemeColor(colorScheme, "dk2", cs.Dark2Color);
            TryAddSchemeColor(colorScheme, "lt2", cs.Light2Color);
            TryAddSchemeColor(colorScheme, "accent1", cs.Accent1Color);
            TryAddSchemeColor(colorScheme, "accent2", cs.Accent2Color);
            TryAddSchemeColor(colorScheme, "accent3", cs.Accent3Color);
            TryAddSchemeColor(colorScheme, "accent4", cs.Accent4Color);
            TryAddSchemeColor(colorScheme, "accent5", cs.Accent5Color);
            TryAddSchemeColor(colorScheme, "accent6", cs.Accent6Color);
            TryAddSchemeColor(colorScheme, "hlink", cs.Hyperlink);
            TryAddSchemeColor(colorScheme, "folHlink", cs.FollowedHyperlinkColor);
        }

        if (elements?.FontScheme is { } fs)
        {
            majorFont = NullIfEmpty(fs.MajorFont?.EastAsianFont?.Typeface?.Value)
                ?? NullIfEmpty(fs.MajorFont?.LatinFont?.Typeface?.Value);
            minorFont = NullIfEmpty(fs.MinorFont?.EastAsianFont?.Typeface?.Value)
                ?? NullIfEmpty(fs.MinorFont?.LatinFont?.Typeface?.Value);
        }

        var colorMap = BuildDefaultColorMap();
        if (masterPart?.SlideMaster?.ColorMap is { } masterMap)
        {
            ApplyColorMap(colorMap, masterMap);
        }

        // Slide/Layout ColorMapOverride can remap bg1/tx1/etc.
        var ovr = slidePart?.Slide?.ColorMapOverride?.GetFirstChild<A.OverrideColorMapping>()
            ?? slidePart?.SlideLayoutPart?.SlideLayout?.ColorMapOverride?.GetFirstChild<A.OverrideColorMapping>();
        if (ovr is not null)
        {
            ApplyOverrideColorMap(colorMap, ovr);
        }

        return new PptStyleResolver(colorScheme, colorMap, majorFont, minorFont, themeName);
    }

    public PptThemeInfo ToThemeInfo() =>
        new(
            new Dictionary<string, string>(_colorScheme, StringComparer.OrdinalIgnoreCase),
            _majorFont,
            _minorFont,
            _themeName);

    public string? ResolveColor(OpenXmlElement? container)
    {
        if (container is null) return null;

        var solid = container as A.SolidFill ?? container.GetFirstChild<A.SolidFill>();
        if (solid is null) return null;

        return ResolveColorFromSolidFill(solid);
    }

    public string? ResolveColorFromSolidFill(A.SolidFill? solid)
    {
        if (solid is null) return null;

        if (solid.RgbColorModelHex is { } rgb && !string.IsNullOrWhiteSpace(rgb.Val?.Value))
        {
            return ApplyColorTransforms(NormalizeHex(rgb.Val!.Value!), rgb);
        }

        if (solid.SchemeColor is { } sc && sc.Val is not null)
        {
            var key = MapSchemeColorToken(sc.Val.Value);
            if (key is not null && TryLookupSchemeHex(key, out var baseHex))
            {
                return ApplyColorTransforms(baseHex, sc);
            }
        }

        if (solid.SystemColor is { } sys && !string.IsNullOrWhiteSpace(sys.LastColor?.Value))
        {
            return ApplyColorTransforms(NormalizeHex(sys.LastColor!.Value!), sys);
        }

        return null;
    }

    public string? ResolveColorFromSchemeToken(string? schemeKey)
    {
        if (string.IsNullOrWhiteSpace(schemeKey)) return null;
        return TryLookupSchemeHex(schemeKey, out var hex) ? hex : null;
    }

    public ResolvedPlaceholderStyle ResolvePlaceholder(SlidePart slidePart, P.Shape shape)
    {
        var ph = shape.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
            .GetFirstChild<P.PlaceholderShape>();
        if (ph is null)
        {
            return default;
        }

        A.Transform2D? transform = null;
        double? fontSizePt = null;
        bool? bold = null;
        string? textColorHex = null;
        string? align = null;

        // 1. Check SlideLayoutPart matching placeholder
        var layoutShapes = slidePart.SlideLayoutPart?.SlideLayout?.CommonSlideData?.ShapeTree?
            .Elements<P.Shape>();
        var layoutPh = FindMatchingPlaceholder(layoutShapes, ph);
        if (layoutPh is not null)
        {
            transform ??= layoutPh.ShapeProperties?.Transform2D;
            MergeTextStyle(layoutPh.TextBody, ref fontSizePt, ref bold, ref textColorHex, ref align);
        }

        // 2. Check SlideMasterPart matching placeholder
        var masterPart = slidePart.SlideLayoutPart?.SlideMasterPart;
        var masterShapes = masterPart?.SlideMaster?.CommonSlideData?.ShapeTree?
            .Elements<P.Shape>();
        var masterPh = FindMatchingPlaceholder(masterShapes, ph);
        if (masterPh is not null)
        {
            transform ??= masterPh.ShapeProperties?.Transform2D;
            MergeTextStyle(masterPh.TextBody, ref fontSizePt, ref bold, ref textColorHex, ref align);
        }

        // 3. Fallback to SlideMaster TextStyles (titleStyle / bodyStyle / otherStyle)
        var textStyles = masterPart?.SlideMaster?.TextStyles;
        if (textStyles is not null && (fontSizePt is null || bold is null || textColorHex is null || align is null))
        {
            var phType = ph.Type?.Value;
            var isTitle = phType == P.PlaceholderValues.Title || phType == P.PlaceholderValues.CenteredTitle;
            var isBody = phType == P.PlaceholderValues.Body || phType == P.PlaceholderValues.SubTitle || phType == P.PlaceholderValues.Object;
            OpenXmlElement? listStyle = isTitle
                ? textStyles.TitleStyle
                : isBody ? textStyles.BodyStyle : textStyles.OtherStyle;

            var lvl1 = listStyle?.GetFirstChild<A.Level1ParagraphProperties>();
            if (lvl1 is not null)
            {
                align ??= MapAlignment(lvl1.Alignment?.Value);
                if (lvl1.GetFirstChild<A.DefaultRunProperties>() is { } defRPr)
                {
                    if (fontSizePt is null && defRPr.FontSize?.Value is int fs && fs > 0)
                    {
                        fontSizePt = Math.Round(fs / 100.0, 1);
                    }
                    bold ??= defRPr.Bold?.Value;
                    textColorHex ??= ResolveColor(defRPr);
                }
            }
        }

        return new ResolvedPlaceholderStyle(transform, fontSizePt, bold, textColorHex, align);
    }

    private void MergeTextStyle(
        P.TextBody? tb,
        ref double? fontSizePt,
        ref bool? bold,
        ref string? textColorHex,
        ref string? align)
    {
        if (tb is null) return;

        var firstPara = tb.Elements<A.Paragraph>().FirstOrDefault();
        align ??= MapAlignment(firstPara?.ParagraphProperties?.Alignment?.Value);

        A.TextCharacterPropertiesType? rPr = firstPara?.Descendants<A.RunProperties>().FirstOrDefault()
            ?? (A.TextCharacterPropertiesType?)firstPara?.ParagraphProperties?.GetFirstChild<A.DefaultRunProperties>()
            ?? tb.ListStyle?.GetFirstChild<A.Level1ParagraphProperties>()?.GetFirstChild<A.DefaultRunProperties>();

        if (rPr is not null)
        {
            if (fontSizePt is null && rPr.FontSize?.Value is int fs && fs > 0)
            {
                fontSizePt = Math.Round(fs / 100.0, 1);
            }
            bold ??= rPr.Bold?.Value;
            textColorHex ??= ResolveColor(rPr);
        }
    }

    public static string? MapAlignment(A.TextAlignmentTypeValues? value)
    {
        if (value == A.TextAlignmentTypeValues.Center) return "center";
        if (value == A.TextAlignmentTypeValues.Right) return "right";
        if (value == A.TextAlignmentTypeValues.Justified) return "justify";
        return null;
    }

    public static string NormalizeHex(string raw)
    {
        var trimmed = raw.Trim().TrimStart('#').ToUpperInvariant();
        if (trimmed.Length == 3)
        {
            return $"#{trimmed[0]}{trimmed[0]}{trimmed[1]}{trimmed[1]}{trimmed[2]}{trimmed[2]}";
        }
        return trimmed.Length == 6 ? $"#{trimmed}" : $"#{trimmed}";
    }

    public static string StripHash(string? hex) =>
        string.IsNullOrWhiteSpace(hex) ? string.Empty : hex.Trim().TrimStart('#').ToUpperInvariant();

    public static string ApplyLumTransforms(string baseHex, int? lumModPercent1000, int? lumOffPercent1000, int? tintPercent1000 = null, int? shadePercent1000 = null)
    {
        var clean = StripHash(baseHex);
        if (clean.Length != 6 ||
            !byte.TryParse(clean[0..2], System.Globalization.NumberStyles.HexNumber, null, out var rByte) ||
            !byte.TryParse(clean[2..4], System.Globalization.NumberStyles.HexNumber, null, out var gByte) ||
            !byte.TryParse(clean[4..6], System.Globalization.NumberStyles.HexNumber, null, out var bByte))
        {
            return NormalizeHex(baseHex);
        }

        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        if (tintPercent1000.HasValue)
        {
            var t = Math.Clamp(tintPercent1000.Value / 100_000.0, 0.0, 1.0);
            r = 1.0 - (1.0 - r) * t;
            g = 1.0 - (1.0 - g) * t;
            b = 1.0 - (1.0 - b) * t;
        }

        if (shadePercent1000.HasValue)
        {
            var s = Math.Clamp(shadePercent1000.Value / 100_000.0, 0.0, 1.0);
            r *= s;
            g *= s;
            b *= s;
        }

        if (lumModPercent1000.HasValue || lumOffPercent1000.HasValue)
        {
            var (h, s, l) = RgbToHsl(r, g, b);
            if (lumModPercent1000.HasValue)
            {
                l *= lumModPercent1000.Value / 100_000.0;
            }
            if (lumOffPercent1000.HasValue)
            {
                l += lumOffPercent1000.Value / 100_000.0;
            }
            l = Math.Clamp(l, 0.0, 1.0);
            (r, g, b) = HslToRgb(h, s, l);
        }

        var nr = (int)Math.Round(Math.Clamp(r, 0.0, 1.0) * 255.0);
        var ng = (int)Math.Round(Math.Clamp(g, 0.0, 1.0) * 255.0);
        var nb = (int)Math.Round(Math.Clamp(b, 0.0, 1.0) * 255.0);
        return $"#{nr:X2}{ng:X2}{nb:X2}";
    }

    private static string ApplyColorTransforms(string baseHex, OpenXmlElement colorElement)
    {
        int? lumMod = colorElement.GetFirstChild<A.LuminanceModulation>()?.Val?.Value;
        int? lumOff = colorElement.GetFirstChild<A.LuminanceOffset>()?.Val?.Value;
        int? tint = colorElement.GetFirstChild<A.Tint>()?.Val?.Value;
        int? shade = colorElement.GetFirstChild<A.Shade>()?.Val?.Value;

        if (lumMod is null && lumOff is null && tint is null && shade is null)
        {
            return NormalizeHex(baseHex);
        }

        return ApplyLumTransforms(baseHex, lumMod, lumOff, tint, shade);
    }

    private bool TryLookupSchemeHex(string token, out string hex)
    {
        var mapped = _colorMap.TryGetValue(token, out var target) ? target : token;
        if (_colorScheme.TryGetValue(mapped, out var found))
        {
            hex = found;
            return true;
        }
        if (_colorScheme.TryGetValue(token, out found))
        {
            hex = found;
            return true;
        }
        hex = string.Empty;
        return false;
    }

    private static string? MapSchemeColorToken(A.SchemeColorValues val)
    {
        if (val == A.SchemeColorValues.Dark1) return "dk1";
        if (val == A.SchemeColorValues.Light1) return "lt1";
        if (val == A.SchemeColorValues.Dark2) return "dk2";
        if (val == A.SchemeColorValues.Light2) return "lt2";
        if (val == A.SchemeColorValues.Accent1) return "accent1";
        if (val == A.SchemeColorValues.Accent2) return "accent2";
        if (val == A.SchemeColorValues.Accent3) return "accent3";
        if (val == A.SchemeColorValues.Accent4) return "accent4";
        if (val == A.SchemeColorValues.Accent5) return "accent5";
        if (val == A.SchemeColorValues.Accent6) return "accent6";
        if (val == A.SchemeColorValues.Hyperlink) return "hlink";
        if (val == A.SchemeColorValues.FollowedHyperlink) return "folHlink";
        if (val == A.SchemeColorValues.Background1) return "bg1";
        if (val == A.SchemeColorValues.Text1) return "tx1";
        if (val == A.SchemeColorValues.Background2) return "bg2";
        if (val == A.SchemeColorValues.Text2) return "tx2";
        return null;
    }

    private static string? MapSchemeIndex(A.ColorSchemeIndexValues? idx)
    {
        if (idx is null) return null;
        var v = idx.Value;
        if (v == A.ColorSchemeIndexValues.Dark1) return "dk1";
        if (v == A.ColorSchemeIndexValues.Light1) return "lt1";
        if (v == A.ColorSchemeIndexValues.Dark2) return "dk2";
        if (v == A.ColorSchemeIndexValues.Light2) return "lt2";
        if (v == A.ColorSchemeIndexValues.Accent1) return "accent1";
        if (v == A.ColorSchemeIndexValues.Accent2) return "accent2";
        if (v == A.ColorSchemeIndexValues.Accent3) return "accent3";
        if (v == A.ColorSchemeIndexValues.Accent4) return "accent4";
        if (v == A.ColorSchemeIndexValues.Accent5) return "accent5";
        if (v == A.ColorSchemeIndexValues.Accent6) return "accent6";
        if (v == A.ColorSchemeIndexValues.Hyperlink) return "hlink";
        if (v == A.ColorSchemeIndexValues.FollowedHyperlink) return "folHlink";
        return null;
    }

    private static Dictionary<string, string> BuildDefaultColorMap() => new(StringComparer.OrdinalIgnoreCase)
    {
        ["bg1"] = "lt1",
        ["tx1"] = "dk1",
        ["bg2"] = "lt2",
        ["tx2"] = "dk2",
        ["accent1"] = "accent1",
        ["accent2"] = "accent2",
        ["accent3"] = "accent3",
        ["accent4"] = "accent4",
        ["accent5"] = "accent5",
        ["accent6"] = "accent6",
        ["hlink"] = "hlink",
        ["folHlink"] = "folHlink"
    };

    private static void ApplyColorMap(Dictionary<string, string> map, P.ColorMap cm)
    {
        if (cm.Background1?.Value is { } bg1 && MapSchemeIndex(bg1) is { } k1) map["bg1"] = k1;
        if (cm.Text1?.Value is { } tx1 && MapSchemeIndex(tx1) is { } k2) map["tx1"] = k2;
        if (cm.Background2?.Value is { } bg2 && MapSchemeIndex(bg2) is { } k3) map["bg2"] = k3;
        if (cm.Text2?.Value is { } tx2 && MapSchemeIndex(tx2) is { } k4) map["tx2"] = k4;
        if (cm.Accent1?.Value is { } a1 && MapSchemeIndex(a1) is { } k5) map["accent1"] = k5;
        if (cm.Accent2?.Value is { } a2 && MapSchemeIndex(a2) is { } k6) map["accent2"] = k6;
        if (cm.Accent3?.Value is { } a3 && MapSchemeIndex(a3) is { } k7) map["accent3"] = k7;
        if (cm.Accent4?.Value is { } a4 && MapSchemeIndex(a4) is { } k8) map["accent4"] = k8;
        if (cm.Accent5?.Value is { } a5 && MapSchemeIndex(a5) is { } k9) map["accent5"] = k9;
        if (cm.Accent6?.Value is { } a6 && MapSchemeIndex(a6) is { } k10) map["accent6"] = k10;
        if (cm.Hyperlink?.Value is { } hl && MapSchemeIndex(hl) is { } k11) map["hlink"] = k11;
        if (cm.FollowedHyperlink?.Value is { } fhl && MapSchemeIndex(fhl) is { } k12) map["folHlink"] = k12;
    }

    private static void ApplyOverrideColorMap(Dictionary<string, string> map, A.OverrideColorMapping cm)
    {
        if (cm.Background1?.Value is { } bg1 && MapSchemeIndex(bg1) is { } k1) map["bg1"] = k1;
        if (cm.Text1?.Value is { } tx1 && MapSchemeIndex(tx1) is { } k2) map["tx1"] = k2;
        if (cm.Background2?.Value is { } bg2 && MapSchemeIndex(bg2) is { } k3) map["bg2"] = k3;
        if (cm.Text2?.Value is { } tx2 && MapSchemeIndex(tx2) is { } k4) map["tx2"] = k4;
        if (cm.Accent1?.Value is { } a1 && MapSchemeIndex(a1) is { } k5) map["accent1"] = k5;
        if (cm.Accent2?.Value is { } a2 && MapSchemeIndex(a2) is { } k6) map["accent2"] = k6;
        if (cm.Accent3?.Value is { } a3 && MapSchemeIndex(a3) is { } k7) map["accent3"] = k7;
        if (cm.Accent4?.Value is { } a4 && MapSchemeIndex(a4) is { } k8) map["accent4"] = k8;
        if (cm.Accent5?.Value is { } a5 && MapSchemeIndex(a5) is { } k9) map["accent5"] = k9;
        if (cm.Accent6?.Value is { } a6 && MapSchemeIndex(a6) is { } k10) map["accent6"] = k10;
        if (cm.Hyperlink?.Value is { } hl && MapSchemeIndex(hl) is { } k11) map["hlink"] = k11;
        if (cm.FollowedHyperlink?.Value is { } fhl && MapSchemeIndex(fhl) is { } k12) map["folHlink"] = k12;
    }

    private static void TryAddSchemeColor(Dictionary<string, string> target, string key, A.Color2Type? colorNode)
    {
        if (colorNode is null) return;
        if (colorNode.RgbColorModelHex?.Val?.Value is { Length: > 0 } hex)
        {
            target[key] = NormalizeHex(hex);
            return;
        }
        if (colorNode.SystemColor?.LastColor?.Value is { Length: > 0 } last)
        {
            target[key] = NormalizeHex(last);
        }
    }

    private static P.Shape? FindMatchingPlaceholder(IEnumerable<P.Shape>? shapes, P.PlaceholderShape target)
    {
        if (shapes is null) return null;
        var list = shapes.ToList();

        if (target.Index is not null)
        {
            var byIdx = list.FirstOrDefault(s =>
            {
                var cand = s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
                    .GetFirstChild<P.PlaceholderShape>();
                return cand?.Index?.Value == target.Index.Value;
            });
            if (byIdx is not null) return byIdx;
        }

        if (target.Type is not null)
        {
            var byType = list.FirstOrDefault(s =>
            {
                var cand = s.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?
                    .GetFirstChild<P.PlaceholderShape>();
                return cand?.Type?.Value == target.Type.Value;
            });
            if (byType is not null) return byType;
        }

        return null;
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static (double H, double S, double L) RgbToHsl(double r, double g, double b)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var l = (max + min) / 2.0;

        if (Math.Abs(max - min) < 1e-9)
        {
            return (0.0, 0.0, l);
        }

        var d = max - min;
        var s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);
        double h;
        if (Math.Abs(max - r) < 1e-9)
        {
            h = (g - b) / d + (g < b ? 6.0 : 0.0);
        }
        else if (Math.Abs(max - g) < 1e-9)
        {
            h = (b - r) / d + 2.0;
        }
        else
        {
            h = (r - g) / d + 4.0;
        }
        h /= 6.0;
        return (h, s, l);
    }

    private static (double R, double G, double B) HslToRgb(double h, double s, double l)
    {
        if (Math.Abs(s) < 1e-9)
        {
            return (l, l, l);
        }

        var q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        var p = 2.0 * l - q;
        return (HueToRgb(p, q, h + 1.0 / 3.0), HueToRgb(p, q, h), HueToRgb(p, q, h - 1.0 / 3.0));
    }

    private static double HueToRgb(double p, double q, double t)
    {
        if (t < 0.0) t += 1.0;
        if (t > 1.0) t -= 1.0;
        if (t < 1.0 / 6.0) return p + (q - p) * 6.0 * t;
        if (t < 1.0 / 2.0) return q;
        if (t < 2.0 / 3.0) return p + (q - p) * (2.0 / 3.0 - t) * 6.0;
        return p;
    }
}
