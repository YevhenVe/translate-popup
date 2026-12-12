using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TranslatePopup;

public sealed class Settings
{
    /// <summary>
    /// Which language to translate into, by the language Google detected in the copied text.
    /// The popup's language menu overrides it for one translation.
    /// </summary>
    public Dictionary<string, string> Targets { get; set; } = DefaultTargets();

    /// <summary>Target for any detected language without a rule of its own.</summary>
    public string OtherTarget { get; set; } = "ru";

    public static Dictionary<string, string> DefaultTargets() => new()
    {
        ["en"] = "ru",
        ["es"] = "ru",
        ["ru"] = "en",
        ["uk"] = "en",
    };

    public string TargetFor(string detected)
    {
        var code = Languages.Normalize(detected);
        return Targets.TryGetValue(code, out var target) ? target : OtherTarget;
    }

    /// <summary>Show text typed in the wrong keyboard layout fixed ("ghbdtn" → "привет") instead of translating it.</summary>
    public bool FixLayout { get; set; } = true;

    /// <summary>The user's Groq API key: translations by meaning, shown after Google's quick one. Empty = Google only.</summary>
    public string? GroqKey { get; set; }

    /// <summary>Use Groq when there is a key; off keeps the key but goes back to Google only.</summary>
    public bool UseGroq { get; set; } = true;

    [JsonIgnore]
    public string? ActiveGroqKey => UseGroq && !string.IsNullOrWhiteSpace(GroqKey) ? GroqKey.Trim() : null;

    public const int MinTintOpacity = 0, MaxTintOpacity = 100;
    public const int MinFontSize = 11, MaxFontSize = 24;
    public const int MinShadowOpacity = 0, MaxShadowOpacity = 100;

    /// <summary>How solid the tint over the blurred backdrop is, in percent (0 = clear glass, 100 = solid).</summary>
    public int TintOpacity { get; set; } = 70;

    /// <summary>How dark the shadow under the card is, in percent (0 = no shadow).</summary>
    public int ShadowOpacity { get; set; } = 12;

    /// <summary>Translation text size, DIP.</summary>
    public int FontSize { get; set; } = 15;

    /// <summary>Clamps values edited by hand in the file.</summary>
    public Settings Normalized()
    {
        TintOpacity = Math.Clamp(TintOpacity, MinTintOpacity, MaxTintOpacity);
        FontSize = Math.Clamp(FontSize, MinFontSize, MaxFontSize);
        ShadowOpacity = Math.Clamp(ShadowOpacity, MinShadowOpacity, MaxShadowOpacity);
        // Every known language gets a valid rule, never into itself (a file from an older version has none).
        var defaults = DefaultTargets();
        Targets ??= new Dictionary<string, string>();
        foreach (var language in Languages.Targets)
        {
            if (!Targets.TryGetValue(language.Code, out var target) || !Languages.IsTarget(target) || target == language.Code)
                Targets[language.Code] = defaults[language.Code];
        }
        if (!Languages.IsTarget(OtherTarget))
            OtherTarget = "ru";
        return this;
    }

    private static readonly string FilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TranslatePopup", "settings.json");

    public static Settings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return (JsonSerializer.Deserialize<Settings>(File.ReadAllText(FilePath)) ?? new Settings()).Normalized();
        }
        catch (Exception)
        {
            // A broken file falls back to defaults.
        }
        return new Settings().Normalized();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // Not worth bothering the user about.
        }
    }
}
