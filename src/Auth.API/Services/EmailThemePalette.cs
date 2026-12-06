using System.Net;

namespace Auth.API.Services;

/// <summary>Inline-sikre farver og typografi til e-mail — spejler login-temaerne.</summary>
public sealed record EmailThemePalette(
    string ThemeId,
    string BrandTitle,
    string? LogoAbsoluteUrl,
    string Ink,
    string Muted,
    string CardBg,
    string Edge,
    string Accent,
    string AccentHover,
    string PageBg,
    string BrandMarkBg,
    string BrandMarkFg,
    string FontFamily,
    string TitleFontFamily,
    string CardRadius,
    string ButtonRadius,
    bool ButtonUppercase,
    bool CardHardShadow)
{
    private string AccentInk => ThemeId switch
    {
        "gf2learn" => AccentHover,
        "uptimedaddy" => "#b0e4cc",
        _ => Accent,
    };

    public IReadOnlyDictionary<string, string> ToTemplateValues() => new Dictionary<string, string>
    {
        ["themeId"] = ThemeId,
        ["brandTitle"] = BrandTitle,
        ["logoUrl"] = LogoAbsoluteUrl ?? string.Empty,
        ["hasLogo"] = LogoAbsoluteUrl is not null ? "true" : "false",
        ["ink"] = Ink,
        ["muted"] = Muted,
        ["cardBg"] = CardBg,
        ["edge"] = Edge,
        ["accent"] = Accent,
        ["accentHover"] = AccentHover,
        ["accentInk"] = AccentInk,
        ["buttonBg"] = AccentInk,
        ["buttonInk"] = ThemeId == "uptimedaddy" ? CardBg : "#ffffff",
        ["warm"] = ThemeId switch
        {
            "mercantec" => "#c45c3e",
            "gf2learn" or "mercanlink" => "#7c3aed",
            _ => AccentInk,
        },
        ["pageBg"] = PageBg,
        ["brandMarkBg"] = BrandMarkBg,
        ["brandMarkFg"] = BrandMarkFg,
        ["fontFamily"] = FontFamily,
        ["titleFontFamily"] = TitleFontFamily,
        ["cardRadius"] = CardRadius,
        ["buttonRadius"] = ButtonRadius,
        ["buttonTextTransform"] = ButtonUppercase ? "uppercase" : "none",
        ["buttonLetterSpacing"] = ButtonUppercase ? "0.06em" : "0.01em",
        ["cardBorder"] = CardHardShadow ? $"2px solid {Edge}" : $"1px solid {Edge}",
        ["cardShadow"] = CardHardShadow
            ? $"5px 5px 0 rgba(20, 18, 16, 0.14)"
            : "0 10px 30px -8px rgba(15, 23, 42, 0.12)",
        ["buttonBorder"] = CardHardShadow ? $"2px solid {Edge}" : "none",
        ["buttonShadow"] = CardHardShadow ? $"3px 3px 0 {Edge}" : "0 4px 14px -2px rgba(79, 70, 229, 0.35)",
        ["logoBlock"] = BuildLogoBlock(),
    };

    private string BuildLogoBlock()
    {
        if (LogoAbsoluteUrl is not null)
        {
            var safeLogoUrl = WebUtility.HtmlEncode(LogoAbsoluteUrl);
            return $"""<img src="{safeLogoUrl}" alt="" width="36" height="36" style="display:block;border:0;border-radius:4px;" />""";
        }

        var initial = WebUtility.HtmlEncode(BrandTitle.Length > 0 ? char.ToUpperInvariant(BrandTitle[0]).ToString() : "");
        return $"""
            <div style="width:36px;height:36px;border-radius:4px;background:{BrandMarkBg};color:{BrandMarkFg};font-family:{TitleFontFamily};font-size:17px;font-weight:800;line-height:36px;text-align:center;">
              {initial}
            </div>
            """;
    }
}
