namespace BonzoBuddo.Helpers;

/// <summary>
///     Basic profanity blocklist used by legacy form validation.
/// </summary>
public static class IllegalPhrases
{
    public static string[] CussWords()
    {
        return new[]
        {
            "ass",
            "asshole",
            "bastard",
            "bitch",
            "cock",
            "cunt",
            "damn",
            "dick",
            "fuck",
            "motherfucker",
            "piss",
            "prick",
            "shit",
            "slut",
            "whore"
        };
    }
}
