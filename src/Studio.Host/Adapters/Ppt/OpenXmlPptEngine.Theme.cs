using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using A = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace Studio.Host.Adapters.Ppt;

public sealed partial class OpenXmlPptEngine
{
    private static readonly IReadOnlyList<PptThemePresetInfo> BuiltinThemePresets =
    [
        new(
            PresetId: "executive-blue",
            Name: "Executive Blue",
            Category: "business",
            IsDark: false,
            MajorFont: "Microsoft YaHei",
            MinorFont: "Calibri",
            ColorScheme: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dk1"] = "#0F172A",
                ["lt1"] = "#FFFFFF",
                ["dk2"] = "#334155",
                ["lt2"] = "#F1F5F9",
                ["accent1"] = "#2563EB",
                ["accent2"] = "#0EA5E9",
                ["accent3"] = "#1E40AF",
                ["accent4"] = "#475569",
                ["accent5"] = "#38BDF8",
                ["accent6"] = "#0284C7",
                ["hlink"] = "#2563EB",
                ["folHlink"] = "#6D28D9"
            }),
        new(
            PresetId: "tech-cyber",
            Name: "Tech Aurora",
            Category: "tech",
            IsDark: false,
            MajorFont: "Inter",
            MinorFont: "Noto Sans SC",
            ColorScheme: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dk1"] = "#0F172A",
                ["lt1"] = "#F8FAFC",
                ["dk2"] = "#312E81",
                ["lt2"] = "#EEF2FF",
                ["accent1"] = "#4F46E5",
                ["accent2"] = "#06B6D4",
                ["accent3"] = "#7C3AED",
                ["accent4"] = "#0EA5E9",
                ["accent5"] = "#6366F1",
                ["accent6"] = "#14B8A6",
                ["hlink"] = "#4F46E5",
                ["folHlink"] = "#7C3AED"
            }),
        new(
            PresetId: "emerald-finance",
            Name: "Emerald Finance",
            Category: "business",
            IsDark: false,
            MajorFont: "Segoe UI",
            MinorFont: "Calibri",
            ColorScheme: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dk1"] = "#064E3B",
                ["lt1"] = "#FFFFFF",
                ["dk2"] = "#334155",
                ["lt2"] = "#ECFDF5",
                ["accent1"] = "#059669",
                ["accent2"] = "#10B981",
                ["accent3"] = "#0D9488",
                ["accent4"] = "#334155",
                ["accent5"] = "#34D399",
                ["accent6"] = "#047857",
                ["hlink"] = "#059669",
                ["folHlink"] = "#0F766E"
            }),
        new(
            PresetId: "academic-serif",
            Name: "Academic Classic",
            Category: "academic",
            IsDark: false,
            MajorFont: "Georgia",
            MinorFont: "Source Sans 3",
            ColorScheme: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dk1"] = "#1C1917",
                ["lt1"] = "#FDFBF7",
                ["dk2"] = "#44403C",
                ["lt2"] = "#F5F0E6",
                ["accent1"] = "#7F1D1D",
                ["accent2"] = "#1E3A8A",
                ["accent3"] = "#B45309",
                ["accent4"] = "#57534E",
                ["accent5"] = "#991B1B",
                ["accent6"] = "#1D4ED8",
                ["hlink"] = "#1E3A8A",
                ["folHlink"] = "#7F1D1D"
            }),
        new(
            PresetId: "warm-amber",
            Name: "Warm Amber",
            Category: "creative",
            IsDark: false,
            MajorFont: "PingFang SC",
            MinorFont: "Microsoft YaHei",
            ColorScheme: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dk1"] = "#451A03",
                ["lt1"] = "#FFFDF7",
                ["dk2"] = "#78350F",
                ["lt2"] = "#FEF3C7",
                ["accent1"] = "#D97706",
                ["accent2"] = "#EA580C",
                ["accent3"] = "#B45309",
                ["accent4"] = "#57534E",
                ["accent5"] = "#F59E0B",
                ["accent6"] = "#C2410C",
                ["hlink"] = "#D97706",
                ["folHlink"] = "#9A3412"
            }),
        new(
            PresetId: "midnight-dark",
            Name: "Midnight Dark",
            Category: "dark",
            IsDark: true,
            MajorFont: "Inter",
            MinorFont: "Noto Sans SC",
            ColorScheme: new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["dk1"] = "#F8FAFC",
                ["lt1"] = "#0F172A",
                ["dk2"] = "#CBD5E1",
                ["lt2"] = "#1E293B",
                ["accent1"] = "#38BDF8",
                ["accent2"] = "#818CF8",
                ["accent3"] = "#34D399",
                ["accent4"] = "#FBBF24",
                ["accent5"] = "#F472B6",
                ["accent6"] = "#A78BFA",
                ["hlink"] = "#38BDF8",
                ["folHlink"] = "#A78BFA"
            })
    ];

    public static IReadOnlyList<PptThemePresetInfo> GetThemePresets() => BuiltinThemePresets;

    public static PptThemePresetInfo ResolveThemePreset(string? presetId)
    {
        if (!string.IsNullOrWhiteSpace(presetId))
        {
            var found = BuiltinThemePresets.FirstOrDefault(p =>
                string.Equals(p.PresetId, presetId.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name, presetId.Trim(), StringComparison.OrdinalIgnoreCase));
            if (found is not null) return found;
        }
        return BuiltinThemePresets[0];
    }

    public PptManageThemeResult GetTheme(string pptxPath)
    {
        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: false);
        var presPart = GetRequiredPresentationPart(doc);
        var themeInfo = PptStyleResolver.FromPresentation(presPart).ToThemeInfo();
        var matchedPreset = BuiltinThemePresets.FirstOrDefault(p =>
            string.Equals(p.PresetId, themeInfo.ThemeName, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(p.Name, themeInfo.ThemeName, StringComparison.OrdinalIgnoreCase));

        return new PptManageThemeResult(
            Action: "get",
            AppliedPresetId: matchedPreset?.PresetId,
            Theme: themeInfo,
            SlidesUpdated: 0,
            AvailablePresets: BuiltinThemePresets);
    }

    public PptManageThemeResult ManageTheme(string pptxPath, PptManageThemeRequest req)
    {
        var action = (req.Action ?? "get").Trim().ToLowerInvariant();
        if (action == "get")
        {
            return GetTheme(pptxPath);
        }

        if (action is not ("apply_preset" or "set_custom"))
        {
            throw new ArgumentException($"Unsupported theme action '{req.Action}'. Expected get, apply_preset, or set_custom.");
        }

        EnsureFileExists(pptxPath);
        using var doc = PresentationDocument.Open(pptxPath, isEditable: true);
        var presPart = GetRequiredPresentationPart(doc);
        var currentTheme = PptStyleResolver.FromPresentation(presPart).ToThemeInfo();

        PptThemePresetInfo? preset = null;
        if (action == "apply_preset")
        {
            if (string.IsNullOrWhiteSpace(req.PresetId))
            {
                throw new ArgumentException("Missing required 'preset_id' for apply_preset.");
            }
            preset = BuiltinThemePresets.FirstOrDefault(p =>
                string.Equals(p.PresetId, req.PresetId.Trim(), StringComparison.OrdinalIgnoreCase) ||
                string.Equals(p.Name, req.PresetId.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Unknown theme preset '{req.PresetId}'. Available: {string.Join(", ", BuiltinThemePresets.Select(p => p.PresetId))}.");
        }

        var mergedColors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // Base from preset, else current theme, else default executive-blue
        var baseColors = preset?.ColorScheme
            ?? (currentTheme.ColorScheme.Count > 0 ? currentTheme.ColorScheme : BuiltinThemePresets[0].ColorScheme);
        foreach (var (k, v) in BuiltinThemePresets[0].ColorScheme)
        {
            mergedColors[k] = v;
        }
        foreach (var (k, v) in baseColors)
        {
            if (TryNormalizeHex6(v, out var norm))
            {
                mergedColors[k] = norm;
            }
        }
        if (req.CustomColorScheme is not null)
        {
            foreach (var (k, v) in req.CustomColorScheme)
            {
                if (!string.IsNullOrWhiteSpace(k) && TryNormalizeHex6(v, out var norm))
                {
                    mergedColors[k.Trim()] = norm;
                }
            }
        }

        var majorFont = !string.IsNullOrWhiteSpace(req.MajorFont)
            ? req.MajorFont.Trim()
            : preset?.MajorFont ?? currentTheme.MajorFont ?? "Microsoft YaHei";
        var minorFont = !string.IsNullOrWhiteSpace(req.MinorFont)
            ? req.MinorFont.Trim()
            : preset?.MinorFont ?? currentTheme.MinorFont ?? "Calibri";
        var themeName = !string.IsNullOrWhiteSpace(req.ThemeName)
            ? req.ThemeName.Trim()
            : preset?.PresetId ?? currentTheme.ThemeName ?? "CustomTheme";

        ApplyThemeToPresentationPart(presPart, themeName, mergedColors, majorFont, minorFont);

        var slidesUpdated = 0;
        if (req.ApplyToSlides)
        {
            slidesUpdated = HarmonizeSlidesToTheme(presPart, mergedColors, majorFont, minorFont);
        }

        presPart.Presentation?.Save();

        var updatedInfo = PptStyleResolver.FromPresentation(presPart).ToThemeInfo();
        return new PptManageThemeResult(
            Action: action,
            AppliedPresetId: preset?.PresetId,
            Theme: updatedInfo,
            SlidesUpdated: slidesUpdated,
            AvailablePresets: BuiltinThemePresets);
    }

    private static void ApplyThemeToPresentationPart(
        PresentationPart presPart,
        string themeName,
        IReadOnlyDictionary<string, string> colors,
        string majorFont,
        string minorFont)
    {
        var updatedAny = false;
        foreach (var masterPart in presPart.SlideMasterParts)
        {
            var themePart = masterPart.ThemePart ?? masterPart.AddNewPart<ThemePart>();
            UpdateThemePart(themePart, themeName, colors, majorFont, minorFont);
            updatedAny = true;
        }

        if (presPart.ThemePart is not null)
        {
            UpdateThemePart(presPart.ThemePart, themeName, colors, majorFont, minorFont);
            updatedAny = true;
        }
        else if (!updatedAny)
        {
            var themePart = presPart.AddNewPart<ThemePart>();
            UpdateThemePart(themePart, themeName, colors, majorFont, minorFont);
        }
    }

    private static void UpdateThemePart(
        ThemePart themePart,
        string themeName,
        IReadOnlyDictionary<string, string> colors,
        string majorFont,
        string minorFont)
    {
        var existingTheme = themePart.Theme ?? BuildMinimalTheme();
        var elements = existingTheme.ThemeElements;
        if (elements is null)
        {
            existingTheme = BuildMinimalTheme();
            elements = existingTheme.ThemeElements!;
        }

        existingTheme.Name = themeName;

        string HexNoHash(string key, string fallback) =>
            PptStyleResolver.StripHash(colors.TryGetValue(key, out var val) ? val : fallback);

        var newColorScheme = new A.ColorScheme(
            new A.Dark1Color(new A.RgbColorModelHex { Val = HexNoHash("dk1", "0F172A") }),
            new A.Light1Color(new A.RgbColorModelHex { Val = HexNoHash("lt1", "FFFFFF") }),
            new A.Dark2Color(new A.RgbColorModelHex { Val = HexNoHash("dk2", "334155") }),
            new A.Light2Color(new A.RgbColorModelHex { Val = HexNoHash("lt2", "F1F5F9") }),
            new A.Accent1Color(new A.RgbColorModelHex { Val = HexNoHash("accent1", "2563EB") }),
            new A.Accent2Color(new A.RgbColorModelHex { Val = HexNoHash("accent2", "0EA5E9") }),
            new A.Accent3Color(new A.RgbColorModelHex { Val = HexNoHash("accent3", "1E40AF") }),
            new A.Accent4Color(new A.RgbColorModelHex { Val = HexNoHash("accent4", "475569") }),
            new A.Accent5Color(new A.RgbColorModelHex { Val = HexNoHash("accent5", "38BDF8") }),
            new A.Accent6Color(new A.RgbColorModelHex { Val = HexNoHash("accent6", "0284C7") }),
            new A.Hyperlink(new A.RgbColorModelHex { Val = HexNoHash("hlink", "2563EB") }),
            new A.FollowedHyperlinkColor(new A.RgbColorModelHex { Val = HexNoHash("folHlink", "6D28D9") }))
        {
            Name = themeName
        };

        var newFontScheme = new A.FontScheme(
            new A.MajorFont(
                new A.LatinFont { Typeface = majorFont },
                new A.EastAsianFont { Typeface = majorFont },
                new A.ComplexScriptFont { Typeface = string.Empty }),
            new A.MinorFont(
                new A.LatinFont { Typeface = minorFont },
                new A.EastAsianFont { Typeface = minorFont },
                new A.ComplexScriptFont { Typeface = string.Empty }))
        {
            Name = $"{themeName}Fonts"
        };

        var existingFormatScheme = elements.FormatScheme is not null
            ? (A.FormatScheme)elements.FormatScheme.CloneNode(true)
            : (A.FormatScheme)BuildMinimalTheme().ThemeElements!.FormatScheme!.CloneNode(true);

        var newElements = new A.ThemeElements(newColorScheme, newFontScheme, existingFormatScheme);
        existingTheme.ReplaceChild(newElements, elements);
        if (!ReferenceEquals(themePart.Theme, existingTheme))
        {
            themePart.Theme = existingTheme;
        }
        themePart.Theme.Save();
    }

    private static int HarmonizeSlidesToTheme(
        PresentationPart presPart,
        IReadOnlyDictionary<string, string> colors,
        string majorFont,
        string minorFont)
    {
        var bgHex = PptStyleResolver.StripHash(colors.GetValueOrDefault("lt1", "#FFFFFF"));
        var surfaceHex = PptStyleResolver.StripHash(colors.GetValueOrDefault("lt2", "#F1F5F9"));
        var dk1Hex = PptStyleResolver.StripHash(colors.GetValueOrDefault("dk1", "#0F172A"));
        var dk2Hex = PptStyleResolver.StripHash(colors.GetValueOrDefault("dk2", "#334155"));
        var accent1Hex = PptStyleResolver.StripHash(colors.GetValueOrDefault("accent1", "#2563EB"));
        var accent2Hex = PptStyleResolver.StripHash(colors.GetValueOrDefault("accent2", "#0EA5E9"));
        var accent3Hex = PptStyleResolver.StripHash(colors.GetValueOrDefault("accent3", "#1E40AF"));
        var accents = new[] { accent1Hex, accent2Hex, accent3Hex };

        var slideParts = GetOrderedSlideParts(presPart);
        var updated = 0;

        foreach (var slidePart in slideParts)
        {
            var slide = slidePart.Slide;
            var cSld = slide?.CommonSlideData;
            if (slide is null || cSld is null) continue;

            // Set solid slide background matching theme lt1 (Background must precede ShapeTree in CommonSlideData)
            cSld.Background?.Remove();
            var bgNode = new P.Background(
                new P.BackgroundProperties(
                    new A.SolidFill(new A.RgbColorModelHex { Val = bgHex }),
                    new A.EffectList()));
            var shapeTree = cSld.ShapeTree;
            if (shapeTree is not null)
            {
                cSld.InsertBefore(bgNode, shapeTree);
            }
            else
            {
                cSld.PrependChild(bgNode);
            }

            if (shapeTree is not null)
            {
                var cardIdx = 0;
                foreach (var shape in shapeTree.Descendants<P.Shape>())
                {
                    var name = shape.NonVisualShapeProperties?.NonVisualDrawingProperties?.Name?.Value ?? string.Empty;
                    var isTitle = name.Contains("Title", StringComparison.OrdinalIgnoreCase) &&
                                  !name.Contains("Subtitle", StringComparison.OrdinalIgnoreCase);
                    var isSubtitle = name.Contains("Subtitle", StringComparison.OrdinalIgnoreCase) ||
                                     name.Contains("Caption", StringComparison.OrdinalIgnoreCase) ||
                                     name.Contains("Meta", StringComparison.OrdinalIgnoreCase);
                    var isAccentBar = name.Contains("Accent", StringComparison.OrdinalIgnoreCase) ||
                                      name.Contains("Badge", StringComparison.OrdinalIgnoreCase);
                    var isSurfaceCard = name.Contains("Surface", StringComparison.OrdinalIgnoreCase) ||
                                        name.Contains("Card", StringComparison.OrdinalIgnoreCase) ||
                                        name.Contains("Column", StringComparison.OrdinalIgnoreCase);

                    var spPr = shape.ShapeProperties;
                    var existingFill = spPr?.GetFirstChild<A.SolidFill>();
                    string? effectiveFillHex = null;

                    if (existingFill is not null)
                    {
                        if (isAccentBar)
                        {
                            effectiveFillHex = accent1Hex;
                        }
                        else if (isSurfaceCard)
                        {
                            effectiveFillHex = surfaceHex;
                        }
                        else
                        {
                            effectiveFillHex = accents[cardIdx % accents.Length];
                            cardIdx++;
                        }

                        existingFill.RemoveAllChildren();
                        existingFill.AppendChild(new A.RgbColorModelHex { Val = effectiveFillHex });

                        var outline = spPr?.GetFirstChild<A.Outline>();
                        var outlineFill = outline?.GetFirstChild<A.SolidFill>();
                        if (outlineFill is not null)
                        {
                            outlineFill.RemoveAllChildren();
                            outlineFill.AppendChild(new A.RgbColorModelHex { Val = isSurfaceCard ? accent1Hex : effectiveFillHex });
                        }
                    }

                    var targetTextHex = effectiveFillHex is not null
                        ? PickReadableHexNoHash(effectiveFillHex)
                        : isTitle
                            ? accent1Hex
                            : isSubtitle ? dk2Hex : dk1Hex;

                    var targetFont = isTitle ? majorFont : minorFont;
                    ApplyThemeStyleToTextBody(shape.TextBody, targetTextHex, targetFont);
                }

                // Harmonize tables (header fill = accent1, header text = readable, body text = dk1)
                foreach (var table in shapeTree.Descendants<A.Table>())
                {
                    var rowIdx = 0;
                    foreach (var row in table.Elements<A.TableRow>())
                    {
                        foreach (var cell in row.Elements<A.TableCell>())
                        {
                            var tcPr = cell.TableCellProperties ?? cell.AppendChild(new A.TableCellProperties());
                            var isHeader = rowIdx == 0;
                            var cellBg = isHeader ? accent1Hex : (rowIdx % 2 == 1 ? bgHex : surfaceHex);
                            var cellText = isHeader ? PickReadableHexNoHash(accent1Hex) : dk1Hex;

                            tcPr.GetFirstChild<A.SolidFill>()?.Remove();
                            tcPr.PrependChild(new A.SolidFill(new A.RgbColorModelHex { Val = cellBg }));

                            ApplyThemeStyleToDrawingTextBody(cell.TextBody, cellText, isHeader ? majorFont : minorFont);
                        }
                        rowIdx++;
                    }
                }
            }

            slide.Save();
            updated++;
        }

        return updated;
    }

    private static void ApplyThemeStyleToTextBody(P.TextBody? textBody, string textHexNoHash, string fontFace)
    {
        if (textBody is null) return;
        foreach (var run in textBody.Descendants<A.Run>())
        {
            var rPr = run.RunProperties;
            if (rPr is null)
            {
                rPr = new A.RunProperties { Language = "zh-CN" };
                run.PrependChild(rPr);
            }
            UpdateRunColorAndFont(rPr, textHexNoHash, fontFace);
        }
    }

    private static void ApplyThemeStyleToDrawingTextBody(A.TextBody? textBody, string textHexNoHash, string fontFace)
    {
        if (textBody is null) return;
        foreach (var run in textBody.Descendants<A.Run>())
        {
            var rPr = run.RunProperties;
            if (rPr is null)
            {
                rPr = new A.RunProperties { Language = "zh-CN" };
                run.PrependChild(rPr);
            }
            UpdateRunColorAndFont(rPr, textHexNoHash, fontFace);
        }
    }

    private static void UpdateRunColorAndFont(A.RunProperties rPr, string textHexNoHash, string fontFace)
    {
        // Remove existing fill & font children and re-insert in OpenXML schema order:
        // SolidFill comes before LatinFont / EastAsianFont
        rPr.GetFirstChild<A.SolidFill>()?.Remove();
        rPr.GetFirstChild<A.LatinFont>()?.Remove();
        rPr.GetFirstChild<A.EastAsianFont>()?.Remove();

        rPr.PrependChild(new A.SolidFill(new A.RgbColorModelHex { Val = textHexNoHash }));
        if (!string.IsNullOrWhiteSpace(fontFace))
        {
            rPr.AppendChild(new A.LatinFont { Typeface = fontFace });
            rPr.AppendChild(new A.EastAsianFont { Typeface = fontFace });
        }
    }

    private static bool TryNormalizeHex6(string? raw, out string normalized)
    {
        normalized = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)) return false;
        var clean = raw.Trim().TrimStart('#').ToUpperInvariant();
        if (clean.Length == 3)
        {
            clean = $"{clean[0]}{clean[0]}{clean[1]}{clean[1]}{clean[2]}{clean[2]}";
        }
        if (clean.Length != 6 || !clean.All(Uri.IsHexDigit)) return false;
        normalized = $"#{clean}";
        return true;
    }

    private static string PickReadableHexNoHash(string bgHexNoHash)
    {
        var clean = PptStyleResolver.StripHash(bgHexNoHash);
        if (clean.Length != 6) return "FFFFFF";
        var r = Convert.ToInt32(clean[0..2], 16) / 255.0;
        var g = Convert.ToInt32(clean[2..4], 16) / 255.0;
        var b = Convert.ToInt32(clean[4..6], 16) / 255.0;
        var lum = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        return lum > 0.55 ? "0F172A" : "FFFFFF";
    }
}
