using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;

namespace TranslatePopup;

/// <param name="Text">The text as it was meant to be typed.</param>
/// <param name="TypedIn">Language of the layout it was typed in by mistake, e.g. "en" for "ghbdtn"; null = different ones.</param>
/// <param name="Language">Language of the fixed text, e.g. "ru" for "привет".</param>
public sealed record LayoutFix(string Text, string? TypedIn, string Language);

/// <summary>
/// Text typed with the wrong keyboard layout on: "ghbdtn" is "привет" typed on the English layout,
/// "руддщ" is "hello" typed on the Russian one. The keys pressed are recovered through the layouts
/// installed in Windows, so any pair works (Ukrainian і/ї/є included), and the Windows spell checker
/// decides which reading is real words.
/// </summary>
internal static class LayoutFixer
{
    private const int MaxWords = 40;

    /// <summary>The fixed text, or null when <paramref name="text"/> reads fine as it is.</summary>
    public static LayoutFix? TryFix(string text)
    {
        if (text.Length > Translator.MaxLength || !text.Any(char.IsLetter))
            return null;
        var layouts = KeyboardLayout.Installed();
        if (layouts.Count < 2)
            return null;

        var original = Words(text);
        var originalScore = layouts.Max(l => Recognized(original, l.Language));
        LayoutFix? best = null;
        var bestScore = originalScore;

        foreach (var from in layouts)
        {
            if (!text.Where(char.IsLetter).All(from.Keys.ContainsKey))
                continue; // not typed on this layout
            foreach (var to in layouts)
            {
                if (to == from)
                    continue;
                var converted = Convert(text, from, to);
                if (converted is null || converted == text)
                    continue;
                converted = KeepPunctuation(text, converted, to.Language);
                var words = Words(converted);
                var score = Recognized(words, to.Language);
                // Most of the words must be real, and more of them than in the text as it was copied.
                if (score > bestScore && score * 2 >= words.Count)
                {
                    best = new LayoutFix(converted, from.Language, to.Language);
                    bestScore = score;
                }
            }
        }
        // The whole text in one direction, unless going word by word makes more of it real.
        return TryFixWords(text, layouts, best?.Text ?? text) ?? best;
    }

    private const int MaxMixedWords = 100;

    /// <summary>
    /// Text typed partly in one layout and partly in another: "руддщ vbh" is "hello мир". Each word that is not
    /// real in any language is fixed on its own, real ones stay. Null when that is no better than <paramref name="rival"/>.
    /// </summary>
    private static LayoutFix? TryFixWords(string text, List<KeyboardLayout> installed, string rival)
    {
        // Single words are too little to guess by: only languages with a spell checker.
        var layouts = installed.Where(l => SpellCheck.For(l.Language) is not null).ToList();
        var pieces = Regex.Split(text, @"(\s+)"); // words at even places, the spaces between them at odd ones
        var places = Enumerable.Range(0, pieces.Length).Where(i => pieces[i].Any(char.IsLetter)).ToList();
        if (places.Count is < 2 or > MaxMixedWords)
            return null;

        bool Real(string piece, string language)
        {
            var words = Words(piece);
            return words.Count > 0 && Recognized(words, language) == words.Count;
        }
        bool Known(string piece) => layouts.Any(l => Real(piece, l.Language));

        // Only between alphabets: Russian ↔ Ukrainian or English ↔ Spanish differ too little to tell by one word.
        var readings = places.ToDictionary(i => i, i => (
            from source in layouts
            where pieces[i].Where(char.IsLetter).All(source.Keys.ContainsKey)
            from target in layouts
            where CyrillicLanguages.Contains(source.Language) != CyrillicLanguages.Contains(target.Language)
            let converted = Convert(pieces[i], source, target)
            where converted is not null
            let kept = KeepPunctuation(pieces[i], converted, target.Language)
            where Real(kept, target.Language)
            select new LayoutFix(kept, source.Language, target.Language)).ToList());
        // Russian and Ukrainian can both read a word: the language that reads more of the text goes first.
        var reads = readings.Values.SelectMany(r => r.Select(f => f.Language).Distinct())
            .GroupBy(l => l).ToDictionary(g => g.Key, g => g.Count());

        var known = places.Where(i => Known(pieces[i])).ToHashSet();
        var fixes = new Dictionary<int, LayoutFix>();
        foreach (var i in places)
        {
            if (!known.Contains(i) && readings[i].MaxBy(f => reads[f.Language]) is { } fix)
                fixes[i] = fix;
        }
        // Something like "jr" or "vs" in a normal text is no proof: it takes longer words, and not just one in many.
        var proof = fixes.Keys.Count(i => pieces[i].Count(char.IsLetter) >= 3);
        if (proof == 0 || proof * 4 < places.Count)
            return null;

        // One or two letters can be real both ways ("z" is "я"): they go along with a fixed word next to them.
        for (var n = 0; n < places.Count; n++)
        {
            var i = places[n];
            if (!known.Contains(i) || pieces[i].Count(char.IsLetter) > 2)
                continue;
            foreach (var m in new[] { n + 1, n - 1 })
            {
                if (m >= 0 && m < places.Count && fixes.TryGetValue(places[m], out var near)
                    && readings[i].Find(f => f.TypedIn == near.TypedIn && f.Language == near.Language) is { } along)
                {
                    fixes[i] = along;
                    break;
                }
            }
        }

        var rivalKnown = Regex.Split(rival, @"\s+").Count(Known);
        foreach (var (i, fix) in fixes)
            pieces[i] = fix.Text;
        if (places.Count(i => Known(pieces[i])) <= rivalKnown)
            return null;
        var typedIn = fixes.Values.Select(f => f.TypedIn).Distinct().ToList();
        var language = fixes.Values.GroupBy(f => f.Language).MaxBy(g => g.Count())!.Key;
        return new LayoutFix(string.Concat(pieces), typedIn.Count == 1 ? typedIn[0] : null, language);
    }

