# bug-finding on claude-haiku-5-5

Rebuilt from `benchmark/data/results/` with `mcc eval report`. Numbers and case IDs only. 95% intervals from a bootstrap over cases (10,000 resamples, seed 20261213). The rules are in docs/adr/0010-evaluation-rules.md.

| Tool version | Group | Cases | Runs | Catch rate | False alarms per case | Precision | Failed runs | Cost per case |
|---|---|---|---|---|---|---|---|---|
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | calibration | 11 | 11 | 72.7% (45.5%–100.0%) | 0.45 (0.09–0.91) | 61.5% (40.0%–88.9%) | 0 | $0.0085 |
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | dev | 39 | 78 | 75.6% (62.8%–87.2%) | 0.15 (0.06–0.26) | 83.1% (72.0%–93.0%) | 0 | $0.0141 |
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | heldout | 30 | 60 | 81.7% (70.0%–91.7%) | 0.10 (0.02–0.20) | 89.3% (79.4%–98.1%) | 0 | $0.0170 |
| [plain-review@1.0.0](plain-review@1.0.0.md) | heldout | 30 | 60 | 75.0% (61.7%–88.3%) | 0.43 (0.25–0.63) | 63.9% (51.9%–76.7%) | 0 | $0.0169 |
