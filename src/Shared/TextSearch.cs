using System.Globalization;
using System.Text;

namespace BeRdp;

/// <summary>
/// Finds names the way people type them: "ömer", "ÖMER" and "omer" are the same, and so are the four letters i of the
/// Turkish alphabet. The server and the desktop application use this file together.
/// </summary>
internal static class TextSearch
{
    public static bool Contains(string? text, string? search) =>
        text is not null && search is not null && Fold(text).Contains(Fold(search), StringComparison.Ordinal);

    private static string Fold(string text) => string.Concat(text.Normalize(NormalizationForm.FormD)
        .Where(letter => CharUnicodeInfo.GetUnicodeCategory(letter) != UnicodeCategory.NonSpacingMark)
        .Select(letter => letter == 'ı' ? 'i' : char.ToLowerInvariant(letter)));
}
