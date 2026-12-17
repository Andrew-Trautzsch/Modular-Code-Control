# correctness-review@1.4.0 against correctness-review@1.1.0, bug-finding dev (claude-haiku-5-5)

Paired on 79 cases. Differences are B minus A with 95% intervals; an interval that includes 0 is "no clear difference".

| Number | A | B | Difference (95% interval) | Verdict |
|---|---|---|---|---|
| catch rate | 79.1% | 79.1% | 0.0 points (-5.7 to +5.7) | no clear difference |
| false alarms per case | 0.16 | 0.15 | -0.01 (-0.09 to +0.07) | no clear difference |
| precision | 83.3% | 84.7% | +1.4 points (-6.0 to +8.6) | no clear difference |
| category match rate | 62.0% | 67.1% | +5.1 points (-1.3 to +11.4) | no clear difference |

## Caught more often by B (8)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-19be62730671d457 | lingui/js-lingui | swapped-variables | 50.0% | 100.0% |
| seeded-c95b069a50cb687e | Shane32/QRCoder | swapped-variables | 50.0% | 100.0% |
| seeded-c34892d3c5b32323 | Shane32/QRCoder | off-by-one | 0.0% | 100.0% |
| seeded-603d793cb4bae5de | Shane32/QRCoder | removed-null-check | 50.0% | 100.0% |
| seeded-138cd7fdceaa7cbb | lingui/js-lingui | removed-null-check | 50.0% | 100.0% |
| seeded-a6f39aa89d5336aa | JSQLParser/JSqlParser | swallowed-error | 50.0% | 100.0% |
| seeded-f3f3f4b0fa518408 | MapsterMapper/Mapster | removed-null-check | 0.0% | 50.0% |
| seeded-6be691365a393bc7 | MapsterMapper/Mapster | swapped-variables | 50.0% | 100.0% |

## Caught less often by B (8)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-94e31bf47b22681d | lingui/js-lingui | inverted-condition | 50.0% | 0.0% |
| seeded-60cbc2673da72848 | Shane32/QRCoder | off-by-one | 100.0% | 50.0% |
| seeded-e4aa7a73322f8f61 | JSQLParser/JSqlParser | swapped-variables | 100.0% | 50.0% |
| seeded-f3ba0aec797670b5 | JSQLParser/JSqlParser | removed-null-check | 50.0% | 0.0% |
| seeded-449ed90e9b89ac0a | JSQLParser/JSqlParser | removed-null-check | 100.0% | 0.0% |
| seeded-c69f6f5f91b2c594 | JSQLParser/JSqlParser | swapped-variables | 50.0% | 0.0% |
| seeded-4c900f21c698e5bf | MapsterMapper/Mapster | inverted-condition | 100.0% | 50.0% |
| seeded-79353f2264e4f13f | MapsterMapper/Mapster | removed-null-check | 50.0% | 0.0% |

## Fewer false alarms with B (13)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-19be62730671d457 | lingui/js-lingui | swapped-variables | 0.5 | 0.0 |
| seeded-629c66d794a6585f | Shane32/QRCoder | inverted-condition | 0.5 | 0.0 |
| seeded-c34892d3c5b32323 | Shane32/QRCoder | off-by-one | 1.0 | 0.0 |
| seeded-31ec1915c71b72da | JSQLParser/JSqlParser | swapped-variables | 1.0 | 0.0 |
| seeded-baafb2a2fc94b8b9 | JSQLParser/JSqlParser | off-by-one | 1.0 | 0.0 |
| seeded-54783dd121b3b8bf | JSQLParser/JSqlParser | swapped-variables | 0.5 | 0.0 |
| seeded-138cd7fdceaa7cbb | lingui/js-lingui | removed-null-check | 0.5 | 0.0 |
| seeded-e6cec0d9669928ed | lingui/js-lingui | swallowed-error | 1.0 | 0.5 |
| seeded-a6f39aa89d5336aa | JSQLParser/JSqlParser | swallowed-error | 1.0 | 0.5 |
| seeded-3986e317f34221dc | JSQLParser/JSqlParser | removed-null-check | 1.0 | 0.5 |
| seeded-8c44e2ba261b3955 | MapsterMapper/Mapster | inverted-condition | 0.5 | 0.0 |
| seeded-8a0c321c01658d5c | MapsterMapper/Mapster | inverted-condition | 0.5 | 0.0 |
| seeded-6be691365a393bc7 | MapsterMapper/Mapster | swapped-variables | 0.5 | 0.0 |

## More false alarms with B (11)

| Case | Repository | Bug type | A | B |
|---|---|---|---|---|
| seeded-6e1925e7941f34de | lingui/js-lingui | swapped-variables | 0.0 | 0.5 |
| seeded-31b897c0eaf483c4 | lingui/js-lingui | inverted-condition | 0.0 | 0.5 |
| seeded-4b9683233f038d78 | JSQLParser/JSqlParser | off-by-one | 0.0 | 1.0 |
| seeded-07fb45e1fffbe0be | JSQLParser/JSqlParser | off-by-one | 0.0 | 0.5 |
| seeded-f3ba0aec797670b5 | JSQLParser/JSqlParser | removed-null-check | 0.5 | 1.5 |
| seeded-4e3dc54eb88d4ae6 | lingui/js-lingui | dropped-await | 0.0 | 0.5 |
| seeded-449ed90e9b89ac0a | JSQLParser/JSqlParser | removed-null-check | 0.0 | 0.5 |
| seeded-4c900f21c698e5bf | MapsterMapper/Mapster | inverted-condition | 0.0 | 0.5 |
| seeded-4cf0347efe84db2a | MapsterMapper/Mapster | inverted-condition | 0.0 | 0.5 |
| seeded-aaa83c0235faf64b | MapsterMapper/Mapster | removed-null-check | 0.0 | 0.5 |
| seeded-79353f2264e4f13f | MapsterMapper/Mapster | removed-null-check | 0.0 | 1.0 |
