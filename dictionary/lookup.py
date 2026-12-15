#!/usr/bin/env python3
"""Look up words:  python3 lookup.py serendipity   |   python3 lookup.py  (interactive)"""
import json
import string
import sys
from pathlib import Path

DATA = Path(__file__).resolve().parent / "data"
_cache = {}


def load(word):
    key = word[0] if word[0] in string.ascii_lowercase else "other"
    if key not in _cache:
        with open(DATA / f"{key}.json", encoding="utf-8") as f:
            _cache[key] = json.load(f)
    return _cache[key]


def show(word):
    word = word.strip().lower()
    if not word:
        return
    data = load(word)
    if word not in data:
        close = [w for w in data if w.startswith(word)][:10]
        print(f"'{word}' not found." + (f" Did you mean: {', '.join(close)}" if close else ""))
        return
    senses = data[word]
    print(f"\n{word.upper()}")
    if not senses:
        print("  (recognised English word - no definition available)")
    for i, s in enumerate(senses, 1):
        print(f"  {i}. ({s['pos']}) {s['definition']}")
        for ex in s.get("examples", []):
            print(f'       e.g. "{ex}"')
        if s.get("synonyms"):
            print(f"       synonyms: {', '.join(s['synonyms'])}")
        if s.get("antonyms"):
            print(f"       antonyms: {', '.join(s['antonyms'])}")
    print()


if __name__ == "__main__":
    if len(sys.argv) > 1:
        show(" ".join(sys.argv[1:]))
    else:
        try:
            while True:
                show(input("word> "))
        except (EOFError, KeyboardInterrupt):
            print()
