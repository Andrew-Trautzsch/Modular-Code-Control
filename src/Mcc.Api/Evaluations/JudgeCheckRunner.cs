using System.Text.Json;
using Mcc.Api.Data;
using Mcc.Api.Runs;
using Mcc.Api.Settings;
using Mcc.Api.Tools;
using Mcc.Core.Pipelines;
using Mcc.Evaluation;
using Mcc.Evaluation.Guided;
using Microsoft.EntityFrameworkCore;

namespace Mcc.Api.Evaluations;

/// <summary>
/// Checks the live test judge against saved bug reviews whose answer is known (ADR-0011 §10), with the Settings page's
/// Claude account: 40 short runs. Kept in <c>benchmark/data/judge-checks/&lt;number&gt;/</c>; asking again only runs what's missing.
/// </summary>
public sealed class JudgeCheckRunner(
    IServiceScopeFactory scopes, IRunAdapters adapters, BenchmarkLocation benchmark, ILogger<JudgeCheckRunner> logger)
{
    private const string JudgeId = "test-judge";

    private static readonly RunLimits Limits = new(Concurrency: 4);

    private readonly SemaphoreSlim _one = new(1, 1);

    /// <exception cref="PublishException">It can't run or finish, with what to do about it.</exception>
    public async Task<JudgeCheckResult> RunAsync(int number, ClaudeAccount claude, CancellationToken ct)
    {
        if (number < 1)
        {
            throw new PublishException("checks are numbered from 1", []);
        }

        if (!await _one.WaitAsync(TimeSpan.Zero, ct))
        {
            throw PublishException.Conflict("a judge check is already running");
        }

        try
        {
            string version;
            using (var scope = scopes.CreateScope())
            {
                version = await scope.ServiceProvider.GetRequiredService<MccDbContext>().ToolVersions
                    .Where(v => v.ToolId == JudgeId && v.Status == ToolVersionStatus.Live).Select(v => v.Version).SingleOrDefaultAsync(ct)
                    ?? throw new PublishException($"{JudgeId} isn't published: run `mcc tools publish {JudgeId}`", []);
            }

            var credential = await claude.GetCredentialAsync(ct)
                ?? throw new PublishException("the check uses the Claude account on the Settings page, and none is set", []);
            var folder = Path.Combine(benchmark.Directory, "data", "judge-checks", $"{number}");
            var work = Path.Combine(Path.GetTempPath(), "mcc-judge-checks", Guid.NewGuid().ToString("N")[..16]);
            var store = new GuidedStore(folder);
            if (store.Verdicts().Any(v => v.JudgeVersion != version))
            {
                throw PublishException.Conflict($"check {number} was made with another version of the judge; use the next number, which has different reviews");
            }

            var sample = await SampleAsync(folder, number, work, ct);
            var engine = new GuidedEngine(new DatabaseToolSource(scopes), f => adapters.Create(credential, f), new DatabaseTelemetrySink(scopes, logger), work);
            var outcome = await engine.JudgeAsync(new ToolReference(JudgeId, version), sample.Tests, sample.Answers, store, Limits, null, ct);
            if (!outcome.Finished)
            {
                throw PublishException.Conflict($"{outcome.Progress.Done} of {outcome.Progress.Total} are judged; ask again to continue. {outcome.Reason}");
            }

            var result = JudgeCheck.Compare(sample, store.Verdicts());
            await File.WriteAllTextAsync(Path.Combine(folder, "result.json"), JsonSerializer.Serialize(result, ResultStore.Json), ct);
            return result;
        }
        catch (EvaluationException ex)
        {
            throw new PublishException(ex.Message, []);
        }
        finally
        {
            _one.Release();
        }
    }

    /// <summary>The check's reviews: drawn the first time, and kept, so continuing never changes them.</summary>
    private async Task<JudgeCheckSample> SampleAsync(string folder, int number, string work, CancellationToken ct)
    {
        var path = Path.Combine(folder, "sample.json");
        if (File.Exists(path))
        {
            return JsonSerializer.Deserialize<JudgeCheckSample>(await File.ReadAllTextAsync(path, ct), ResultStore.Json)!;
        }

        var sample = await JudgeCheck.SampleAsync(Suite.Load(Path.Combine(benchmark.Directory, "suites", "bug-finding.yaml")), number, work, ct);
        Directory.CreateDirectory(folder);
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(sample, ResultStore.Json), ct);
        return sample;
    }
}
