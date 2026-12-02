namespace MultiServerSync.Core;

/// <summary>
/// Набрано не в той раскладке: «тпштч» ↔ «nginx», «*юсщта» ↔ «*.conf». Перевод по положению клавиш
/// ЙЦУКЕН ↔ QWERTY. Звёздочка и «?» остаются собой: это знаки маски.
/// </summary>
public static class KeyboardLayout
{
    private const string En = "`qwertyuiop[]asdfghjkl;'zxcvbnm,./~QWERTYUIOP{}ASDFGHJKL:\"ZXCVBNM<>";
    private const string Ru = "ёйцукенгшщзхъфывапролджэячсмитьбю.ЁЙЦУКЕНГШЩЗХЪФЫВАПРОЛДЖЭЯЧСМИТЬБЮ";

    /// <summary>
    /// Тот же текст в другой раскладке: есть кириллица — в английскую, иначе есть латиница — в русскую.
    /// null — переводить нечего (нет букв или вышло то же самое).
    /// </summary>
    public static string? Swap(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var toEn = text.Any(c => c is >= 'а' and <= 'я' or >= 'А' and <= 'Я' or 'ё' or 'Ё');
        var toRu = !toEn && text.Any(c => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z');

        if (!toEn && !toRu)
        {
            return null;
        }

        var (from, to) = toEn ? (Ru, En) : (En, Ru);
        var swapped = new string(text.Select(c => from.IndexOf(c) is var i and >= 0 ? to[i] : c).ToArray());

        return swapped == text ? null : swapped;
    }
}