    private static string? Convert(string text, KeyboardLayout from, KeyboardLayout to)
    {
        var result = new StringBuilder(text.Length);
        foreach (var c in text)
        {
            if (from.Keys.TryGetValue(c, out var key) && to.Chars.TryGetValue(key, out var mapped))
                result.Append(mapped);
            else if (char.IsLetter(c))
                return null; // a letter the other layout has no key for
            else
                result.Append(c); // spaces, line breaks…
        }
        return result.ToString();
    }

    /// <summary>
    /// "ghbdtn," was most likely "привет," with the comma typed as is, not "приветб": a mark at the end of a
    /// word that turned into a letter stays a mark when the word is only real without that letter.
    /// </summary>
    private static string KeepPunctuation(string text, string converted, string language)
    {
        if (SpellCheck.For(language) is not { } checker)
            return converted;
        var result = converted.ToCharArray();
        for (var i = 1; i < result.Length; i++)
        {
            var wordEnd = i + 1 == result.Length || !char.IsLetter(result[i + 1]);
            if (char.IsLetter(text[i]) || !char.IsLetter(result[i]) || !char.IsLetter(result[i - 1]) || !wordEnd)
                continue;
            var start = i;
            while (start > 0 && char.IsLetter(result[start - 1]))
                start--;
            var word = new string(result, start, i - start + 1);
            if (!checker.IsWord(word) && checker.IsWord(word[..^1]))
                result[i] = text[i];
        }
        return new string(result);
    }

