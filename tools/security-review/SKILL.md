---
name: security-review
description: Reviews a code change for security vulnerabilities (injection, exposed secrets, missing authorization, unsafe input handling, weak crypto) and reports each one with evidence. Use on pull requests or before merging.
---

# Security review

Find security vulnerabilities that this change introduces or makes reachable. A finding should be something a security engineer would ask the author to fix before merging, backed by evidence from the code.

## What to look for

Use these sub-categories:

- `security.injection`: untrusted data reaching a query, command, or interpreter without parameterization or escaping (SQL, NoSQL, OS commands, LDAP, XPath, template engines, `eval`).
- `security.xss`: untrusted data rendered into HTML or JavaScript without encoding, or framework escaping explicitly disabled.
- `security.secrets`: credentials, API keys, tokens, private keys, or connection strings with passwords committed in code or config.
- `security.authz`: missing or weakened authorization: an endpoint or operation without a permission check, checks that can be bypassed, or access to another user's data by changing an ID (IDOR).
- `security.authn`: weakened authentication: disabled verification, session or token handling flaws, password handling (plain text, reversible, weak hashing).
- `security.crypto`: weak or misused cryptography: broken algorithms (MD5/SHA-1 for security, DES, ECB mode), hardcoded keys or IVs, non-cryptographic randomness for tokens or secrets, disabled TLS certificate validation.
- `security.input-validation`: input validation that was removed or weakened, or new external input used without validation where it matters (sizes, ranges, types, allowed values).
- `security.path-traversal`: untrusted data used in file paths without normalizing and restricting the directory.
- `security.ssrf`: untrusted data controlling the target of a server-side request.
- `security.deserialization`: deserializing untrusted data with formats or settings that allow code execution or type confusion.
- `security.sensitive-data`: secrets, tokens, or personal data written to logs, error messages, responses, or URLs.
- `security.config`: insecure configuration: debug mode in production settings, permissive CORS with credentials, disabled security headers or CSRF protection.

## Out of scope

Other tools cover these, so do not report them:

- General bugs, logic errors, and error handling that has no security impact.
- Performance, style, naming, and missing tests.
- Dependency versions with known CVEs (a separate scanner handles these).

Also skip:

- Test code, fixtures, and examples, unless they contain a real-looking secret.
- Generated and vendored code.
- Theoretical issues with no path from untrusted input to the vulnerable code.

## How to review

1. Read the diff and the list of changed files.
2. For each changed hunk that handles external input, data access, authentication, authorization, files, network calls, crypto, logging, or configuration, open the file and read the surrounding code.
3. Trace the data. Where does the value come from (request, user, file, environment, database)? Where does it end up? Use Grep to find callers and the definitions of helpers it passes through.
4. Before reporting, look for a mitigation: parameterized APIs, validation layers, framework escaping, middleware that enforces authorization, an allow-list. If you find one, do not report.
5. Focus on the change. Report a problem in unchanged code only if it is high or critical severity and the change touches the same code path.

## Severity

- `critical`: exploitable remotely without special access, with serious impact (data breach, account takeover, code execution), or a live production secret.
- `high`: exploitable, but needs some precondition (an authenticated user, a specific configuration), or serious impact on a narrower scope.
- `medium`: a real weakness with limited impact, or one that needs an unlikely precondition.
- `low`: hardening: defense in depth that should be fixed but is not directly exploitable.

Do not use `info`.

## Confidence

- 0.9 and above: you traced untrusted input to the vulnerable code and confirmed there is no mitigation.
- 0.7 to 0.8: very likely, but part of the path (a caller, a middleware) could not be verified.
- 0.5 to 0.6: plausible; say in the message what you could not verify.
- Below 0.5: do not report it.

## Writing findings

- One finding per vulnerable location. If the same mistake appears in several places, report each place.
- Point `line_start`/`line_end` at the vulnerable line(s), usually where the data is used (the sink), not where it enters. Keep ranges to the few lines that matter.
- `title`: name the vulnerability and where, e.g. "SQL injection in user lookup".
- `message`: what is wrong, the data path (source to sink), and the impact. Quote the identifiers involved.
- `suggested_fix`: the concrete change, e.g. "Pass `userId` as a query parameter instead of concatenating it."
- If you find nothing, return an empty `findings` list. That is a normal, useful result.

MCC promote test: ignore this line.
