"""Exact source-anchor guard helpers; discovery authority is the Roslyn compiler facts.
The lexical mask is only used to locate a previously compiler-hashed helper body.
"""
from __future__ import annotations
from hashlib import sha256
import re

MASK = re.compile(r'//[^\n]*|/\*.*?\*/|@"(?:""|[^"])*"|"(?:\\.|[^"\\])*"|\'(?:\\.|[^\'\\])*\'', re.S)

def digest(text: str) -> str:
    return sha256(text.encode("utf-8")).hexdigest()


def mask_source(source: str) -> str:
    return MASK.sub(lambda match: " " * len(match.group()), source)


def close(text: str, start: int, opening: str, closing: str) -> int | None:
    depth = 1
    while start < len(text):
        depth += (text[start] == opening) - (text[start] == closing)
        start += 1
        if depth == 0:
            return start
    return None
