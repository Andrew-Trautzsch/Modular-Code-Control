using System.Text.RegularExpressions;

namespace Mcc.Evaluation.Guided;

/// <summary>
/// Finds what a proposal copied from the practice tests (ADR-0011, revised): phrases, quoted code, dates, and people's
/// names. Instructions that repeat a test's answer do well on that test without being better. It looks for exact copies
/// only, so an example that was reworded still gets through; the final-check tests are the safeguard against those.
/// </summary>
public static partial class CopiedText
{
    /// <summary>This many words in a row, the same as in a test, are a copy and not a coincidence.</summary>
    public const int PhraseWords = 5;

    /// <summary>Quoted code is more telling, so fewer words are enough.</summary>
    public const int CodeWords = 3;

    private static readonly HashSet<string> Calendar = new(StringComparer.OrdinalIgnoreCase)
    {
        "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday", "January", "February", "March", "April", "May", "June", "July",
        "August", "September", "October", "November", "December", "Mon", "Tue", "Tues", "Wed", "Thu", "Thurs", "Fri", "Sat", "Sun", "Jan", "Feb", "Mar",
        "Apr", "Jun", "Jul", "Aug", "Sep", "Sept", "Oct", "Nov", "Dec",
    };

    /// <summary>What was copied, at most one line per test, as a reason to refuse the proposal.</summary>
    /// <param name="proposed">The new instructions.</param>
    /// <param name="known">The current instructions and the owner's words: what's in there isn't copied from a test.</param>
    /// <param name="tests">The practice tests only: a refusal is shown to the improver, which may not learn about the others.</param>
    public static IEnumerable<string> Find(string proposed, string known, IReadOnlyCollection<GuidedTest> tests)
    {
        var (said, before) = (Phrases(proposed, PhraseWords).ToHashSet(StringComparer.Ordinal), Phrases(known, PhraseWords).ToHashSet(StringComparer.Ordinal));
        var code = InlineCode().Matches(proposed).Select(m => m.Groups[1].Value).Where(c => Words(c).Count >= CodeWords).Distinct(StringComparer.Ordinal).ToList();

        // A word that is also written in lower case somewhere is an ordinary word that started a sentence, not a name.
        var ordinary = Word().Matches(string.Join('\n', tests.Select(t => t.Task).Append(proposed).Append(known))).Select(m => m.Value)
            .Where(w => char.IsLower(w[0])).ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var test in tests)
        {
            var history = test.History ?? [];
            var contents = test.AllFiles().Select(f => f.Content).ToList();
            var situation = contents.Append(test.Task).Concat(history.Select(h => h.Message)).ToList();

            var copied = situation.SelectMany(t => Phrases(t, PhraseWords))
                // Expectations share ordinary wording with the goals, so from them only phrases with a number count.
                .Concat(test.Expectations.SelectMany(e => Phrases(e.Text, PhraseWords)).Where(p => p.Any(char.IsAsciiDigit)))
                .FirstOrDefault(p => said.Contains(p) && !before.Contains(p));
            copied ??= code.FirstOrDefault(c => !Same(known, c) && contents.Any(f => Same(f, c)));
            copied ??= situation.SelectMany(t => Date().Matches(t).Select(m => m.Value)).Concat(history.Select(h => h.Date))
                .FirstOrDefault(d => proposed.Contains(d, StringComparison.Ordinal) && !known.Contains(d, StringComparison.Ordinal));
            copied ??= Name().Matches(test.Task).Select(m => m.Value)
                .FirstOrDefault(n => !Calendar.Contains(n) && !ordinary.Contains(n) && HasWord(proposed, n) && !HasWord(known, n));
            if (copied is not null)
            {
                yield return $"the new SKILL.md repeats '{copied}' from a test; examples must be made up, about something none of the tests are about";
            }
        }
    }

    private static List<string> Words(string text) => [.. Word().Matches(text).Select(m => m.Value.ToLowerInvariant())];

    private static IEnumerable<string> Phrases(string text, int length)
    {
        var words = Words(text);
        for (var i = 0; i + length <= words.Count; i++)
        {
            yield return string.Join(' ', words.GetRange(i, length));
        }
    }

    /// <summary>Whether the text has this code, whatever the spacing.</summary>
    private static bool Same(string text, string code) =>
        Space().Replace(text, "").Contains(Space().Replace(code, ""), StringComparison.Ordinal);

    private static bool HasWord(string text, string word) => Word().Matches(text).Any(m => m.Value == word);

    [GeneratedRegex(@"[\p{L}\p{N}_]+")]
    private static partial Regex Word();

    [GeneratedRegex(@"(?<![`])`([^`\n]+)`(?!`)")]
    private static partial Regex InlineCode();

    [GeneratedRegex(@"\b\d{4}-\d{2}-\d{2}\b")]
    private static partial Regex Date();

    [GeneratedRegex(@"\b\p{Lu}\p{Ll}{2,}\b")]
    private static partial Regex Name();

    [GeneratedRegex(@"\s+")]
    private static partial Regex Space();
}
