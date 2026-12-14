# correctness-review@1.1.0 on bug-finding (claude-haiku-5-5)

Tool content `83141b4c51307c75211332db725883fb91a6e7647ad342a15fabef4e35cf01c3`.

## calibration: 11 cases, 11 runs, 7 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 72.7% (45.5%–100.0%) |
| False alarms per case | 0.45 (0.09–0.91) |
| Precision | 61.5% (40.0%–88.9%) |
| Right category | 63.6% (36.4%–90.9%) |
| Failed runs | 0 of 11 (0.0%) |
| Cost per case (API prices) | $0.0085 |
| Cost per bug caught | $0.0117 |
| Time per run | 20.4 s |
| Tokens (in / out) | 1,017,204 / 63,170 |

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 3 | 66.7% | 0.33 |
| Shane32/QRCoder | 4 | 50.0% | 0.50 |
| lingui/js-lingui | 4 | 100.0% | 0.50 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| inverted-condition | 4 | 75.0% | 0.75 |
| off-by-one | 1 | 100.0% | 0.00 |
| removed-null-check | 3 | 66.7% | 0.33 |
| swallowed-error | 1 | 100.0% | 1.00 |
| swapped-variables | 2 | 50.0% | 0.00 |

| Case | Repository | Bug type | Runs | Caught | False alarms | Already there | Failed |
|---|---|---|---|---|---|---|---|
| seeded-a20cf1ce8a6ba6fb | lingui/js-lingui | inverted-condition | 1 | 100.0% | 1.0 | 1.0 | 0 |
| seeded-5765312f06500188 | lingui/js-lingui | inverted-condition | 1 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-655a5a2c428ca182 | lingui/js-lingui | swallowed-error | 1 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-d09ca6963602cd08 | lingui/js-lingui | removed-null-check | 1 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-be407418b8a7e6c3 | Shane32/QRCoder | removed-null-check | 1 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-80e58ee79b49ac82 | Shane32/QRCoder | inverted-condition | 1 | 0.0% | 2.0 | 0.0 | 0 |
| seeded-83a3d374770a93ab | Shane32/QRCoder | swapped-variables | 1 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c7d591c9fc8207f0 | Shane32/QRCoder | inverted-condition | 1 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-6ddaeb5adfa563d2 | JSQLParser/JSqlParser | swapped-variables | 1 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-397971b5150cda67 | JSQLParser/JSqlParser | off-by-one | 1 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-dcdb4c909bc29f0c | JSQLParser/JSqlParser | removed-null-check | 1 | 100.0% | 1.0 | 0.0 | 0 |
