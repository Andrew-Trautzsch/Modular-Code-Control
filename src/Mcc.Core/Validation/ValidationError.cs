namespace Mcc.Core.Validation;

/// <summary>One problem found while parsing or validating a config, manifest, or tool output.</summary>
/// <param name="Path">Where the problem is, e.g. <c>cars[0].steps[1].parallel[0].after</c>. Empty for whole-document errors.</param>
/// <param name="Message">What is wrong, written for the person fixing the file.</param>
public sealed record ValidationError(string Path, string Message)
{
    public override string ToString() => string.IsNullOrEmpty(Path) ? Message : $"{Path}: {Message}";
}
