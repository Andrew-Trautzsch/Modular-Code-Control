"""Benchmark case generators for Modular Code Control.

A benchmark case is one known bug at an exact location. Cases come from two sources: bugs planted on purpose
(``seeded``, by the mutation injector) and real bugs found in git history (``szz``). Every case is labelled
``dev`` or ``heldout``; held-out cases are never used while improving tools, only in the final evaluation.
"""

__version__ = "0.1.0"
