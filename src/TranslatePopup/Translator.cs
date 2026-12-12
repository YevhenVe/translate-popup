using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace TranslatePopup;

public sealed record Translation(string Text, string From, string To);

/// <summary>
/// Google Translate through the free endpoints browser extensions use. Not an official API: no key needed,
/// but Google rate-limits each endpoint per IP on its own. So there are two, tried in turn: the one that
/// worked last goes first. Requests are POSTed so long texts fit.
/// </summary>
internal static class Translator
{
    public const int MaxLength = 5000;

    private static readonly HttpClient Http = CreateClient();

    private delegate Task<Translation> Backend(string text, string from, string to, CancellationToken token);

    private static readonly Backend[] Backends = { ChromeExtensionAsync, GtxAsync };
    private static int _preferred;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0 Safari/537.36");
        return client;
    }

    /// <summary>
    /// Translates <paramref name="text"/> from whatever language Google detects.
    /// </summary>
    /// <param name="target">Translate into this language; null = the rule for the detected language.</param>
    /// <param name="targetFor">The rule: target language for a detected one.</param>
    public static async Task<Translation> TranslateAsync(string text, string? target, Func<string, string> targetFor,
        CancellationToken token)
    {
        if (text.Length > MaxLength)
            text = text[..MaxLength];
        Translation result;
        if (target is not null)
        {
            result = await RequestAsync(text, "auto", target, token);
        }
        else
        {
            // The target depends on the language, which Google reports with the translation. Guess it from the
            // last text (people mostly copy in one language), and ask again only if the guess was wrong.
            var first = await RequestAsync(text, "auto", targetFor(_lastDetected), token);
            _lastDetected = first.From;
            var wanted = targetFor(first.From);
            result = wanted == first.To ? first : await RequestAsync(text, first.From, wanted, token);
        }

        // Google sends a text back untouched when it holds a word it filters (a slur, say): translate it in
        // pieces then, so everything but that word comes out translated.
        if (Same(result.Text, text) && Languages.Normalize(result.From) != Languages.Normalize(result.To))
            result = result with { Text = await PiecewiseAsync(text, result.From, result.To, new[] { MaxPieceRequests }, token) };
        return result;
    }

    private const int MaxPieceRequests = 12;

    private static bool Same(string a, string b) => string.Equals(a.Trim(), b.Trim(), StringComparison.OrdinalIgnoreCase);

    /// <summary>Halves <paramref name="text"/> at the space nearest its middle and translates each half, halving again what comes back untouched.</summary>
    /// <param name="budget">Requests left, shared by the whole split.</param>
    private static async Task<string> PiecewiseAsync(string text, string from, string to, int[] budget, CancellationToken token)
    {
        var middle = text.Length / 2;
        var cut = -1;
        for (var d = 0; d <= middle && cut < 0; d++)
        {
            if (middle - d > 0 && char.IsWhiteSpace(text[middle - d]))
                cut = middle - d;
            else if (middle + d < text.Length - 1 && char.IsWhiteSpace(text[middle + d]))
                cut = middle + d;
        }
        if (cut < 0)
            return text; // one word: this is the one Google won't translate

        var halves = new[] { text[..cut], text[(cut + 1)..] };
        for (var i = 0; i < halves.Length; i++)
        {
            if (halves[i].Trim().Length == 0 || budget[0] <= 0)
                continue;
            budget[0]--;
            var piece = await RequestAsync(halves[i], from, to, token);
            halves[i] = Same(piece.Text, halves[i]) ? await PiecewiseAsync(halves[i], from, to, budget, token) : piece.Text;
        }
        return halves[0] + text[cut] + halves[1];
    }

    private static string _lastDetected = "en";

    private static async Task<Translation> RequestAsync(string text, string from, string to, CancellationToken token)
    {
        Exception? last = null;
        for (var i = 0; i < Backends.Length; i++)
        {
            var index = (_preferred + i) % Backends.Length;
            try
            {
                var result = await Backends[index](text, from, to, token);
                _preferred = index;
                return result;
            }
            catch (Exception ex) when (ex is TranslateException or HttpRequestException or JsonException or InvalidOperationException or IndexOutOfRangeException
                                       || (ex is TaskCanceledException && !token.IsCancellationRequested))
            {
                last = ex; // limited, down or changed: try the other one
            }
        }
        throw last!;
    }

    private static async Task<HttpResponseMessage> PostAsync(string url, string text, CancellationToken token)
    {
        using var body = new FormUrlEncodedContent(new[] { new KeyValuePair<string, string>("q", text) });
        var response = await Http.PostAsync(url, body, token);
        if ((int)response.StatusCode == 429)
        {
            response.Dispose();
            throw new TranslateException("Google is limiting requests for now. Try again in a minute.");
        }
        if (!response.IsSuccessStatusCode)
        {
            var code = (int)response.StatusCode;
            response.Dispose();
            throw new TranslateException($"Google returned error {code}.");
        }
        return response;
    }

    /// <summary>
    /// The endpoint of Google's own Chrome extension. Answers ["text"] for a given source language,
    /// or [["text","detected"]] for auto.
    /// </summary>
    private static async Task<Translation> ChromeExtensionAsync(string text, string from, string to, CancellationToken token)
    {
        var url = $"https://translate.googleapis.com/translate_a/t?client=dict-chrome-ex&sl={from}&tl={to}";
        using var response = await PostAsync(url, text, token);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        var first = json.RootElement[0];
        string? translated;
        var detected = from;
        if (first.ValueKind == JsonValueKind.Array)
        {
            translated = first[0].GetString();
            if (first.GetArrayLength() > 1)
                detected = first[1].GetString() ?? from;
        }
        else
        {
            translated = first.GetString();
        }
        if (string.IsNullOrWhiteSpace(translated))
            throw new TranslateException("Google returned an empty translation.");
        // This endpoint is made for web pages and escapes &, <, > and quotes.
        return new Translation(System.Net.WebUtility.HtmlDecode(translated).Trim(), detected, to);
    }

    /// <summary>The classic "gtx" endpoint: {"sentences":[{"trans":…}],"src":…} with dj=1.</summary>
    private static async Task<Translation> GtxAsync(string text, string from, string to, CancellationToken token)
    {
        var url = $"https://translate.googleapis.com/translate_a/single?client=gtx&sl={from}&tl={to}&dt=t&dj=1&ie=UTF-8&oe=UTF-8";
        using var response = await PostAsync(url, text, token);
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var json = await JsonDocument.ParseAsync(stream, cancellationToken: token);
        var root = json.RootElement;
        var result = new StringBuilder();
        if (root.TryGetProperty("sentences", out var sentences))
        {
            foreach (var sentence in sentences.EnumerateArray())
            {
                if (sentence.TryGetProperty("trans", out var trans))
                    result.Append(trans.GetString());
            }
        }
        var detected = root.TryGetProperty("src", out var src) ? src.GetString() ?? from : from;
        if (result.Length == 0)
            throw new TranslateException("Google returned an empty translation.");
        return new Translation(result.ToString().Trim(), detected, to);
    }
}

/// <param name="retry">Worth trying another model or endpoint (busy, limited), as opposed to a bad key.</param>
internal sealed class TranslateException(string message, bool retry = false) : Exception(message)
{
    public bool Retry { get; } = retry;
}
