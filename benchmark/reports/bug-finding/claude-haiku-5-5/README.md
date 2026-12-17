# bug-finding on claude-haiku-5-5

Rebuilt from `benchmark/data/results/` with `mcc eval report`. Numbers and case IDs only. 95% intervals from a bootstrap over cases (10,000 resamples, seed 20261213). The rules are in docs/adr/0010-evaluation-rules.md.

| Tool version | Group | Cases | Runs | Catch rate | False alarms per case | Precision | Failed runs | Cost per case |
|---|---|---|---|---|---|---|---|---|
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | calibration | 11 | 11 | 72.7% (45.5%–100.0%) | 0.45 (0.09–0.91) | 61.5% (40.0%–88.9%) | 0 | $0.0085 |
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | dev | 79 | 158 | 79.1% (70.9%–86.7%) | 0.16 (0.10–0.24) | 83.3% (76.7%–89.7%) | 0 | $0.0140 |
| [correctness-review@1.1.0](correctness-review@1.1.0.md) | heldout | 46 | 92 | 79.3% (68.5%–89.1%) | 0.12 (0.04–0.21) | 87.4% (79.1%–95.1%) | 0 | $0.0149 |
| [correctness-review@1.2.0](correctness-review@1.2.0.md) | dev | 79 | 158 | 79.1% (70.3%–87.3%) | 0.09 (0.05–0.15) | 89.9% (84.3%–94.7%) | 0 | $0.0134 |
| [correctness-review@1.3.0](correctness-review@1.3.0.md) | dev | 79 | 158 | 79.1% (70.3%–87.3%) | 0.13 (0.06–0.20) | 86.8% (79.3%–93.3%) | 0 | $0.0140 |
| [correctness-review@1.4.0](correctness-review@1.4.0.md) | dev | 79 | 158 | 79.1% (70.3%–87.3%) | 0.15 (0.09–0.22) | 84.7% (78.2%–90.6%) | 0 | $0.0118 |
| [correctness-review@1.8.0](correctness-review@1.8.0.md) | dev | 79 | 158 | 81.6% (74.1%–88.6%) | 0.11 (0.06–0.17) | 88.5% (83.5%–93.3%) | 0 | $0.0158 |
| [plain-review@1.0.0](plain-review@1.0.0.md) | heldout | 46 | 92 | 77.2% (66.3%–87.0%) | 0.47 (0.33–0.62) | 66.1% (57.5%–74.6%) | 0 | $0.0146 |
