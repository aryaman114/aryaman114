#!/usr/bin/env python3
"""Build the English dictionary data files.

Sources (both freely redistributable):
  * Princeton WordNet 3.0 (via NLTK) - definitions, examples, synonyms.
    License: dictionary/LICENSE-WordNet.txt
  * dwyl/english-words "words_alpha.txt" - extra headwords (Unlicense).

Usage:
  python3 build_dictionary.py WORDLIST.txt NLTK_DATA_DIR OUTPUT_DIR
"""
import json
import string
import sys
from collections import defaultdict
from pathlib import Path

POS_NAMES = {"n": "noun", "v": "verb", "a": "adjective", "s": "adjective", "r": "adverb"}


def main():
    wordlist, nltk_dir, out_dir = sys.argv[1], sys.argv[2], Path(sys.argv[3])
    import nltk
    nltk.data.path.insert(0, nltk_dir)
    from nltk.corpus import wordnet as wn

    entries = defaultdict(list)
    for syn in wn.all_synsets():
        lemmas = [l.name().replace("_", " ") for l in syn.lemmas()]
        for lemma in syn.lemmas():
            word = lemma.name().replace("_", " ").lower()
            sense = {
                "pos": POS_NAMES[syn.pos()],
                "definition": syn.definition(),
            }
            if syn.examples():
                sense["examples"] = syn.examples()
            synonyms = sorted({w for w in lemmas if w.lower() != word})
            if synonyms:
                sense["synonyms"] = synonyms
            antonyms = sorted({a.name().replace("_", " ") for a in lemma.antonyms()})
            if antonyms:
                sense["antonyms"] = antonyms
            if sense not in entries[word]:
                entries[word].append(sense)

    with open(wordlist, encoding="utf-8") as f:
        for line in f:
            w = line.strip().lower()
            if w and w not in entries:
                entries[w] = []

    out_dir.mkdir(parents=True, exist_ok=True)
    buckets = defaultdict(dict)
    for word in sorted(entries):
        first = word[0]
        key = first if first in string.ascii_lowercase else "other"
        buckets[key][word] = entries[word]
    for key, data in sorted(buckets.items()):
        with open(out_dir / f"{key}.json", "w", encoding="utf-8") as f:
            json.dump(data, f, ensure_ascii=False, separators=(",", ":"))

    defined = sum(1 for v in entries.values() if v)
    stats = {"total_words": len(entries), "words_with_definitions": defined,
             "senses": sum(len(v) for v in entries.values()), "files": sorted(buckets)}
    with open(out_dir / "index.json", "w", encoding="utf-8") as f:
        json.dump(stats, f, indent=2)
    print(json.dumps({k: v for k, v in stats.items() if k != "files"}))


if __name__ == "__main__":
    main()
