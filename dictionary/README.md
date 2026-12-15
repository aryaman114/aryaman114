# English Dictionary

A free, offline English dictionary with **449,360 words**: 147,306 have full definitions, and every entry
lists its part of speech, with example sentences, synonyms and antonyms where available.

## Use it

**Command line**
```bash
python3 lookup.py serendipity     # one word
python3 lookup.py                 # interactive mode
```

**In the browser**
```bash
python3 -m http.server 8000       # run inside this folder, then open http://localhost:8000
```

**In your own code**: `data/<letter>.json` maps each word to a list of senses:
```json
{"happy": [{"pos": "adjective", "definition": "enjoying or showing or marked by joy or pleasure",
            "examples": ["a happy smile"], "antonyms": ["unhappy"]}]}
```

## Sources and licenses

This is an independent dictionary. It is not affiliated with or derived from the Oxford English Dictionary.

- Definitions, examples, synonyms and antonyms come from **Princeton WordNet 3.0**. Its license is in
  [`LICENSE-WordNet.txt`](LICENSE-WordNet.txt).
- The extra headwords without definitions come from [dwyl/english-words](https://github.com/dwyl/english-words)
  (Unlicense / public domain).

Rebuild the data with `scripts/build_dictionary.py` (run it with no arguments for usage).
