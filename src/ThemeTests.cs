using System;
using System.Drawing;
using System.Linq;

namespace VrOptimizer
{
    // Самопроверка цветов: акцент, который сливается с карточкой, для текста и тонких линий становится заметнее
    static class ThemeTests
    {
        public static void Run(Action<bool, string> check)
        {
            Color card = Ui.Hex("#2B2B2B"), blue = Ui.Hex("#4CC2FF");
            check(Math.Abs(Theme.Contrast(Color.Black, Color.White) - 21) < 0.01 && Theme.Contrast(card, card) == 1, "theme: contrast is counted the WCAG way");
            check(Theme.InkFor(blue, card, Color.White) == blue, "theme: a bright accent is used for text as it is");

            // серый и чёрный акцент Windows, тёмно-синий, тёмно-красный
            var dark = new[] { "#595959", "#3F3F3F", "#000000", "#00005C", "#6E0811" }.Select(Ui.Hex).ToArray();
            var bad = dark.Where(c => { var ink = Theme.InkFor(c, card, Color.White); return ink == c || Theme.Contrast(ink, card) < 4.5; }).ToList();
            check(bad.Count == 0, "theme: a dark accent gets lighter for text until it can be read (" + bad.Count + " unreadable)");

            Color light = Ui.Hex("#F3F3F3"), yellow = Theme.InkFor(Ui.Hex("#FCE100"), light, Color.Black);
            check(Theme.Contrast(yellow, light) >= 4.5, "theme: on a light card a pale accent gets darker (" + ColorTranslator.ToHtml(yellow) + ")");
            check(Theme.AccentInk == Theme.Text || Theme.Contrast(Theme.AccentInk, Theme.Card) >= 4.5,
                  "theme: headings in the accent color can be read on this PC (" + ColorTranslator.ToHtml(Theme.Accent) + " -> " + ColorTranslator.ToHtml(Theme.AccentInk) + ")");
        }
    }
}
