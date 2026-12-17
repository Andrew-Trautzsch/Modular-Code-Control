# plain-review@1.0.0 on bug-finding (claude-haiku-5-5)

Tool content `7863746c6d25af0f3a07275f25ef1031f6c83efb24c60917dc672855a0e93352`.

## heldout: 46 cases, 92 runs, 34 clean runs

| Number | Value (95% interval) |
|---|---|
| Catch rate | 77.2% (66.3%–87.0%) |
| False alarms per case | 0.47 (0.33–0.62) |
| Precision | 66.1% (57.5%–74.6%) |
| Right category | 13.0% (4.3%–23.9%) |
| Failed runs | 0 of 92 (0.0%) |
| Cost per case (API prices) | $0.0146 |
| Cost per bug caught | $0.0095 |
| Time per run | 21.4 s |
| Tokens (in / out) | 7,766,360 / 574,922 |

Between repeats (46 cases): they agreed on catching the bug in 84.8% of cases; repeat 2 minus repeat 1 is +2.2 points (-8.7 to +13.0) in catch rate and -0.02 (-0.22 to +0.17) in false alarms per case.

| Repository | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| JSQLParser/JSqlParser | 16 | 75.0% | 0.63 |
| MapsterMapper/Mapster | 6 | 91.7% | 0.58 |
| Shane32/QRCoder | 9 | 44.4% | 0.50 |
| lingui/js-lingui | 15 | 93.3% | 0.23 |

| Bug type | Cases | Catch rate | False alarms per case |
|---|---|---|---|
| dropped-await | 4 | 87.5% | 0.00 |
| inverted-condition | 9 | 77.8% | 0.44 |
| off-by-one | 10 | 65.0% | 0.45 |
| removed-null-check | 7 | 50.0% | 0.86 |
| swallowed-error | 3 | 100.0% | 0.17 |
| swapped-variables | 13 | 92.3% | 0.50 |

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
| seeded-6a3f4610a0f938af | lingui/js-lingui | dropped-await | 2 | 100.0% | 0.0 | 1.0 | 0 |
| seeded-b79dde85c959fe6c | lingui/js-lingui | swapped-variables | 2 | 100.0% | 1.0 | 0.0 | 0 |
| seeded-c057f9bc01e4b828 | lingui/js-lingui | off-by-one | 2 | 100.0% | 0.5 | 1.0 | 0 |
| seeded-7b48d00579a7e3ca | lingui/js-lingui | swapped-variables | 2 | 100.0% | 0.5 | 1.0 | 0 |
| seeded-c8632beb459a229f | JSQLParser/JSqlParser | removed-null-check | 2 | 50.0% | 1.0 | 0.0 | 0 |
| seeded-a6b83e5cfd074d75 | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-2303647811de2406 | JSQLParser/JSqlParser | swapped-variables | 2 | 100.0% | 0.0 | 0.0 | 0 |
| seeded-4cb62cbee906c9ba | JSQLParser/JSqlParser | inverted-condition | 2 | 100.0% | 0.5 | 0.0 | 0 |
| seeded-37d9d31b5b3b544d | JSQLParser/JSqlParser | off-by-one | 2 | 0.0% | 0.5 | 0.5 | 0 |
| seeded-5bb6f5518ea7404e | JSQLParser/JSqlParser | removed-null-check | 2 | 0.0% | 1.0 | 0.0 | 0 |
| seeded-1fc32e13f31fb0ea | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 0.0 | 3.0 | 0 |
| seeded-592f6480a1031d7d | MapsterMapper/Mapster | inverted-condition | 2 | 100.0% | 1.0 | 1.5 | 0 |
| seeded-2d9b97015305a1cc | MapsterMapper/Mapster | swallowed-error | 2 | 100.0% | 0.5 | 0.5 | 0 |
| seeded-dfd294439289d905 | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 1.0 | 1.0 | 0 |
| seeded-b43991d361af04f0 | MapsterMapper/Mapster | swapped-variables | 2 | 100.0% | 1.0 | 0.5 | 0 |
| seeded-8844d29370a35736 | MapsterMapper/Mapster | dropped-await | 2 | 50.0% | 0.0 | 3.5 | 0 |
