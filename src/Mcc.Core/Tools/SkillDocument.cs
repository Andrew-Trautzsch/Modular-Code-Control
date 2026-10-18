using Mcc.Core.Validation;
using YamlDotNet.Core;
using YamlDotNet.Serialization;

namespace Mcc.Core.Tools;

/// <summary>
/// A tool's <c>SKILL.md</c>, in Agent Skills format: YAML frontmatter between <c>---</c> lines with at least
/// <c>name</c> and <c>description</c>, followed by the markdown instructions given to the agent.
/// </summary>
/// <example>
/// <code>
/// ---
/// name: security-review
/// description: Reviews a diff for common security issues.
/// ---
/// # Security review
/// ...
/// </code>
/// </example>
public sealed record SkillDocument
{
    /// <summary>Agent Skills caps descriptions at this length.</summary>
    public const int MaxDescriptionLength = 1024;

    private static readonly IDeserializer FrontmatterDeserializer = new DeserializerBuilder().Build();

    public required string Name { get; init; }

    public required string Description { get; init; }

    /// <summary>The instructions after the frontmatter, trimmed.</summary>
    public required string Body { get; init; }

    /// <summary>
    /// Parses the document. Other frontmatter keys (e.g. <c>license</c>, <c>allowed-tools</c>) are allowed and
    /// ignored, since Agent Skills defines more fields than MCC uses.
    /// </summary>
    public static ParseResult<SkillDocument> Parse(string text)
    {
        var lines = text.TrimStart('﻿').Replace("\r\n", "\n").Split('\n');
        if (lines[0].TrimEnd() != "---")
        {
            return ParseResult<SkillDocument>.Failure("must start with a '---' frontmatter block containing name and description");
        }

        var close = Array.FindIndex(lines, 1, line => line.TrimEnd() == "---");
        if (close < 0)
        {
            return ParseResult<SkillDocument>.Failure("frontmatter is not closed with a '---' line");
        }

        var frontmatter = string.Join('\n', lines[1..close]);
        var body = string.Join('\n', lines[(close + 1)..]).Trim();

        Dictionary<string, object?>? fields;
        try
        {
            fields = FrontmatterDeserializer.Deserialize<Dictionary<string, object?>?>(frontmatter);
        }
        catch (YamlException ex)
        {
            return ParseResult<SkillDocument>.Failure($"frontmatter is not valid YAML: {ex.InnerException?.Message ?? ex.Message}");
        }

        var name = fields?.GetValueOrDefault("name") as string ?? "";
        var description = fields?.GetValueOrDefault("description") as string ?? "";

        var v = new Validator();
        v.Required(name, "name");
        if (v.Required(description, "description"))
        {
            v.Check(description.Length <= MaxDescriptionLength, "description", $"must be at most {MaxDescriptionLength} characters");
        }

        v.Check(body.Length > 0, "body", "has no instructions after the frontmatter");

        return v.Result(new SkillDocument { Name = name.Trim(), Description = description.Trim(), Body = body });
    }
}
