using System;
using System.Globalization;
using System.Linq;

namespace TranslatePopup;

/// <param name="Code">Google's language code.</param>
/// <param name="Short">What the popup shows, e.g. "UA".</param>
/// <param name="Name">English name, for menus.</param>
public sealed record Language(string Code, string Short, string Name);

public static class Languages
{
    /// <summary>The languages one can translate into, in the order the popup's menu lists them.</summary>
    public static readonly Language[] Targets =
    {
        new("ru", "RU", "Russian"),
        new("uk", "UA", "Ukrainian"),
        new("es", "SP", "Spanish"),
        new("en", "EN", "English"),
    };

    public static Language? Find(string? code) =>
        code is null ? null : Targets.FirstOrDefault(l => l.Code == Normalize(code));

    public static bool IsTarget(string? code) => Find(code) is not null;

    /// <summary>"es-419" → "es": the rules and the menu work on the base language.</summary>
    public static string Normalize(string code) => code.Split('-', '_')[0].ToLowerInvariant();

    public static string Short(string code) => Find(code)?.Short ?? Normalize(code).ToUpperInvariant();

    /// <summary>English name of any language Google detects, e.g. "German" for "de".</summary>
    public static string Name(string code)
    {
        if (Find(code) is { } known)
            return known.Name;
        try
        {
            var culture = CultureInfo.GetCultureInfo(code);
            return culture.EnglishName.Split(" (")[0];
        }
        catch (CultureNotFoundException)
        {
            return code.ToUpperInvariant();
        }
    }
}
