using System.Text;

namespace AISwitcher;

internal static class PinyinIndex
{
    private static readonly Lazy<Dictionary<char, string>> Syllables = new(Load);

    private static Dictionary<char, string> Load()
    {
        using var reader = new StreamReader(typeof(PinyinIndex).Assembly.GetManifestResourceStream("AISwitcher.pinyin.txt")!, Encoding.UTF8);
        var result = new Dictionary<char, string>();
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith('#')) continue;
            int separator = line.IndexOf(' ');
            string syllable = line[..separator];
            foreach (char ch in line.AsSpan(separator + 1)) result.Add(ch, syllable);
        }
        return result;
    }

    private static bool IsHan(char ch) => ch is >= '\u3400' and <= '\u9fff';

    internal static (string Full, string Initials) Keys(string normalized)
    {
        if (!normalized.Any(IsHan)) return (normalized, normalized);
        var full = new StringBuilder(normalized.Length * 3);
        var initials = new StringBuilder(normalized.Length);
        for (int i = 0; i < normalized.Length; i++)
        {
            char ch = normalized[i];
            char previous = i > 0 ? normalized[i - 1] : '\0';
            char next = i + 1 < normalized.Length ? normalized[i + 1] : '\0';
            string? syllable = (previous, ch, next) switch
            {
                ('音', '乐', _) or ('音', '樂', _) => "YUE",
                (_, '重', '启' or '装' or '命' or '置' or '复') => "CHONG",
                ('银', '行', _) => "HANG",
                _ => IsHan(ch) ? Syllables.Value.GetValueOrDefault(ch) : null
            };
            if (syllable == null) full.Append(ch);
            else full.Append(syllable);
            initials.Append(syllable == null ? ch : syllable[0]);
        }
        return (full.ToString(), initials.ToString());
    }

    internal static int Score(string name, string compact, string term, (string Full, string Initials) query)
    {
        if (!term.Any(char.IsAsciiLetter) || !compact.Any(IsHan)) return 0;
        var keys = Keys(compact);
        if (keys.Full == query.Full || keys.Initials == query.Initials) return 380;
        if (keys.Full.StartsWith(query.Full, StringComparison.Ordinal) || keys.Initials.StartsWith(query.Initials, StringComparison.Ordinal)) return 350;

        // 配合英文缩写查询，例如 VS计算器 → VSJSQ。
        string abbreviated = string.Concat(name.Where((ch, i) => IsHan(ch) || char.IsAsciiDigit(ch)
            || char.IsAsciiLetter(ch) && (i == 0 || !char.IsAsciiLetterOrDigit(name[i - 1])
                || char.IsUpper(ch) && (char.IsLower(name[i - 1]) || i + 1 < name.Length && char.IsLower(name[i + 1])))));
        if (abbreviated.Length > 0 && Keys(AppCatalog.Normalize(abbreviated)).Initials.StartsWith(query.Initials, StringComparison.Ordinal)) return 345;
        return keys.Full.Contains(query.Full, StringComparison.Ordinal) || keys.Initials.Contains(query.Initials, StringComparison.Ordinal) ? 245 : 0;
    }
}
