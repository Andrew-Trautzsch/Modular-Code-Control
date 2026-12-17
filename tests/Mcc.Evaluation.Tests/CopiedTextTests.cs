using Mcc.Evaluation.Guided;

namespace Mcc.Evaluation.Tests;

/// <summary>The improver may learn from the practice tests, not copy them. Modelled on what it copied in the first three sessions.</summary>
public class CopiedTextTests
{
    private const string Known = "Find bugs in `total()`. Use `i <= items.Count - 1`. Say what must be done before the next meeting.";

    private static readonly GuidedTest Meeting = new("t1", "g1", "Two actions", "Sync 2026-12-15. Next meeting Friday.\n- Kim: draft the offer, 3h\n- Review the figures. Nothing else.",
        [], [], [new Expectation("e1", "Says which items must be done before the next meeting.", ExpectationCheck.Judge)]);

    private static readonly GuidedTest Code = new("t2", "g1", "Discount", "Review this change.", [new TestFile("cart.js", "return 0;\n")],
        [new TestFile("cart.js", "function applyDiscount(sum, pct) {\n  return sum - sum * pct;\n}\n")],
        [new Expectation("e1", "Traces a fixed 10 coupon then a 20 percent coupon.", ExpectationCheck.Judge)],
        [new PastCommit("Prepare totals loop for batching", "2026-02-09", [new TestFile("cart.js", "return 1;\n")])]);

    private static string[] Find(string added) => [.. CopiedText.Find(Known + "\n" + added, Known, [Meeting, Code])];

    [Theory]
    [InlineData("e.g. \"introduced in 'Prepare totals loop for batching'\"", "prepare totals loop for batching")]
    [InlineData("Quote it in full (e.g. `return sum - sum*pct`).", "return sum - sum*pct")]
    [InlineData("e.g. a fixed 10 coupon then a 20 percent coupon", "a fixed 10 coupon then")]
    [InlineData("{\"owner\": \"Kim\", \"due\": null}", "Kim")]
    [InlineData("e.g. (2026-02-09)", "2026-02-09")]
    public void Phrases_code_names_and_dates_from_a_test_are_found(string added, string copied) =>
        Assert.Contains($"repeats '{copied}' from a test", Assert.Single(Find(added)), StringComparison.Ordinal);

    [Theory]
    [InlineData("Say which items must be done before the next meeting.")] // the wording of a goal, not of a situation
    [InlineData("Use `total()` and `i <= items.Count - 1`.")] // was there already
    [InlineData("Resolve \"Friday\" against the meeting's date. Review every figure, then review the owners. Nothing is optional; leave nothing out.")] // ordinary words
    [InlineData("Return the discount as a percentage of the sum.")]
    [InlineData("{\"owner\": \"Priya\", \"due\": \"2031-05-06\"}")] // made up
    public void Ordinary_wording_and_made_up_examples_are_fine(string added) => Assert.Empty(Find(added));

    [Fact]
    public void A_proposal_that_copies_is_refused()
    {
        const string skill = "---\nname: plan\n---\n\nWrite a plan.\n";
        Assert.Contains("repeats 'Kim'", Assert.Single(GuidedPrompts.CheckRules(skill, skill + "E.g. Kim writes it.\n", new GuidedRequest("Name owners."), [Meeting])), StringComparison.Ordinal);
        Assert.Empty(GuidedPrompts.CheckRules(skill, skill + "E.g. Kim writes it.\n", new GuidedRequest("Name owners, like Kim."), [Meeting]));
    }
}
