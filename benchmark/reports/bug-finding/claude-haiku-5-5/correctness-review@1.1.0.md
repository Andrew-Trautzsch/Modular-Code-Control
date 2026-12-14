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

## dev: 39 cases, 78 runs, 28 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 75.6% (62.8%–87.2%) |
| False alarms per case | 0.15 (0.06–0.26) |
| Precision | 83.1% (72.0%–93.0%) |
| Right category | 69.2% (53.8%–84.6%) |
| Failed runs | 0 of 78 (0.0%) |
| Cost per case (API prices) | $0.0141 |
| Cost per bug caught | $0.0093 |
| Time per run | 19.6 s |
| Tokens (in / out) | 6,966,305 / 430,171 |

Between repeats (39 cases): they agreed on catching the bug in 87.2% of cases; repeat 2 minus repeat 1 is +12.8 points (+2.6 to +23.1) in catch rate and -0.10 (-0.21 to -0.03) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 15 | 83.3% | 0.27 |
| Shane32/QRCoder | 11 | 72.7% | 0.14 |
| lingui/js-lingui | 13 | 69.2% | 0.04 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 1 | 100.0% | 0.00 |
| inverted-condition | 11 | 95.5% | 0.05 |
| off-by-one | 8 | 50.0% | 0.25 |
| removed-null-check | 7 | 57.1% | 0.21 |
| swapped-variables | 12 | 83.3% | 0.17 |

| Case | Repository | Bug type | Runs | Caught | False alarms | Already there | Failed |
|---|---|---|---|---|---|---|---|
| seeded-6e1925e7941f34de | lingui/js-lingui | swapped-variables | 2 | 0.0% | 0.0 | 0.5 | 0 |
| seeded-31b897c0eaf483c4 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-94e31bf47b22681d | lingui/js-lingui | inverted-condition | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-2285cd8db0a33472 | lingui/js-lingui | off-by-one | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-0ff10591c5be5d0e | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-427ae50d2e1e5eb0 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-eaf8f08fd287119d | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-729157ae6103d740 | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-7ad7a89f7465c22c | lingui/js-lingui | removed-null-check | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-0c0cb5076fd951fe | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-0854e1e031f982d1 | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-19be62730671d457 | lingui/js-lingui | swapped-variables | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-f0ac8419314de02f | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-dc463beb23b4a62c | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c95b069a50cb687e | Shane32/QRCoder | swapped-variables | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-629c66d794a6585f | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-642e120f3bf6badb | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-7f396f3b21bf4b7b | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-a132cf2d0bd10ad8 | Shane32/QRCoder | off-by-one | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-50283fb765fa3eda | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c34892d3c5b32323 | Shane32/QRCoder | off-by-one | 2 | 0.0% | 1.0 | 0.0 | 0 |
| seeded-60cbc2673da72848 | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-37e74030c25d6dcc | Shane32/QRCoder | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-603d793cb4bae5de | Shane32/QRCoder | removed-null-check | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-2b3bf62625813c89 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-b41c8cb273a004d5 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c3928b8ab9eec952 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4b9683233f038d78 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 1.5 | 0 |
| seeded-31ec1915c71b72da | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 1.0 | 1.0 | 0 |
| seeded-0153f1f30bf1f550 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-3ef9a961074178eb | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-253ddff64f50c552 | JSQLParser/JSqlParser | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-e4aa7a73322f8f61 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-89ed55f932630a6f | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 1.0 | 0.0 | 0 |
| seeded-07fb45e1fffbe0be | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-f3ba0aec797670b5 | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-baafb2a2fc94b8b9 | JSQLParser/JSqlParser | off-by-one | 2 | 0.0% | 1.0 | 0.0 | 0 |
| seeded-e0688473befeafd0 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-54783dd121b3b8bf | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.5 | 1.0 | 0 |

## heldout: 30 cases, 60 runs, 23 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 81.7% (70.0%–91.7%) |
| False alarms per case | 0.10 (0.02–0.20) |
| Precision | 89.3% (79.4%–98.1%) |
| Right category | 73.3% (56.7%–90.0%) |
| Failed runs | 0 of 60 (0.0%) |
| Cost per case (API prices) | $0.0170 |
| Cost per bug caught | $0.0104 |
| Time per run | 23.8 s |
| Tokens (in / out) | 7,039,599 / 412,451 |

Between repeats (30 cases): they agreed on catching the bug in 83.3% of cases; repeat 2 minus repeat 1 is -3.3 points (-16.7 to +10.0) in catch rate and 0.00 (-0.17 to +0.13) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 10 | 80.0% | 0.25 |
| Shane32/QRCoder | 9 | 77.8% | 0.06 |
| lingui/js-lingui | 11 | 86.4% | 0.00 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 2 | 100.0% | 0.00 |
| inverted-condition | 6 | 91.7% | 0.25 |
| off-by-one | 8 | 81.3% | 0.00 |
| removed-null-check | 5 | 40.0% | 0.30 |
| swallowed-error | 2 | 75.0% | 0.00 |
| swapped-variables | 7 | 100.0% | 0.00 |

| Case | Repository | Bug type | Runs | Caught | False alarms | Already there | Failed |
|---|---|---|---|---|---|---|---|
| seeded-f59c9b83b8c871df | lingui/js-lingui | swallowed-error | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-aaa2a77387d11427 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-71d791e564d2020b | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-1b1405bfb895abc0 | lingui/js-lingui | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-02cf73e8aba2e2ea | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-905a2cba039b9a1a | lingui/js-lingui | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-425b3b0062da4bda | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-6389ae59575b701b | lingui/js-lingui | swallowed-error | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-c565d96db6c4c57d | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4fa0cc9a6b5c2e71 | lingui/js-lingui | removed-null-check | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-d57e9e536aa44da0 | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-73b6f910bc56d4d0 | Shane32/QRCoder | off-by-one | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-dd3cc2567fb4073d | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-56999e9fdf68010d | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-f2ab2ada84706079 | Shane32/QRCoder | off-by-one | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-73e2f1a05f6fd709 | Shane32/QRCoder | inverted-condition | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-78fb09cd3d346683 | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-065432693ba7164c | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-3f3ac8f527064a4b | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-fe9defa9cd6df26a | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-6c292cf98b60b4bc | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-05acd25ae2096c15 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-90821f1360a78b2a | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4dc055bc82e33139 | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 1.0 | 0.0 | 0 |
| seeded-b3631b29596d912f | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-ac25c550ebe193f1 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-89e103ddfa67c8ad | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 0.0 | 1.0 | 0 |
| seeded-1f349cc5dfdf6d2a | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-9e4361e8953072db | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-2fda08bb5cd52b50 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
