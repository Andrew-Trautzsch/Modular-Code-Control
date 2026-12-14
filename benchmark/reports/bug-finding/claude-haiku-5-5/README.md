# bug-finding on claude-haiku-5-5

Rebuilt from `benchmark/data/results/` with `mcc eval report`. Numbers and case IDs only. 95% intervals from a bootstrap over cases (10,000 resamples, seed 20261213). The rules are in docs/adr/0010-evaluation-rules.md.

| Tool version | Group | Cases | Runs | Catch rate | False alarms per case | Precision | Failed runs | Cost per case |
|---|---|---|---|---|---|---|---|---|
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | calibration | 11 | 11 | 72.7% (45.5%–100.0%) | 0.45 (0.09–0.91) | 61.5% (40.0%–88.9%) | 0 | $0.0085 |
