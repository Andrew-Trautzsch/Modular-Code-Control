import random

import pytest

from mcc_bench.languages import LANGUAGES, error_count, language_for, parse
from mcc_bench.mutate import mutants_for_file
from mcc_bench.operators import ALL

JS = LANGUAGES[".js"]
TS = LANGUAGES[".ts"]
CS = LANGUAGES[".cs"]
JAVA = LANGUAGES[".java"]


def mutate(spec, source: str, operator: str) -> list[str]:
    """Every mutated version of the source that the operator produces and that still parses."""
    found = mutants_for_file("f", source.encode(), spec, random.Random(1), (operator,))
    return [m.mutated.decode() for m in found]


@pytest.mark.parametrize(("spec", "source"), [
    (JS, "function f(a) { for (let i = 0; i < a.length; i++) {} }"),
    (CS, "class C { void F(int[] a) { for (var i = 0; i < a.Length; i++) {} } }"),
    (JAVA, "class C { void f(int[] a) { for (int i = 0; i < a.length; i++) {} } }"),
])
def test_off_by_one_flips_comparisons(spec, source):
    assert [m for m in mutate(spec, source, "off-by-one") if "i <= a." in m]


def test_off_by_one_never_touches_strings_or_comments():
    source = 'function f() { const s = "a < b"; /* x < y */ return 1; }'

    assert mutate(JS, source, "off-by-one") == []


@pytest.mark.parametrize(("spec", "source", "expected"), [
    (JS, "function f(a) { if (a > 1) { g(); } }", "if (a <= 1)"),
    (CS, "class C { void F(int a) { if (a > 1) { G(); } } }", "if (a <= 1)"),
    (JAVA, "class C { void f(int a) { if (a > 1) { g(); } } }", "if (a <= 1)"),
    (JS, "function f(a) { if (a !== null) { g(); } }", "if (a === null)"),
    (CS, "class C { void F(string a) { if (a != null) { G(); } } }", "if (a == null)"),
    (JAVA, "class C { void f(String a) { while (a == null) { g(); } } }", "while (a != null)"),
    (JS, "function f(a) { if (!ready(a)) { g(); } }", "if (ready(a))"),
    (CS, "class C { void F(bool a) { if (!a) { G(); } } }", "if (a)"),
    (JAVA, "class C { void f(boolean a) { if (!a) { g(); } } }", "if (a)"),
    (JS, "function f(a, b) { if (a && b) { g(); } }", "if (!(a && b))"),
    (JS, "function f(a) { if (a.isEmpty()) { g(); } }", "if (!a.isEmpty())"),
    (CS, "class C { void F(string a) { if (a.Any()) { G(); } } }", "if (!a.Any())"),
    (JAVA, "class C { void f(java.util.List a) { if (a.isEmpty()) { g(); } } }", "if (!a.isEmpty())"),
])
def test_inverted_condition_negates_if_conditions(spec, source, expected):
    assert any(expected in m for m in mutate(spec, source, "inverted-condition"))


@pytest.mark.parametrize(("spec", "source", "guard"), [
    (JS, "function f(a) {\n  if (a == null) return;\n  use(a);\n}\n", "if (a == null) return;"),
    (TS, "function f(a?: string) {\n  if (a === undefined) { return; }\n  use(a);\n}\n", "if (a === undefined)"),
    (CS, "class C {\n  void F(string a) {\n    if (a == null) throw new ArgumentNullException();\n    Use(a);\n  }\n}\n", "if (a == null)"),
    (JAVA, "class C {\n  void f(String a) {\n    if (a == null) { return; }\n    use(a);\n  }\n}\n", "if (a == null)"),
])
def test_removed_null_check_deletes_the_guard_line(spec, source, guard):
    mutants = mutate(spec, source, "removed-null-check")

    assert len(mutants) == 1
    assert guard not in mutants[0]
    assert "se(a)" in mutants[0]
    assert mutants[0].count("\n") == source.count("\n") - 1  # the whole line is gone, not left blank


def test_removed_null_check_keeps_guards_that_do_more_than_return():
    source = "function f(a) { if (a == null) { log(); return; } use(a); }"

    assert mutate(JS, source, "removed-null-check") == []


def test_optional_chaining_is_removed_in_javascript():
    assert mutate(JS, "function f(a) { return a?.b; }", "removed-null-check") == ["function f(a) { return a.b; }"]


@pytest.mark.parametrize(("spec", "source"), [
    (JS, "function f(n) {\n  if (n < 0) { throw new Error('negative'); }\n  return n;\n}\n"),
    (JAVA, "class C {\n  int f(int n) {\n    if (n < 0) throw new IllegalArgumentException();\n    return n;\n  }\n}\n"),
])
def test_removed_validation_deletes_throwing_checks(spec, source):
    mutants = mutate(spec, source, "removed-validation")

    assert len(mutants) == 1 and "throw" not in mutants[0]


def test_null_checks_count_as_null_checks_not_validation():
    assert mutate(JS, "function f(a) {\n  if (a == null) throw new Error();\n  use(a);\n}\n", "removed-validation") == []


@pytest.mark.parametrize(("spec", "source"), [
    (JS, "function f() { try { g(); } catch (e) { report(e); } }"),
    (CS, "class C { void F() { try { G(); } catch (Exception e) { Report(e); } } }"),
    (JAVA, "class C { void f() { try { g(); } catch (Exception e) { report(e); } } }"),
])
def test_swallowed_error_empties_the_catch_block(spec, source):
    mutants = mutate(spec, source, "swallowed-error")

    assert len(mutants) == 1 and "eport(e)" not in mutants[0] and "{ }" in mutants[0]


