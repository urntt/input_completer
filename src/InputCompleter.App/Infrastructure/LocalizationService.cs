using System.Globalization;
using System.Windows;

namespace InputCompleter.App.Infrastructure;

internal static class LocalizationService
{
    private const string ChineseCulture = "zh-CN";
    private const string EnglishCulture = "en-US";
    private static readonly string CulturePreferenceFile = Path.Combine(AppPaths.Root, "ui-culture.txt");
    private static string activeCulture = string.Empty;

    public static event EventHandler? LanguageChanged;

    public static string CurrentCulture => string.IsNullOrEmpty(activeCulture)
        ? NormalizeCulture(CultureInfo.CurrentUICulture.Name)
        : activeCulture;

    public static void ApplySavedOrSystemLanguage()
    {
        string? savedCulture = TryReadSavedCulture();
        string culture = savedCulture ?? NormalizeCulture(CultureInfo.CurrentUICulture.Name);
        ApplyCore(culture, persist: false);
    }

    public static void Apply(string culture) => ApplyCore(culture, persist: true);

    public static string GetString(string resourceKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceKey);
        return System.Windows.Application.Current?.TryFindResource(resourceKey) as string ?? resourceKey;
    }

    public static string Format(string resourceKey, params object?[] arguments) =>
        string.Format(CultureInfo.GetCultureInfo(CurrentCulture), GetString(resourceKey), arguments);

    private static void ApplyCore(string culture, bool persist)
    {
        string normalized = NormalizeCulture(culture);
        CultureInfo cultureInfo = CultureInfo.GetCultureInfo(normalized);
        CultureInfo.CurrentUICulture = cultureInfo;
        CultureInfo.DefaultThreadCurrentUICulture = cultureInfo;

        ResourceDictionary? resources = System.Windows.Application.Current?.Resources;
        if (resources is not null)
        {
            var dictionary = new ResourceDictionary
            {
                Source = new Uri($"Resources/Strings.{normalized}.xaml", UriKind.Relative),
            };
            ResourceDictionary? previous = resources.MergedDictionaries.FirstOrDefault(
                static item => item.Source?.OriginalString.Contains("Strings.", StringComparison.OrdinalIgnoreCase) == true);
            if (previous is not null)
            {
                resources.MergedDictionaries.Remove(previous);
            }

            resources.MergedDictionaries.Insert(0, dictionary);
        }

        bool changed = !string.Equals(activeCulture, normalized, StringComparison.Ordinal);
        activeCulture = normalized;
        if (persist)
        {
            TrySaveCulture(normalized);
        }

        if (changed)
        {
            LanguageChanged?.Invoke(null, EventArgs.Empty);
        }
    }

    private static string NormalizeCulture(string? culture) =>
        culture?.StartsWith("zh", StringComparison.OrdinalIgnoreCase) == true ? ChineseCulture : EnglishCulture;

    private static string? TryReadSavedCulture()
    {
        try
        {
            if (!File.Exists(CulturePreferenceFile))
            {
                return null;
            }

            string value = File.ReadAllText(CulturePreferenceFile).Trim();
            return string.Equals(value, ChineseCulture, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, EnglishCulture, StringComparison.OrdinalIgnoreCase)
                ? value
                : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TrySaveCulture(string culture)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.Root);
            File.WriteAllText(CulturePreferenceFile, culture);
        }
        catch (IOException)
        {
            // The active language still applies for this session when persistence is unavailable.
        }
        catch (UnauthorizedAccessException)
        {
            // The active language still applies for this session when persistence is unavailable.
        }
    }
}
