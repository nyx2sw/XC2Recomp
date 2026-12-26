using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace XC2.Core;

/// <summary>
/// The launcher's language. Its texts are written in Portuguese; ui/i18n/*.json hold the other languages, one entry a
/// sentence, for the page (i18n.js) and for the few windows Windows itself draws. "auto" is the display language of
/// Windows, and English when the launcher does not speak it.
/// </summary>
public static class Lang
{
    public static readonly string[] Known = ["pt", "en", "es", "fr", "de", "it", "ja"];
    /// <summary>Display.language of Xenoblade 2 for each; Portuguese is a translation pack over the game's English.</summary>
    static readonly Dictionary<string, string> Game = new() { ["en"] = "1", ["es"] = "5", ["fr"] = "2", ["de"] = "3", ["it"] = "4", ["ja"] = "0" };

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Current switch { "pt" => "pt-BR", "en" => "en-US", "es" => "es-ES", "fr" => "fr-FR", "de" => "de-DE", "it" => "it-IT", _ => "ja-JP" });
    /// <summary>Day and time as each language writes them.</summary>
    public static string DateTime => Culture.DateTimeFormat.ShortDatePattern + " \\· " + Culture.DateTimeFormat.ShortTimePattern;

    public static Func<string, Stream?>? Open;
    public static string Current { get; private set; } = "pt";
    static Dictionary<string, string> dict = [];

    public static string Normalize(string? choice) => choice != null && Known.Contains(choice) ? choice : "auto";

    /// <summary>The first language of the list, in the person's order, that the launcher speaks.</summary>
    public static string Pick(IEnumerable<string> preferred)
    {
        foreach (var name in preferred)
        {
            var two = name.Split('-', '_')[0].ToLowerInvariant();
            if (Known.Contains(two)) return two;
        }
        return "en";
    }

    public static string Resolve(string? choice)
    {
        choice = Normalize(choice);
        return choice != "auto" ? choice : Pick(SystemLanguages());
    }

    public static void Use(string? choice)
    {
        Current = Resolve(choice);
        dict = Load(Current);
    }

    public static Dictionary<string, string> Load(string lang)
    {
        if (lang == "pt") return [];
        try
        {
            using var s = Open?.Invoke($"ui/i18n/{lang}.json");
            if (s != null) return JsonSerializer.Deserialize<Dictionary<string, string>>(s) ?? [];
        }
        catch (Exception ex) { LauncherLog.Write($"language {lang}: {ex.Message}"); }
        return [];
    }

    public static string T(string text)
    {
        if (dict.TryGetValue(text, out var found)) return found;
        foreach (var (from, to) in dict)
        {
            if (!from.Contains("{0}")) continue;
            var names = new List<string>();
            var re = "^" + Regex.Replace(Regex.Escape(from), @"\\\{(\d)}", m => { names.Add(m.Groups[1].Value); return "(.+?)"; }) + "$";
            var hit = Regex.Match(text, re, RegexOptions.Singleline);
            if (hit.Success) return Regex.Replace(to, @"\{(\d)\}", m => hit.Groups[names.IndexOf(m.Groups[1].Value) + 1].Value);
        }
        return text;
    }

    /// <summary>What the page needs before it is drawn.</summary>
    public static string PageScript(string? choice) =>
        "window.__i18n=" + JsonSerializer.Serialize(new { lang = Current, choice = Normalize(choice), dict }) + ";";

    public static object Message() => new { t = "lang", lang = Current, dict };

    public static string? GameLanguage(string lang) => Game.GetValueOrDefault(lang);

    static IEnumerable<string> SystemLanguages()
    {
        if (Environment.GetEnvironmentVariable("XC2_LAUNCHER_LANG") is { Length: > 0 } forced) return forced.Split(',');
        if (OperatingSystem.IsWindows())
        {
            try
            {
                uint count = 0, size = 0;
                const uint names = 8; // MUI_LANGUAGE_NAME
                if (GetUserPreferredUILanguages(names, out count, null, ref size) && size > 1)
                {
                    var buffer = new char[size];
                    if (GetUserPreferredUILanguages(names, out count, buffer, ref size))
                        return new string(buffer).Split('\0', StringSplitOptions.RemoveEmptyEntries);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
        }
        return [CultureInfo.CurrentUICulture.Name];
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool GetUserPreferredUILanguages(uint flags, out uint count, [Out] char[]? buffer, ref uint size);
}
