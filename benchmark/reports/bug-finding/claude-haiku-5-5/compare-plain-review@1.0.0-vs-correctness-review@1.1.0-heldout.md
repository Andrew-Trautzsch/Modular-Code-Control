# correctness-review@1.1.0 against plain-review@1.0.0, bug-finding heldout (claude-haiku-5-5)

Paired on 30 cases. Differences are B minus A with 95% intervals; an interval that includes 0 is "no clear difference".

| Number | A | B | Difference (95% interval) | Verdict |
|---|---|---|---|---|
| catch rate | 75.0% | 81.7% | +6.7 points (-5.0 to +20.0) | no clear difference |
| false alarms per case | 0.43 | 0.10 | -0.33 (-0.53 to -0.15) | better |
| precision | 63.9% | 89.3% | +25.4 points (+12.0 to +39.0) | better |
| category match rate | 13.3% | 73.3% | +60.0 points (+43.3 to +76.7) | better |

## Caught more often by B (6)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-1b1405bfb895abc0 | lingui/js-lingui | off-by-one | 50.0% | 100.0% |
| seeded-73b6f910bc56d4d0 | Shane32/QRCoder | off-by-one | 0.0% | 50.0% |
| seeded-dd3cc2567fb4073d | Shane32/QRCoder | swapped-variables | 50.0% | 100.0% |
| seeded-56999e9fdf68010d | Shane32/QRCoder | inverted-condition | 0.0% | 100.0% |
| seeded-065432693ba7164c | Shane32/QRCoder | inverted-condition | 0.0% | 100.0% |
| seeded-fe9defa9cd6df26a | Shane32/QRCoder | swapped-variables | 50.0% | 100.0% |

## Caught less often by B (4)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-6389ae59575b701b | lingui/js-lingui | swallowed-error | 100.0% | 50.0% |
| seeded-4fa0cc9a6b5c2e71 | lingui/js-lingui | removed-null-check | 50.0% | 0.0% |
| seeded-73e2f1a05f6fd709 | Shane32/QRCoder | inverted-condition | 100.0% | 50.0% |
| seeded-4dc055bc82e33139 | JSQLParser/JSqlParser | removed-null-check | 100.0% | 50.0% |

## Fewer false alarms with B (11)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-71d791e564d2020b | lingui/js-lingui | swapped-variables | 1.0 | 0.0 |
| seeded-1b1405bfb895abc0 | lingui/js-lingui | off-by-one | 0.5 | 0.0 |
| seeded-73b6f910bc56d4d0 | Shane32/QRCoder | off-by-one | 1.0 | 0.0 |
| seeded-065432693ba7164c | Shane32/QRCoder | inverted-condition | 1.5 | 0.0 |
| seeded-fe9defa9cd6df26a | Shane32/QRCoder | swapped-variables | 1.5 | 0.0 |
| seeded-90821f1360a78b2a | JSQLParser/JSqlParser | swapped-variables | 0.5 | 0.0 |
| seeded-b3631b29596d912f | JSQLParser/JSqlParser | removed-null-check | 2.0 | 0.5 |
| seeded-ac25c550ebe193f1 | JSQLParser/JSqlParser | off-by-one | 0.5 | 0.0 |
| seeded-89e103ddfa67c8ad | JSQLParser/JSqlParser | removed-null-check | 1.0 | 0.0 |
| seeded-9e4361e8953072db | JSQLParser/JSqlParser | off-by-one | 0.5 | 0.0 |
| seeded-2fda08bb5cd52b50 | JSQLParser/JSqlParser | off-by-one | 1.0 | 0.0 |

## More false alarms with B (1)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-6c292cf98b60b4bc | JSQLParser/JSqlParser | inverted-condition | 0.5 | 1.0 |
