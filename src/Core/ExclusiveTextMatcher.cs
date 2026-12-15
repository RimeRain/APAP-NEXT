using System;
using System.Collections.Generic;

namespace ApapNext.Core;

public static class ExclusiveTextMatcher
{
    public static bool Matches(
        string? observedText,
        IReadOnlyList<string> includePhrases,
        IReadOnlyList<string>? excludePhrases = null)
    {
        if (string.IsNullOrWhiteSpace(observedText))
            return false;

        if (excludePhrases is not null)
        {
            for (var i = 0; i < excludePhrases.Count; i++)
            {
                var ex = excludePhrases[i];
                if (!string.IsNullOrEmpty(ex) &&
                    observedText.Contains(ex, StringComparison.OrdinalIgnoreCase))
                    return false;
            }
        }

        for (var i = 0; i < includePhrases.Count; i++)
        {
            var inc = includePhrases[i];
            if (!string.IsNullOrEmpty(inc) &&
                observedText.Contains(inc, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
