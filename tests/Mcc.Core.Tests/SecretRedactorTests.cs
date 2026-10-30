using Mcc.Core;
using Mcc.Core.Findings;
using Mcc.Core.Telemetry;

namespace Mcc.Core.Tests;

public class SecretRedactorTests
{
    // Fake credentials in the documented formats, built at runtime so this file doesn't look like a leaked secret.
    private static readonly string AnthropicKey = "sk-ant-" + "api03-" + new string('A', 40);
    private static readonly string OpenAiKey = "sk-proj-" + new string('b', 40);
    private static readonly string GitHubToken = "ghp_" + new string('C', 36);
    private static readonly string FineGrainedPat = "github_pat_" + new string('d', 60);
    private static readonly string AwsKey = "AKIA" + "IOSFODNN7EXAMPLE";
    private static readonly string GoogleKey = "AIza" + new string('e', 35);
    private static readonly string SlackToken = "xoxb-" + "1234567890-abcdefghij";
    private static readonly string StripeKey = "sk_live_" + new string('F', 24);
    private static readonly string Jwt = "eyJ" + new string('g', 20) + ".eyJ" + new string('h', 20) + "." + new string('i', 20);

    public static TheoryData<string, string> KnownFormats => new()
    {
        { AnthropicKey, "anthropic-key" },
        { OpenAiKey, "openai-key" },
        { GitHubToken, "github-token" },
        { FineGrainedPat, "github-token" },
        { AwsKey, "aws-key" },
        { GoogleKey, "google-key" },
        { SlackToken, "slack-token" },
        { StripeKey, "stripe-key" },
        { Jwt, "jwt" },
    };

    [Theory]
    [MemberData(nameof(KnownFormats))]
    public void Known_token_formats_are_redacted(string secret, string kind)
    {
        var redacted = SecretRedactor.Redact($"The key {secret} is hardcoded on line 4.");

        Assert.Equal($"The key [REDACTED:{kind}] is hardcoded on line 4.", redacted);
    }

    [Fact]
    public void Private_key_blocks_are_redacted_whole()
    {
        var text = "Found:\n-----BEGIN RSA PRIVATE KEY-----\nMIIEow" + new string('x', 200) + "\n-----END RSA PRIVATE KEY-----\nin config.";

        Assert.Equal("Found:\n[REDACTED:private-key]\nin config.", SecretRedactor.Redact(text));
    }

    [Fact]
    public void Truncated_private_key_is_still_redacted()
    {
        Assert.Equal("Key: [REDACTED:private-key]", SecretRedactor.Redact("Key: -----BEGIN PRIVATE KEY-----\nMIIEvQIBADAN"));
    }

    [Theory]
    [InlineData("password=hunter22", "password=[REDACTED:secret]")]
    [InlineData("const apiKey = \"abc123xyz789\";", "const apiKey = \"[REDACTED:secret]\";")]
    [InlineData("client_secret: 'q8w7e6r5t4'", "client_secret: '[REDACTED:secret]'")]
    [InlineData("Host=db;Password=SuperSecret1;Database=x", "Host=db;Password=[REDACTED:secret];Database=x")]
    [InlineData("AUTH_TOKEN=abcdef123456", "AUTH_TOKEN=[REDACTED:secret]")]
    public void Secret_looking_assignments_keep_the_name_and_hide_the_value(string text, string expected) =>
        Assert.Equal(expected, SecretRedactor.Redact(text));

    [Fact]
    public void Credentials_in_urls_are_redacted()
    {
        Assert.Equal(
            "postgres://admin:[REDACTED:secret]@db.internal:5432/app",
            SecretRedactor.Redact("postgres://admin:s3cr3tpw@db.internal:5432/app"));
    }

