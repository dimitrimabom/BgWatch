using System.Globalization;

namespace BgWatch;

/// <summary>Traductions : français si Windows est en français, anglais sinon.</summary>
internal static class L
{
    public static readonly bool Fr = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr";

    public static readonly CultureInfo Culture = CultureInfo.GetCultureInfo(Fr ? "fr-FR" : "en-US");

    /// <summary>Choisit le texte selon la langue de Windows.</summary>
    public static string T(string fr, string en) => Fr ? fr : en;
}
