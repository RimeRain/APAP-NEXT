namespace APAPNext.Core.Screen;

public enum EscapeAction { Close, Blank, Escape }
public sealed record EscapeStep(EscapeAction Action, ScreenArea? Area = null);
public sealed record TextRegion(ScreenArea Area, string Text);

// One instance per unknown popup. Re-evaluate candidates after each attempt.
public sealed class PopupEscapePolicy(IEnumerable<string> dangerWords, int maxSteps = 3)
{
    private readonly string[] words = dangerWords.Where(w => !string.IsNullOrWhiteSpace(w)).ToArray();
    private int stage;
    private int attempts;

    public EscapeStep? Next(IEnumerable<ScreenArea> closeButtons, IEnumerable<ScreenArea> safeBlanks,
        IReadOnlyList<TextRegion>? text)
    {
        if (attempts >= maxSteps || stage >= 3) return null;
        // Missing OCR or risk vocabulary cannot establish click safety.
        bool Safe(ScreenArea area) => area.Valid && words.Length > 0 && text != null && !text.Any(t =>
            (!t.Area.Valid || area.Intersects(t.Area)) && words.Any(w => t.Text.Contains(w, StringComparison.OrdinalIgnoreCase)));
        attempts++;
        if (stage == 0)
        {
            stage++;
            foreach (var area in closeButtons)
                if (Safe(area)) return new(EscapeAction.Close, area);
        }
        if (stage == 1)
        {
            stage++;
            foreach (var area in safeBlanks)
                if (Safe(area)) return new(EscapeAction.Blank, area);
        }
        stage++;
        return new(EscapeAction.Escape);
    }
}