    [Theory]
    [InlineData("Commit 3169b376be7f163a68ec8bc1cd9e0b43a6ba1190 changed it.")]                       // SHA-1
    [InlineData("fingerprint a86bafcbd457b9a227d1bbc75a2b9e619c8cb204c2c18ab33ec135fbc1e56ff3")]      // SHA-256
    [InlineData("run 01a15170-80f7-789b-bdd4-736b8469aa7f")]                                           // UUID
    [InlineData("var token = request.Headers.GetToken();")]                                             // code, not a value
    [InlineData("apiKey = ${API_KEY}")]                                                                 // reference
    [InlineData("password: short")]                                                                     // too short
    [InlineData("The token is checked before use; a missing password returns 401.")]                  // prose
    [InlineData("https://github.com/acme/widgets")]                                                    // URL without credentials
    [InlineData("Already [REDACTED:secret] here: password=[REDACTED:secret]")]
    public void Ordinary_text_is_left_alone(string text) => Assert.Equal(text, SecretRedactor.Redact(text));

    [Fact]
    public void Null_and_empty_pass_through()
    {
        Assert.Null(SecretRedactor.Redact((string?)null));
        Assert.Equal("", SecretRedactor.Redact(""));
    }

    [Fact]
    public void Redacting_twice_changes_nothing_more()
    {
        var once = SecretRedactor.Redact($"key {AnthropicKey} and password=hunter22");

        Assert.Equal(once, SecretRedactor.Redact(once));
    }

    [Fact]
    public void Telemetry_findings_are_redacted_but_ids_and_hashes_are_not()
    {
        var finding = new Finding
        {
            FindingId = Guid.CreateVersion7(), RunId = Guid.CreateVersion7(), ToolRunId = Guid.CreateVersion7(),
            ToolId = "security-review", ToolVersion = "1.0.0", ToolContentHash = new string('a', 64),
            File = "src/config.js", LineStart = 3, LineEnd = 3, Severity = Severity.Critical,
            Category = "security.secrets", CategoryFamily = CategoryFamily.Security, Confidence = 0.95,
            Title = $"Hardcoded key {GitHubToken}", Message = $"`const token = \"{GitHubToken}\"` is committed.",
            SuggestedFix = "Read it from process.env.GITHUB_TOKEN.", Fingerprint = new string('f', 64), FingerprintVersion = 1, InDiff = true,
        };
        TelemetryEvent evt = new FindingCreated { InstanceId = "i", RunId = finding.RunId, Mode = RunMode.Local, Finding = finding };

        var redacted = (FindingCreated)TelemetryRedactor.Redact(evt);

        Assert.DoesNotContain(GitHubToken, redacted.Finding.Title, StringComparison.Ordinal);
        Assert.DoesNotContain(GitHubToken, redacted.Finding.Message, StringComparison.Ordinal);
        Assert.Equal("Read it from process.env.GITHUB_TOKEN.", redacted.Finding.SuggestedFix);
        Assert.Equal(finding.Fingerprint, redacted.Finding.Fingerprint);
        Assert.Equal(finding.ToolContentHash, redacted.Finding.ToolContentHash);
        Assert.Equal(evt.EventId, redacted.EventId);
    }

    [Fact]
    public void Validation_errors_and_run_errors_are_redacted()
    {
        TelemetryEvent completed = new ToolCompleted
        {
            InstanceId = "i", RunId = Guid.CreateVersion7(), Mode = RunMode.Local, ToolRunId = Guid.CreateVersion7(),
            Tool = new Tools.ToolVersionRef("t", "1.0.0", "h"), Stage = "s", DurationMs = 1, ExitStatus = ToolExitStatus.Error,
            ValidOutput = false, ValidationErrors = [$"claude reported error: invalid key {AnthropicKey}"],
        };
        TelemetryEvent failed = new RunCompleted
        {
            InstanceId = "i", RunId = Guid.CreateVersion7(), Mode = RunMode.Local, Status = RunStatus.Failed, DurationMs = 1,
            Error = $"auth failed for {AwsKey}",
        };

        Assert.DoesNotContain(AnthropicKey, ((ToolCompleted)TelemetryRedactor.Redact(completed)).ValidationErrors[0], StringComparison.Ordinal);
        Assert.Equal("auth failed for [REDACTED:aws-key]", ((RunCompleted)TelemetryRedactor.Redact(failed)).Error);
    }
}