    /// <summary>Runs of letters, an apostrophe inside a word kept ("don't").</summary>
    private static List<string> Words(string text)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        for (var i = 0; i < text.Length && words.Count < MaxWords; i++)
        {
            var c = text[i];
            var apostrophe = c is '\'' or '’' or 'ʼ' && word.Length > 0 && i + 1 < text.Length && char.IsLetter(text[i + 1]);
            if (char.IsLetter(c) || apostrophe)
            {
                word.Append(c);
                continue;
            }
            if (word.Length > 0)
                words.Add(word.ToString());
            word.Clear();
        }
        if (word.Length > 0 && words.Count < MaxWords)
            words.Add(word.ToString());
        return words;
    }

    /// <summary>How many of <paramref name="words"/> the spell checker knows (or, without one, look like words).</summary>
    private static int Recognized(List<string> words, string language)
    {
        var checker = SpellCheck.For(language);
        var cyrillic = CyrillicLanguages.Contains(language);
        // A checker may wave through words in another alphabet ("ghbdtn" to the Russian one): those don't count.
        return words.Count(word => word.Any(IsCyrillic) == cyrillic && (checker?.IsWord(word) ?? LooksLikeWord(word)));
    }

    private static readonly HashSet<string> CyrillicLanguages = new() { "ru", "uk", "be", "bg", "sr", "mk", "kk", "ky", "tg", "mn" };

    private static bool IsCyrillic(char c) => c is >= 'Ѐ' and <= 'ӿ';

    /// <summary>A rough guess for a language without a spell checker: a vowel, and no long run of consonants.</summary>
    private static bool LooksLikeWord(string word)
    {
        const string vowels = "aeiouyаеёиоуыэюяіїєAEIOUYАЕЁИОУЫЭЮЯІЇЄ";
        var run = 0;
        var hasVowel = false;
        foreach (var c in word)
        {
            if (vowels.Contains(c))
            {
                hasVowel = true;
                run = 0;
            }
            else if (char.IsLetter(c) && ++run >= 4)
            {
                return false;
            }
        }
        return hasVowel || word.Length == 1;
    }

    /// <summary>Dev: what the fixer sees on this PC, and what it makes of <paramref name="text"/>.</summary>
    public static string Report(string text)
    {
        var lines = new List<string>();
        foreach (var layout in KeyboardLayout.Installed())
            lines.Add($"layout {layout.Culture} ({layout.Keys.Count} chars), spell checker: {SpellCheck.For(layout.Language)?.Tag ?? "none"}");
        var fix = TryFix(text);
        lines.Add(fix is null ? "no fix" : $"fix {fix.TypedIn ?? "mixed"} -> {fix.Language}: {fix.Text}");
        return string.Join("\n", lines);
    }
}

/// <summary>One installed keyboard layout: which key (and Shift) types which character, without AltGr.</summary>
internal sealed class KeyboardLayout
{
    public required string Culture { get; init; }
    public required string Language { get; init; }
    public Dictionary<char, int> Keys { get; } = new();  // char → vk | shift << 8
    public Dictionary<int, char> Chars { get; } = new(); // the other way

    public static List<KeyboardLayout> Installed()
    {
        var count = GetKeyboardLayoutList(0, null);
        var handles = new IntPtr[Math.Max(count, 0)];
        GetKeyboardLayoutList(handles.Length, handles);
        var layouts = new List<KeyboardLayout>();
        foreach (var hkl in handles)
        {
            string culture;
            try
            {
                culture = CultureInfo.GetCultureInfo((int)((long)hkl & 0xFFFF)).Name;
            }
            catch (CultureNotFoundException)
            {
                continue;
            }
            var layout = new KeyboardLayout { Culture = culture, Language = Languages.Normalize(culture) };
            if (layouts.Any(l => l.Language == layout.Language))
                continue; // one layout per language is enough
            layout.Read(hkl);
            layouts.Add(layout);
        }
        return layouts;
    }

    private void Read(IntPtr hkl)
    {
        var state = new byte[256];
        var buffer = new StringBuilder(8);
        foreach (var shift in new[] { false, true })
        {
            state[VK_SHIFT] = shift ? (byte)0x80 : (byte)0;
            for (var vk = 0x20; vk <= 0xFE; vk++)
            {
                if (vk is >= 0x60 and <= 0x6F) // numpad: its "." is "," on other layouts, which is not a typo
                    continue;
                var scan = MapVirtualKeyEx((uint)vk, 0 /* MAPVK_VK_TO_VSC */, hkl);
                if (scan == 0)
                    continue;
                buffer.Clear();
                // Flag 4: leave the keyboard state alone, so dead keys don't spill into the next call.
                if (ToUnicodeEx((uint)vk, scan, state, buffer, buffer.Capacity, 4, hkl) != 1)
                    continue;
                var c = buffer[0];
                if (char.IsControl(c))
                    continue;
                var key = vk | (shift ? 0x100 : 0);
                Keys.TryAdd(c, key);
                Chars.TryAdd(key, c);
            }
        }
    }

