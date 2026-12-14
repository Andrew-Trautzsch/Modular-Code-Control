# plain-review@1.0.0 on bug-finding (claude-haiku-5-5)

Tool content `7863746c6d25af0f3a07275f25ef1031f6c83efb24c60917dc672855a0e93352`.

## heldout: 30 cases, 60 runs, 23 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 75.0% (61.7%–88.3%) |
| False alarms per case | 0.43 (0.25–0.63) |
| Precision | 63.9% (51.9%–76.7%) |
| Right category | 13.3% (3.3%–26.7%) |
| Failed runs | 0 of 60 (0.0%) |
| Cost per case (API prices) | $0.0169 |
| Cost per bug caught | $0.0113 |
| Time per run | 24.4 s |
| Tokens (in / out) | 6,279,349 / 427,865 |

Between repeats (30 cases): they agreed on catching the bug in 83.3% of cases; repeat 2 minus repeat 1 is +3.3 points (-10.0 to +16.7) in catch rate and +0.07 (-0.10 to +0.23) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 10 | 85.0% | 0.70 |
| Shane32/QRCoder | 9 | 44.4% | 0.50 |
| lingui/js-lingui | 11 | 90.9% | 0.14 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 2 | 100.0% | 0.00 |
| inverted-condition | 6 | 66.7% | 0.42 |
| off-by-one | 8 | 68.8% | 0.44 |
| removed-null-check | 5 | 60.0% | 0.80 |
| swallowed-error | 2 | 100.0% | 0.00 |
| swapped-variables | 7 | 85.7% | 0.43 |

| Case | Repository | Bug type | Runs | Caught | False alarms | Already there | Failed |
|---|---|---|---|---|---|---|---|
| seeded-f59c9b83b8c871df | lingui/js-lingui | swallowed-error | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-aaa2a77387d11427 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-71d791e564d2020b | lingui/js-lingui | swapped-variables | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-1b1405bfb895abc0 | lingui/js-lingui | off-by-one | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-02cf73e8aba2e2ea | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-905a2cba039b9a1a | lingui/js-lingui | off-by-one | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-425b3b0062da4bda | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-6389ae59575b701b | lingui/js-lingui | swallowed-error | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-c565d96db6c4c57d | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4fa0cc9a6b5c2e71 | lingui/js-lingui | removed-null-check | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-d57e9e536aa44da0 | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-73b6f910bc56d4d0 | Shane32/QRCoder | off-by-one | 2 | 0.0% | 1.0 | 0.0 | 0 |
| seeded-dd3cc2567fb4073d | Shane32/QRCoder | swapped-variables | 2 | 50.0% | 0.0 | 0.5 | 0 |
| seeded-56999e9fdf68010d | Shane32/QRCoder | inverted-condition | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-f2ab2ada84706079 | Shane32/QRCoder | off-by-one | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-73e2f1a05f6fd709 | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.5 | 1.0 | 0 |
| seeded-78fb09cd3d346683 | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-065432693ba7164c | Shane32/QRCoder | inverted-condition | 2 | 0.0% | 1.5 | 0.0 | 0 |
| seeded-3f3ac8f527064a4b | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-fe9defa9cd6df26a | Shane32/QRCoder | swapped-variables | 2 | 50.0% | 1.5 | 0.0 | 0 |
| seeded-6c292cf98b60b4bc | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.5 | 0.5 | 0 |
| seeded-05acd25ae2096c15 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-90821f1360a78b2a | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-4dc055bc82e33139 | JSQLParser/JSqlParser | removed-null-check | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-b3631b29596d912f | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 2.0 | 0.0 | 0 |
| seeded-ac25c550ebe193f1 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-89e103ddfa67c8ad | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 1.0 | 3.0 | 0 |
| seeded-1f349cc5dfdf6d2a | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-9e4361e8953072db | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.5 | 0.5 | 0 |
| seeded-2fda08bb5cd52b50 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 1.0 | 0.0 | 0 |
