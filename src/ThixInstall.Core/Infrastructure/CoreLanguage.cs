using System.Globalization;

namespace ThixInstall.Core.Infrastructure;

/// <summary>
/// The texts of the core library that reach a person (a business exception, a status text), in German and English (MatDesign docs/LANGUAGES.md). The program chooses the
/// language once at its start (MatDesktop's <c>MatLanguage.Apply</c> sets the UI culture of the process); this library has no MatDesktop and reads the same culture, so both decide the same.
/// Every file of the core library has <c>T</c> and <c>F</c> (a global static using in the project).
/// </summary>
public static class CoreLanguage
{
    /// <summary>True when the program speaks German: the UI culture of the process first (MatDesktop 0.6.1), so work begun on a thread before the choice speaks it too.</summary>
    public static bool IsGerman => Request.Value is { } language
        ? language == "de"
        : (CultureInfo.DefaultThreadCurrentUICulture ?? CultureInfo.CurrentUICulture).TwoLetterISOLanguageName.Equals("de", StringComparison.OrdinalIgnoreCase);

    private static readonly AsyncLocal<string?> Request = new();

    /// <summary>
    /// The language of one request of the app to the service ("de"/"en"; anything else: the process's own). The service runs as LocalSystem in the language of the system;
    /// the messages of a request go back to the app in the app's language. It flows with the request's async work and ends with it.
    /// </summary>
    public static void UseForRequest(string? language) => Request.Value = language is "de" or "en" ? language : null;

    /// <summary>A text in the language in force, German first.</summary>
    public static string T(string de, string en) => IsGerman ? de : en;

    /// <summary>A text with values (<c>{0}</c>), formatted in the culture in force.</summary>
    public static string F(string de, string en, params object?[] values) => string.Format(CultureInfo.DefaultThreadCurrentCulture ?? CultureInfo.CurrentCulture, T(de, en), values);
}
