using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Windows.ApplicationModel.Resources;
using WattCost.Core;

namespace WattCost.App.Services;

/// <summary>Reads text from the .resw files.</summary>
internal sealed class AppText : IText
{
    private readonly ResourceLoader _loader = new();
    private readonly ConcurrentDictionary<string, string> _cache = new();

    public AppText(string language)
    {
        var name = language.Length > 0 ? language : CultureInfo.CurrentUICulture.Name;
        IsArabic = name.StartsWith("ar", StringComparison.OrdinalIgnoreCase);
        Culture = IsArabic ? TextFormat.Arabic
            : CultureInfo.CurrentCulture.TwoLetterISOLanguageName == "en" ? CultureInfo.CurrentCulture : CultureInfo.GetCultureInfo("en-US");
    }

    public bool IsArabic { get; }

    public CultureInfo Culture { get; }

    public string this[string key] => _cache.GetOrAdd(key, k => _loader.GetString(k) is { Length: > 0 } s ? s : k);
}