    private const int VK_SHIFT = 0x10;

    [DllImport("user32.dll")]
    private static extern int GetKeyboardLayoutList(int count, IntPtr[]? list);

    [DllImport("user32.dll")]
    private static extern uint MapVirtualKeyEx(uint code, uint mapType, IntPtr hkl);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int ToUnicodeEx(uint vk, uint scan, byte[] keyState, StringBuilder buffer, int size, uint flags, IntPtr hkl);
}

/// <summary>The Windows spell checker (the one Windows' own text boxes use), one per language, kept for reuse.</summary>
internal sealed class SpellCheck
{
    private static readonly Dictionary<string, SpellCheck?> Cache = new();
    private static ISpellCheckerFactory? _factory;
    private static bool _factoryTried;

    private readonly ISpellChecker _checker;
    public string Tag { get; }

    private SpellCheck(ISpellChecker checker, string tag)
    {
        _checker = checker;
        Tag = tag;
    }

    public static SpellCheck? For(string language)
    {
        if (Cache.TryGetValue(language, out var cached))
            return cached;
        SpellCheck? created = null;
        try
        {
            if (Factory() is { } factory && FindTag(factory, language) is { } tag)
                created = new SpellCheck(factory.CreateSpellChecker(tag), tag);
        }
        catch (Exception)
        {
            // No checker for this language: the caller guesses instead.
        }
        Cache[language] = created;
        return created;
    }

    public bool IsWord(string word)
    {
        try
        {
            return _checker.Check(word).Next(out _) != 0; // S_FALSE: no errors
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static ISpellCheckerFactory? Factory()
    {
        if (!_factoryTried)
        {
            _factoryTried = true;
            try
            {
                var type = Type.GetTypeFromCLSID(new Guid("7AB36653-1796-484B-BDFA-E74F1DB7C1DC"));
                _factory = type is null ? null : (ISpellCheckerFactory?)Activator.CreateInstance(type);
            }
            catch (Exception)
            {
                // Windows without the spell checker service.
            }
        }
        return _factory;
    }

    /// <summary>The installed dictionary for a language: the user's own region first ("ru-RU"), else any ("en-GB").</summary>
    private static string? FindTag(ISpellCheckerFactory factory, string language)
    {
        var tags = new List<string>();
        var list = factory.SupportedLanguages;
        var one = new string[1];
        while (list.Next(1, one, IntPtr.Zero) == 0)
            tags.Add(one[0]);
        var matching = tags.Where(t => Languages.Normalize(t) == language).ToList();
        return matching.FirstOrDefault(t => t.Equals(CultureInfo.CurrentCulture.Name, StringComparison.OrdinalIgnoreCase))
               ?? matching.FirstOrDefault(t => t.Equals(DefaultRegion(language), StringComparison.OrdinalIgnoreCase))
               ?? matching.FirstOrDefault();
    }

    private static string DefaultRegion(string language) => language switch
    {
        "en" => "en-US",
        "uk" => "uk-UA",
        _ => $"{language}-{language.ToUpperInvariant()}",
    };

    [ComImport, Guid("8E018A9D-2415-4677-BF08-794EA61F94BB"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellCheckerFactory
    {
        IEnumString SupportedLanguages { get; }

        [return: MarshalAs(UnmanagedType.Bool)]
        bool IsSupported([MarshalAs(UnmanagedType.LPWStr)] string languageTag);

        ISpellChecker CreateSpellChecker([MarshalAs(UnmanagedType.LPWStr)] string languageTag);
    }

    /// <summary>Only the start of the interface: the methods after Check are never called.</summary>
    [ComImport, Guid("B6FD0B71-E2BC-4653-8D05-F197E412770B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ISpellChecker
    {
        string LanguageTag { [return: MarshalAs(UnmanagedType.LPWStr)] get; }

        IEnumSpellingError Check([MarshalAs(UnmanagedType.LPWStr)] string text);
    }

    [ComImport, Guid("803E3BD4-2828-4410-8290-418D1D73C762"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IEnumSpellingError
    {
        [PreserveSig]
        int Next([MarshalAs(UnmanagedType.IUnknown)] out object? value);
    }
}