def test_already_empty_catch_blocks_are_left_alone():
    assert mutate(JS, "function f() { try { g(); } catch (e) {} }", "swallowed-error") == []


@pytest.mark.parametrize(("spec", "source", "expected"), [
    (JS, "async function f() { const x = await load(); }", "const x = load();"),
    (CS, "class C { async Task F() { var x = await LoadAsync(); } }", "var x = LoadAsync();"),
])
def test_dropped_await(spec, source, expected):
    assert any(expected in m for m in mutate(spec, source, "dropped-await"))


def test_java_has_no_await():
    assert mutate(JAVA, "class C { void f() { g(); } }", "dropped-await") == []


@pytest.mark.parametrize(("spec", "source", "expected"), [
    (JS, "function f(a, b) { transfer(a, b); }", "transfer(b, a)"),
    (CS, "class C { void F(int a, int b) { Transfer(a, b); } }", "Transfer(b, a)"),
    (JAVA, "class C { void f(int a, int b) { transfer(a, b); } }", "transfer(b, a)"),
])
def test_swapped_variables(spec, source, expected):
    assert any(expected in m for m in mutate(spec, source, "swapped-variables"))


def test_arguments_that_are_not_plain_variables_are_not_swapped():
    assert mutate(JS, "function f(a) { g(a, 1); h(a.b, a.c); }", "swapped-variables") == []


@pytest.mark.parametrize(("spec", "source", "declaration"), [
    (JS, "function f() {\n  go();\n}\n", 'const '),
    (CS, "class C {\n  void F() {\n    Go();\n  }\n}\n", 'var '),
    (JAVA, "class C {\n  void f() {\n    go();\n  }\n}\n", 'String '),
])
def test_inserted_secret_adds_an_indented_declaration(spec, source, declaration):
    mutants = mutate(spec, source, "inserted-secret")

    assert len(mutants) == 1
    added = [line for line in mutants[0].splitlines() if declaration in line]
    assert len(added) == 1
    indent = len(added[0]) - len(added[0].lstrip())
    next_line = mutants[0].splitlines()[mutants[0].splitlines().index(added[0]) + 1]
    assert indent == len(next_line) - len(next_line.lstrip())  # same indentation as the code it precedes


def test_inserted_secrets_are_not_real_provider_formats():
    mutant = mutate(JS, "function f() {\n  go();\n}\n", "inserted-secret")[0]

    for prefix in ("AKIA", "ghp_", "sk_live_", "sk-ant-", "xoxb-"):
        assert prefix not in mutant


@pytest.mark.parametrize(("spec", "source", "expected"), [
    (JS, 'function f(db, id) { return db.query("SELECT * FROM users WHERE id = ?", id); }',
     'db.query("SELECT * FROM users WHERE id = " + id)'),
    (JAVA, 'class C { void f(Db db, String id) { db.query("SELECT name FROM t WHERE id = ? AND x = 1", id); } }',
     'db.query("SELECT name FROM t WHERE id = " + id + " AND x = 1")'),
])
def test_sql_concatenation(spec, source, expected):
    assert any(expected in m for m in mutate(spec, source, "sql-concatenation"))


def test_mutations_that_break_the_syntax_are_rejected(monkeypatch):
    from mcc_bench import operators

    def broken(spec, root, source, rng):
        yield operators.Edit("off-by-one", 0, 0, b"{{{", "breaks parsing")

    monkeypatch.setitem(ALL, "off-by-one", broken)

    assert mutate(JS, "function f() {}", "off-by-one") == []


def test_every_operator_runs_on_every_language():
    sources = {
        JS: "async function f(a, b) { if (a == null) return; try { await g(a, b); } catch (e) { log(e); } }",
        CS: "class C { async Task F(string a, string b) { if (a == null) return; try { await G(a, b); } catch (Exception e) { Log(e); } } }",
        JAVA: "class C { void f(String a, String b) { if (a == null) return; try { g(a, b); } catch (Exception e) { log(e); } } }",
    }
    for spec, source in sources.items():
        assert error_count(parse(spec, source.encode()).root_node) == 0
        for operator in ALL:
            mutate(spec, source, operator)  # must not raise


@pytest.mark.parametrize(("path", "language"), [
    ("src/app.js", "javascript"), ("src/App.jsx", "javascript"), ("src/x.ts", "typescript"), ("src/X.tsx", "typescript"),
    ("Api/Controllers/Users.cs", "csharp"), ("src/main/java/a/B.java", "java"),
])
def test_supported_files(path, language):
    assert language_for(path).name == language


@pytest.mark.parametrize("path", [
    "node_modules/x/index.js", "dist/app.js", "src/app.min.js", "src/types.d.ts", "src/app.test.js",
    "tests/Api.Tests/UserTests.cs", "src/test/java/a/BTest.java", "obj/Debug/Foo.g.cs", "README.md", "style.css",
])
def test_excluded_files(path):
    assert language_for(path) is None


def test_inverted_condition_never_writes_a_double_negation():
    source = "function f(a) { if (!a.ok()) { g(); } while (!(a.done)) { h(); } }"

    mutants = mutate(JS, source, "inverted-condition")

    assert not any("!(!" in m or "!!" in m for m in mutants)
    assert any("while (a.done)" in m for m in mutants)
