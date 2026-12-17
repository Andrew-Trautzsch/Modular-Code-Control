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

## dev: 79 cases, 158 runs, 56 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 79.1% (70.9%–86.7%) |
| False alarms per case | 0.16 (0.10–0.24) |
| Precision | 83.3% (76.7%–89.7%) |
| Right category | 62.0% (50.6%–72.2%) |
| Failed runs | 0 of 158 (0.0%) |
| Cost per case (API prices) | $0.0140 |
| Cost per bug caught | $0.0088 |
| Time per run | 19.2 s |
| Tokens (in / out) | 13,216,488 / 880,691 |

Between repeats (79 cases): they agreed on catching the bug in 86.1% of cases; repeat 2 minus repeat 1 is +11.4 points (+3.8 to +20.3) in catch rate and -0.05 (-0.15 to +0.05) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 30 | 76.7% | 0.23 |
| MapsterMapper/Mapster | 15 | 86.7% | 0.17 |
| Shane32/QRCoder | 11 | 72.7% | 0.14 |
| lingui/js-lingui | 23 | 80.4% | 0.09 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 3 | 100.0% | 0.00 |
| inverted-condition | 22 | 93.2% | 0.07 |
| off-by-one | 14 | 64.3% | 0.14 |
| removed-null-check | 18 | 63.9% | 0.25 |
| swallowed-error | 2 | 75.0% | 1.00 |
| swapped-variables | 20 | 85.0% | 0.15 |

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
| seeded-3cb35eff32c6fd62 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-81d802c2b939c392 | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-5edb2a172d9d826f | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-77c0730bc098162d | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-83bbc337cdc24b4e | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-138cd7fdceaa7cbb | lingui/js-lingui | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-098fadb8e6b69e52 | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-e6cec0d9669928ed | lingui/js-lingui | swallowed-error | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-4b1003a3f4ef4b50 | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4e3dc54eb88d4ae6 | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-f96d8867ef719e38 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-449ed90e9b89ac0a | JSQLParser/JSqlParser | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-a6f39aa89d5336aa | JSQLParser/JSqlParser | swallowed-error | 2 | 50.0% | 1.0 | 0.5 | 0 |
| seeded-40ba2026063a92e6 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-276a604f57a8c776 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-cf7f2a95b4db3438 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-cbb66deeea76a748 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-22084ae91c8eb086 | JSQLParser/JSqlParser | inverted-condition | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-f5ead8fe1d0be0ec | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-967e018bd9381769 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c69f6f5f91b2c594 | JSQLParser/JSqlParser | swapped-variables | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-7183a581b0831965 | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-3986e317f34221dc | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 1.0 | 0.0 | 0 |
| seeded-27a0c4db91dba7f7 | JSQLParser/JSqlParser | off-by-one | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-83c6c57736f7ee4c | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4c900f21c698e5bf | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-e23ec19cb346df9c | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-fd0a72d5a8761feb | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-f3f3f4b0fa518408 | MapsterMapper/Mapster | removed-null-check | 2 | 0.0% | 0.5 | 1.5 | 0 |
| seeded-4cf0347efe84db2a | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-8c44e2ba261b3955 | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-51f7b92d12c6a1a2 | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-8a0c321c01658d5c | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-6be691365a393bc7 | MapsterMapper/Mapster | swapped-variables | 2 | 50.0% | 0.5 | 1.5 | 0 |
| seeded-0b896b34c0a12d2a | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-aaa83c0235faf64b | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-79353f2264e4f13f | MapsterMapper/Mapster | removed-null-check | 2 | 50.0% | 0.0 | 2.0 | 0 |
| seeded-916fb8f202dc774f | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-cf5a4bc84081465a | MapsterMapper/Mapster | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-5329e99fcda8a347 | MapsterMapper/Mapster | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |

## heldout: 46 cases, 92 runs, 34 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 79.3% (68.5%–89.1%) |
| False alarms per case | 0.12 (0.04–0.21) |
| Precision | 87.4% (79.1%–95.1%) |
| Right category | 69.6% (56.5%–82.6%) |
| Failed runs | 0 of 92 (0.0%) |
| Cost per case (API prices) | $0.0149 |
| Cost per bug caught | $0.0094 |
| Time per run | 20.9 s |
| Tokens (in / out) | 9,049,216 / 553,123 |

Between repeats (46 cases): they agreed on catching the bug in 84.8% of cases; repeat 2 minus repeat 1 is -2.2 points (-13.0 to +8.7) in catch rate and -0.02 (-0.15 to +0.11) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 16 | 71.9% | 0.25 |
| MapsterMapper/Mapster | 6 | 91.7% | 0.08 |
| Shane32/QRCoder | 9 | 77.8% | 0.06 |
| lingui/js-lingui | 15 | 83.3% | 0.03 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 4 | 62.5% | 0.00 |
| inverted-condition | 9 | 94.4% | 0.17 |
| off-by-one | 10 | 75.0% | 0.05 |
| removed-null-check | 7 | 35.7% | 0.43 |
| swallowed-error | 3 | 83.3% | 0.00 |
| swapped-variables | 13 | 100.0% | 0.04 |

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
| seeded-6a3f4610a0f938af | lingui/js-lingui | dropped-await | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-b79dde85c959fe6c | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c057f9bc01e4b828 | lingui/js-lingui | off-by-one | 2 | 100.0% | 0.5 | 0.5 | 0 |
| seeded-7b48d00579a7e3ca | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-c8632beb459a229f | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-a6b83e5cfd074d75 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-2303647811de2406 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4cb62cbee906c9ba | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-37d9d31b5b3b544d | JSQLParser/JSqlParser | off-by-one | 2 | 0.0% | 0.0 | 0.5 | 0 |
| seeded-5bb6f5518ea7404e | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 1.0 | 0.5 | 0 |
| seeded-1fc32e13f31fb0ea | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-592f6480a1031d7d | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-2d9b97015305a1cc | MapsterMapper/Mapster | swallowed-error | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-dfd294439289d905 | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-b43991d361af04f0 | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.5 | 1.0 | 0 |
| seeded-8844d29370a35736 | MapsterMapper/Mapster | dropped-await | 2 | 50.0% | 0.0 | 0.0 | 0 |
