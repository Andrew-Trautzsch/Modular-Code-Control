# correctness-review@1.8.0 on bug-finding (claude-haiku-5-5)

Tool content `2d4fc32c14187dea6dae49eb2636e5641465aff1e32d6b35193729cd228ee83c`.

## dev: 79 cases, 158 runs, 56 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 81.6% (74.1%–88.6%) |
| False alarms per case | 0.11 (0.06–0.17) |
| Precision | 88.5% (83.5%–93.3%) |
| Right category | 72.2% (62.0%–82.3%) |
| Failed runs | 0 of 158 (0.0%) |
| Cost per case (API prices) | $0.0158 |
| Cost per bug caught | $0.0097 |
| Time per run | 23.6 s |
| Tokens (in / out) | 16,237,786 / 1,036,913 |

Between repeats (79 cases): they agreed on catching the bug in 83.5% of cases; repeat 2 minus repeat 1 is -3.8 points (-12.7 to +5.1) in catch rate and +0.13 (+0.04 to +0.22) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 30 | 76.7% | 0.15 |
| MapsterMapper/Mapster | 15 | 90.0% | 0.17 |
| Shane32/QRCoder | 11 | 90.9% | 0.09 |
| lingui/js-lingui | 23 | 78.3% | 0.04 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 3 | 100.0% | 0.00 |
| inverted-condition | 22 | 90.9% | 0.11 |
| off-by-one | 14 | 75.0% | 0.18 |
| removed-null-check | 18 | 69.4% | 0.08 |
| swallowed-error | 2 | 75.0% | 0.25 |
| swapped-variables | 20 | 85.0% | 0.10 |

| Case | Repository | Bug type | Runs | Caught | False alarms | Already there | Failed |
|---|---|---|---|---|---|---|---|
| seeded-6e1925e7941f34de | lingui/js-lingui | swapped-variables | 2 | 0.0% | 0.5 | 0.0 | 0 |
| seeded-31b897c0eaf483c4 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-94e31bf47b22681d | lingui/js-lingui | inverted-condition | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-2285cd8db0a33472 | lingui/js-lingui | off-by-one | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-0ff10591c5be5d0e | lingui/js-lingui | inverted-condition | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-427ae50d2e1e5eb0 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-eaf8f08fd287119d | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-729157ae6103d740 | lingui/js-lingui | swapped-variables | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-7ad7a89f7465c22c | lingui/js-lingui | removed-null-check | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-0c0cb5076fd951fe | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-0854e1e031f982d1 | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-19be62730671d457 | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-f0ac8419314de02f | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-dc463beb23b4a62c | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c95b069a50cb687e | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-629c66d794a6585f | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-642e120f3bf6badb | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-7f396f3b21bf4b7b | Shane32/QRCoder | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-a132cf2d0bd10ad8 | Shane32/QRCoder | off-by-one | 2 | 0.0% | 0.5 | 0.0 | 0 |
| seeded-50283fb765fa3eda | Shane32/QRCoder | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c34892d3c5b32323 | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-60cbc2673da72848 | Shane32/QRCoder | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-37e74030c25d6dcc | Shane32/QRCoder | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-603d793cb4bae5de | Shane32/QRCoder | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-2b3bf62625813c89 | JSQLParser/JSqlParser | inverted-condition | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-b41c8cb273a004d5 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c3928b8ab9eec952 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4b9683233f038d78 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.5 | 2.0 | 0 |
| seeded-31ec1915c71b72da | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.5 | 1.5 | 0 |
| seeded-0153f1f30bf1f550 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-3ef9a961074178eb | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-253ddff64f50c552 | JSQLParser/JSqlParser | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-e4aa7a73322f8f61 | JSQLParser/JSqlParser | swapped-variables | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-89ed55f932630a6f | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-07fb45e1fffbe0be | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-f3ba0aec797670b5 | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-baafb2a2fc94b8b9 | JSQLParser/JSqlParser | off-by-one | 2 | 0.0% | 0.5 | 0.0 | 0 |
| seeded-e0688473befeafd0 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-54783dd121b3b8bf | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.5 | 0.5 | 0 |
| seeded-3cb35eff32c6fd62 | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-81d802c2b939c392 | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-5edb2a172d9d826f | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-77c0730bc098162d | lingui/js-lingui | removed-null-check | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-83bbc337cdc24b4e | lingui/js-lingui | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-138cd7fdceaa7cbb | lingui/js-lingui | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-098fadb8e6b69e52 | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-e6cec0d9669928ed | lingui/js-lingui | swallowed-error | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4b1003a3f4ef4b50 | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-4e3dc54eb88d4ae6 | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-f96d8867ef719e38 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-449ed90e9b89ac0a | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-a6f39aa89d5336aa | JSQLParser/JSqlParser | swallowed-error | 2 | 50.0% | 0.5 | 0.0 | 0 |
| seeded-40ba2026063a92e6 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-276a604f57a8c776 | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-cf7f2a95b4db3438 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-cbb66deeea76a748 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-22084ae91c8eb086 | JSQLParser/JSqlParser | inverted-condition | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-f5ead8fe1d0be0ec | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-967e018bd9381769 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-c69f6f5f91b2c594 | JSQLParser/JSqlParser | swapped-variables | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-7183a581b0831965 | JSQLParser/JSqlParser | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-3986e317f34221dc | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 0.0 | 0.0 | 0 |
| seeded-27a0c4db91dba7f7 | JSQLParser/JSqlParser | off-by-one | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-83c6c57736f7ee4c | JSQLParser/JSqlParser | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4c900f21c698e5bf | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-e23ec19cb346df9c | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-fd0a72d5a8761feb | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-f3f3f4b0fa518408 | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.0 | 0.5 | 0 |
| seeded-4cf0347efe84db2a | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-8c44e2ba261b3955 | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-51f7b92d12c6a1a2 | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-8a0c321c01658d5c | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-6be691365a393bc7 | MapsterMapper/Mapster | swapped-variables | 2 | 50.0% | 0.0 | 0.0 | 0 |
| seeded-0b896b34c0a12d2a | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-aaa83c0235faf64b | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-79353f2264e4f13f | MapsterMapper/Mapster | removed-null-check | 2 | 0.0% | 0.0 | 2.0 | 0 |
| seeded-916fb8f202dc774f | MapsterMapper/Mapster | removed-null-check | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-cf5a4bc84081465a | MapsterMapper/Mapster | off-by-one | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-5329e99fcda8a347 | MapsterMapper/Mapster | off-by-one | 2 | 100.0% | 0.0 | 0.5 | 0 |
