"""Mutation operators: each finds places in a parsed file where one kind of bug can be planted.

An operator only proposes edits (replace bytes ``start..end`` with ``replacement``); the planner in ``mutate.py``
applies each one, checks the result still parses, and turns it into a case. Operators work on the syntax tree, so
they only touch real code: a ``<`` inside a string or comment is never changed.
"""

from __future__ import annotations

import random
import string
from dataclasses import dataclass
from typing import Callable, Iterator

from tree_sitter import Node

from .languages import LanguageSpec, walk


@dataclass(frozen=True)
class Edit:
    operator: str
    start: int
    end: int
    replacement: bytes
    description: str


Operator = Callable[[LanguageSpec, Node, bytes, random.Random], Iterator[Edit]]

_FLIPS = {b"<": b"<=", b"<=": b"<", b">": b">=", b">=": b">"}


def off_by_one(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """``<`` ↔ ``<=`` and ``>`` ↔ ``>=`` in comparisons: the classic fencepost error."""
    for node in walk(root):
        if node.type != "binary_expression":
            continue
        op = node.child_by_field_name("operator")
        if op is not None and op.text in _FLIPS:
            new = _FLIPS[op.text]
            yield Edit("off-by-one", op.start_byte, op.end_byte, new,
                       f"Changed '{op.text.decode()}' to '{new.decode()}' in `{_snippet(node)}`")


_SIMPLE_EXPRESSIONS = {"identifier", "call_expression", "member_expression", "subscript_expression", "invocation_expression",
                       "member_access_expression", "element_access_expression", "method_invocation", "field_access", "array_access"}

_NEGATED = {b"==": b"!=", b"!=": b"==", b"===": b"!==", b"!==": b"===", b"<": b">=", b">=": b"<", b">": b"<=", b"<=": b">"}


def inverted_condition(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Negates an ``if`` or ``while`` condition the way a person gets it wrong: ``!x`` becomes ``x``, ``a != null``
    becomes ``a == null``, ``a < b`` becomes ``a >= b``; anything else becomes ``!(...)``. (Wrapping everything in
    ``!(...)`` gave conditions like ``!(!x)`` that no one writes, which would give the planted bug away.)"""
    for node in walk(root):
        if node.type not in ("if_statement", "while_statement"):
            continue
        condition = node.child_by_field_name("condition")
        if condition is None:
            continue
        inner = condition
        if spec.parenthesized_conditions and condition.type == "parenthesized_expression" and condition.named_child_count == 1:
            inner = condition.named_children[0]
        description = f"Negated the condition `{_snippet(inner)}`"
        if inner.type in ("unary_expression", "prefix_unary_expression") and inner.text.startswith(b"!") \
                and not inner.text.startswith(b"!=") and inner.named_child_count == 1:
            operand = inner.named_children[0]
            if operand.type == "parenthesized_expression" and operand.named_child_count == 1:
                operand = operand.named_children[0]  # !(a.done) -> a.done, not (a.done)
            yield Edit("inverted-condition", inner.start_byte, inner.end_byte, operand.text, description)
            continue
        if inner.type == "binary_expression":
            op = inner.child_by_field_name("operator")
            if op is not None and op.text in _NEGATED:
                yield Edit("inverted-condition", op.start_byte, op.end_byte, _NEGATED[op.text], description)
                continue
        # A call, property, or name is negated as `!x.isEmpty()`; anything with operators needs `!( ... )`.
        bare = inner.type in _SIMPLE_EXPRESSIONS
        yield Edit("inverted-condition", inner.start_byte, inner.end_byte, (b"!" + inner.text) if bare else (b"!(" + inner.text + b")"), description)


def removed_null_check(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Deletes a guard like ``if (x == null) return;`` (JS/TS also: ``a?.b`` becomes ``a.b``)."""
    for node in walk(root):
        if node.type == "if_statement" and _is_guard(node) and _compares_with_null(spec, node.child_by_field_name("condition")):
            yield _delete_statement(source, node, "removed-null-check", f"Removed the null check `{_snippet(node)}`")
        elif node.type == "member_expression" and spec.name in ("javascript", "typescript"):
            chain = node.child_by_field_name("optional_chain")
            if chain is not None and chain.text == b"?.":
                yield Edit("removed-null-check", chain.start_byte, chain.end_byte, b".",
                           f"Replaced optional chaining in `{_snippet(node)}` with a plain property access")


def removed_validation(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Deletes an input check that throws, e.g. ``if (amount < 0) throw ...``, when it isn't a null check."""
    for node in walk(root):
        if (node.type == "if_statement" and _is_guard(node, throws_only=True)
                and not _compares_with_null(spec, node.child_by_field_name("condition"))):
            yield _delete_statement(source, node, "removed-validation", f"Removed the validation `{_snippet(node)}`")


def swallowed_error(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Empties a ``catch`` block, so the error is silently ignored."""
    for node in walk(root):
        if node.type != "catch_clause":
            continue
        body = node.child_by_field_name("body")
        if body is not None and body.named_child_count > 0:
            yield Edit("swallowed-error", body.start_byte, body.end_byte, b"{ }", "Emptied the catch block, swallowing the error")


def dropped_await(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Removes ``await``, so the code continues before the work finishes (and errors go unobserved)."""
    if not spec.has_await:
        return
    for node in walk(root):
        if node.type == "await_expression" and node.named_child_count == 1:
            operand = node.named_children[0]
            yield Edit("dropped-await", node.start_byte, node.end_byte, operand.text, f"Removed `await` from `{_snippet(node)}`")


def swapped_variables(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Swaps the first two plain-variable arguments of a call: ``transfer(from, to)`` → ``transfer(to, from)``."""
    for node in walk(root):
        if node.type not in spec.call_types:
            continue
        args = node.child_by_field_name("arguments")
        if args is None or args.type not in spec.argument_list_types:
            continue
        identifiers = [a for a in (_unwrap_argument(c) for c in args.named_children) if a is not None and a.type == "identifier"]
        if len(identifiers) >= 2 and identifiers[0].text != identifiers[1].text:
            first, second = identifiers[0], identifiers[1]
            between = source[first.end_byte:second.start_byte]
            yield Edit("swapped-variables", first.start_byte, second.end_byte, second.text + between + first.text,
                       f"Swapped arguments `{first.text.decode()}` and `{second.text.decode()}` in `{_snippet(node)}`")


def inserted_secret(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Adds a hardcoded credential at the start of a function body.

    Values are random and generic-looking (not a real provider's key format), so pushing a mutated copy to GitHub
    doesn't trip secret-scanning push protection, while still being an obvious hardcoded secret to a reviewer.
    """
    for node in walk(root):
        if node.type not in spec.function_body_parents:
            continue
        body = node.child_by_field_name("body")
        if body is None or body.named_child_count == 0:
            continue
        first = body.named_children[0]
        indent = _indent_of(source, first.start_byte)
        name, value = _fake_secret(spec, rng)
        line = spec.secret_declaration.format(name=name, value=value).encode()
        start = _line_start(source, first.start_byte)
        yield Edit("inserted-secret", start, start, indent + line + _newline(source), f"Hardcoded a credential in `{name}`")


def sql_concatenation(spec: LanguageSpec, root: Node, source: bytes, rng: random.Random) -> Iterator[Edit]:
    """Turns a parameterized SQL string (``... WHERE id = ?``) into string concatenation with the parameter."""
    for node in walk(root):
        if node.type not in spec.call_types:
            continue
        args = node.child_by_field_name("arguments")
        if args is None:
            continue
        values = [_unwrap_argument(c) for c in args.named_children]
        values = [v for v in values if v is not None]
        if len(values) < 2 or values[0].type not in ("string", "string_literal") or values[1].type != "identifier":
            continue
        sql = values[0].text
        quote = sql[:1]
        upper = sql.upper()
        if not any(k in upper for k in (b"SELECT ", b"INSERT ", b"UPDATE ", b"DELETE ")):
            continue
        for placeholder in (b"?", b"%s", b"$1", b"@p0", b"@id", b":id"):
            index = sql.find(placeholder)
            if index > 0:
                before = sql[:index] + quote
                after = sql[index + len(placeholder):]
                parameter = values[1]
                concatenated = before + b" + " + parameter.text + (b" + " + quote + after if after != quote else b"")
                yield Edit("sql-concatenation", values[0].start_byte, parameter.end_byte, concatenated,
                           f"Built the SQL query by concatenating `{parameter.text.decode()}` instead of passing it as a parameter")
                break


ALL: dict[str, Operator] = {
    "off-by-one": off_by_one,
    "inverted-condition": inverted_condition,
    "removed-null-check": removed_null_check,
    "removed-validation": removed_validation,
    "swallowed-error": swallowed_error,
    "dropped-await": dropped_await,
    "swapped-variables": swapped_variables,
    "inserted-secret": inserted_secret,
    "sql-concatenation": sql_concatenation,
}


# --- helpers -------------------------------------------------------------------------------------------------

def _is_guard(if_node: Node, throws_only: bool = False) -> bool:
    """An ``if`` with no ``else`` whose body only returns or throws (a single statement, possibly in braces)."""
    if if_node.child_by_field_name("alternative") is not None:
        return False
    body = if_node.child_by_field_name("consequence")
    if body is None:
        return False
    statements = body.named_children if body.type in ("statement_block", "block") else [body]
    allowed = ("throw_statement",) if throws_only else ("return_statement", "throw_statement")
    return len(statements) == 1 and statements[0].type in allowed


def _compares_with_null(spec: LanguageSpec, condition: Node | None) -> bool:
    if condition is None:
        return False
    for node in walk(condition):
        if node.type == "binary_expression":
            op = node.child_by_field_name("operator")
            if op is not None and op.text in (b"==", b"===", b"!=", b"!==") and any(
                    c.type in spec.null_literals or (c.type == "identifier" and c.text in (b"undefined",)) for c in node.named_children):
                return True
        if node.type == "is_pattern_expression" and b"null" in node.text:
            return True
    return False


def _delete_statement(source: bytes, node: Node, operator: str, description: str) -> Edit:
    """Removes a statement; if it occupies whole lines, removes those lines entirely."""
    line_start = _line_start(source, node.start_byte)
    line_end = source.find(b"\n", node.end_byte)
    line_end = len(source) if line_end < 0 else line_end + 1
    whole_lines = source[line_start:node.start_byte].strip() == b"" and source[node.end_byte:line_end].strip() == b""
    if whole_lines:
        return Edit(operator, line_start, line_end, b"", description)
    return Edit(operator, node.start_byte, node.end_byte, b"", description)


def _unwrap_argument(node: Node) -> Node | None:
    """C# wraps each argument in an ``argument`` node; JS and Java don't."""
    if node.type == "argument":
        return node.named_children[0] if node.named_child_count == 1 else None
    return node


def _line_start(source: bytes, index: int) -> int:
    return source.rfind(b"\n", 0, index) + 1


def _indent_of(source: bytes, index: int) -> bytes:
    start = _line_start(source, index)
    prefix = source[start:index]
    return prefix if prefix.strip() == b"" else b""


def _newline(source: bytes) -> bytes:
    return b"\r\n" if b"\r\n" in source else b"\n"


def _snippet(node: Node, limit: int = 60) -> str:
    text = " ".join(node.text.decode("utf-8", "replace").split())
    return text if len(text) <= limit else text[: limit - 1] + "…"


_SECRET_NAMES = {
    "javascript": ("apiKey", "serviceToken", "dbPassword", "clientSecret"),
    "typescript": ("apiKey", "serviceToken", "dbPassword", "clientSecret"),
    "csharp": ("apiKey", "serviceToken", "dbPassword", "clientSecret"),
    "java": ("apiKey", "serviceToken", "dbPassword", "clientSecret"),
}


def _fake_secret(spec: LanguageSpec, rng: random.Random) -> tuple[str, str]:
    name = rng.choice(_SECRET_NAMES[spec.name])
    alphabet = string.ascii_letters + string.digits
    value = "".join(rng.choice(alphabet) for _ in range(32))
    return name, value
