using System.Globalization;

namespace BgWatch;

/// <summary>Traductions : français si Windows est en français, anglais sinon.</summary>
internal static class L
{
    /// <summary>Langue choisie au démarrage selon Windows ; les tests la fixent eux-mêmes (la machine peut être en anglais).</summary>
    public static bool Fr { get; internal set; } = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "fr";

    public static CultureInfo Culture => CultureInfo.GetCultureInfo(Fr ? "fr-FR" : "en-US");

    /// <summary>Choisit le texte selon la langue de Windows.</summary>
    public static string T(string fr, string en) => Fr ? fr : en;
}
