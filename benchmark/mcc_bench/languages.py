"""Which files are mutated, how they are parsed, and the syntax differences between the supported languages."""

from __future__ import annotations

from dataclasses import dataclass
from pathlib import PurePosixPath

from tree_sitter import Node, Parser
from tree_sitter_language_pack import get_parser


@dataclass(frozen=True)
class LanguageSpec:
    name: str
    """Language name recorded in cases, e.g. ``javascript``."""
    parser: str
    """tree-sitter grammar name, e.g. ``tsx``."""
    call_types: frozenset[str]
    argument_list_types: frozenset[str]
    function_body_parents: frozenset[str]
    """Node types whose ``body`` field is a function body (where a secret can be inserted)."""
    null_literals: frozenset[str]
    secret_declaration: str
    """Local variable declaration with ``{name}`` and ``{value}`` placeholders."""
    has_await: bool
    parenthesized_conditions: bool
    """True when an ``if`` condition node includes its parentheses (JS, Java); false when it is the bare expression (C#)."""


_JS = dict(
    call_types=frozenset({"call_expression"}),
    argument_list_types=frozenset({"arguments"}),
    function_body_parents=frozenset({"function_declaration", "function_expression", "arrow_function", "method_definition", "generator_function_declaration"}),
    null_literals=frozenset({"null", "undefined"}),
    secret_declaration='const {name} = "{value}";',
    has_await=True,
    parenthesized_conditions=True,
)

LANGUAGES: dict[str, LanguageSpec] = {
    ".js": LanguageSpec("javascript", "javascript", **_JS),
    ".jsx": LanguageSpec("javascript", "javascript", **_JS),
    ".mjs": LanguageSpec("javascript", "javascript", **_JS),
    ".cjs": LanguageSpec("javascript", "javascript", **_JS),
    ".ts": LanguageSpec("typescript", "typescript", **_JS),
    ".tsx": LanguageSpec("typescript", "tsx", **_JS),
    ".cs": LanguageSpec(
        "csharp", "csharp",
        call_types=frozenset({"invocation_expression"}),
        argument_list_types=frozenset({"argument_list"}),
        function_body_parents=frozenset({"method_declaration", "constructor_declaration", "local_function_statement"}),
        null_literals=frozenset({"null_literal"}),
        secret_declaration='var {name} = "{value}";',
        has_await=True,
        parenthesized_conditions=False,
    ),
    ".java": LanguageSpec(
        "java", "java",
        call_types=frozenset({"method_invocation"}),
        argument_list_types=frozenset({"argument_list"}),
        function_body_parents=frozenset({"method_declaration", "constructor_declaration"}),
        null_literals=frozenset({"null_literal"}),
        secret_declaration='String {name} = "{value}";',
        has_await=False,
        parenthesized_conditions=True,
    ),
}

# Not worth mutating: generated, vendored, minified, build output, and tests (a bug planted in a test isn't
# what reviewers are measured on).
_EXCLUDED_DIRS = {"node_modules", "dist", "build", "out", "bin", "obj", "vendor", "third_party", "coverage", ".git",
                  "test", "tests", "__tests__", "spec", "specs", "migrations", "generated", "target"}
_EXCLUDED_SUFFIXES = (".min.js", ".d.ts", ".test.js", ".test.ts", ".test.tsx", ".spec.js", ".spec.ts", ".spec.tsx",
                      ".designer.cs", ".g.cs", ".generated.cs", "tests.cs", "test.cs", "test.java", "tests.java")


def language_for(path: str) -> LanguageSpec | None:
    """The language of a repository file, or None if it is unsupported or excluded."""
    posix = PurePosixPath(path)
    if any(part.lower() in _EXCLUDED_DIRS for part in posix.parts[:-1]):
        return None
    lower = path.lower()
    if lower.endswith(_EXCLUDED_SUFFIXES):
        return None
    return LANGUAGES.get(posix.suffix.lower())


_parsers: dict[str, Parser] = {}


def parse(spec: LanguageSpec, source: bytes):
    if spec.parser not in _parsers:
        _parsers[spec.parser] = get_parser(spec.parser)
    return _parsers[spec.parser].parse(source)


def walk(node: Node):
    """Every node in the tree, depth first."""
    stack = [node]
    while stack:
        current = stack.pop()
        yield current
        stack.extend(reversed(current.children))


def error_count(node: Node) -> int:
    return sum(1 for n in walk(node) if n.type == "ERROR" or n.is_missing)
