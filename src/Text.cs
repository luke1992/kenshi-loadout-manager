using System.Globalization;

namespace LoadoutManager;

/// <summary>
/// The mod's texts, in English whatever the game's language: they do not go through the game's catalog, which would translate only some.
/// </summary>
static class Text
{
    /// <summary>
    /// <paramref name="text"/> with its places {1}, {2}... filled.
    /// </summary>
    public static string Of(string text, params ReadOnlySpan<object?> parts)
    {
        for (int i = 0; i < parts.Length; i++) text = text.Replace($"{{{i + 1}}}", Convert.ToString(parts[i], CultureInfo.InvariantCulture));

        return text;
    }
}
