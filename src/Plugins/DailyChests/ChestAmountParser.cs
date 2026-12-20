using Apap.Core;

namespace Apap.Plugins.DailyChests;

public static class ChestAmountParser
{
    internal static bool ValidHeights(int minHeight, int nativeHeight) => minHeight >= 1080 && nativeHeight >= 1080;

    public static int? ParseYuniAmount(IReadOnlyList<TextHit> hits)
    {
        int? result = null;
        foreach (var hit in hits)
        {
            if (ParseLine(hit.Text) is not { } value) continue;
            if (result.HasValue && result != value) return null;
            result = value;
        }
        return result;
    }

    private static int? ParseLine(ReadOnlySpan<char> text)
    {
        text = text.Trim();
        if (!text.IsEmpty && text[0] is 'x' or 'X' or '×' or '+') text = text[1..];
        int value = 0, group = 0;
        bool comma = false;
        foreach (char ch in text)
        {
            if (char.IsWhiteSpace(ch)) continue;
            if (ch is ',' or '\uFF0C')
            {
                if (group is < 1 or > 3 || comma && group != 3) return null;
                group = 0;
                comma = true;
                continue;
            }
            int digit = ch switch
            {
                'O' or 'o' => 0,
                'l' or 'I' => 1,
                >= '0' and <= '9' => ch - '0',
                >= '\uFF10' and <= '\uFF19' => ch - '\uFF10',
                _ => -1
            };
            if (digit < 0) return null;
            value = value * 10 + digit;
            if (value > 999999) return null;
            group++;
        }
        return value > 0 && (!comma || group == 3) ? value : null;
    }
}
