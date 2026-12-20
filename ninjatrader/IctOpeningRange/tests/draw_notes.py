"""Close-up of the emoji note boxes, drawn from the strategy's own drawing calls (tests/TestRunner.cs --dump).

Usage: python3 draw_notes.py chart.json notes.html
Then screenshot notes.html (tests/shoot.js) to get notes-example.png.
The left panel is the scripted day; the right panel shows every note type with the default colours.
Note boxes follow NinjaTrader's Draw.Text: the note type's colour at the note box opacity (35 %), the chart's
text colour, stacked by pixel offsets above the candle (highs) or below it (lows).
"""
import html
import json
import sys

COLOURS = {"Orange": "#FFA500", "DodgerBlue": "#1E90FF", "Gold": "#FFD700", "LimeGreen": "#32CD32", "Red": "#FF0000",
           "Gray": "#808080", "Crimson": "#DC143C", "Aqua": "#00FFFF", "White": "#E6E6E6"}
OPACITY = 0.25
# text font first, emoji font only for the emoji (otherwise digits and spaces come from the emoji font)
FONT = "'Segoe UI', 'DejaVu Sans', Arial, sans-serif, 'Segoe UI Emoji', 'Noto Color Emoji'"


def main(src, out):
    data = json.load(open(src))
    bars = [b for b in data["bars"] if "09:58" <= b[1] <= "10:44"]
    first, last = bars[0][0], bars[-1][0]
    draws = data["draw"]
    notes = [d for d in draws if d["kind"] == "Text" and "_n_" in d["tag"]]

    W, H = 820, 560
    left, right, top, bottom = 64, 20, 30, 40
    lo = min(b[4] for b in bars) - 6
    hi = max(b[3] for b in bars) + 4
    xw = (W - left - right) / (last - first + 1)

    def X(i):
        return left + (i - first + 0.5) * xw

    def Y(p):
        return top + (hi - p) / (hi - lo) * (H - top - bottom)

    svg = []
    # grid and price axis
    p = int(lo) - int(lo) % 10
    while p <= hi:
        if p >= lo:
            svg.append('<line x1="%d" x2="%d" y1="%.1f" y2="%.1f" stroke="#262626"/>' % (left, W - right, Y(p), Y(p)))
            svg.append('<text x="%d" y="%.1f" fill="#9a9a9a" font-size="11" text-anchor="end">%d</text>' % (left - 6, Y(p) + 4, p))
        p += 10
    for b in bars:
        if b[1].endswith(("00", "15", "30", "45")):
            svg.append('<text x="%.1f" y="%d" fill="#9a9a9a" font-size="11" text-anchor="middle">%s</text>' % (X(b[0]), H - 18, b[1]))

    # range box (the part in view) and the trade's order lines
    for d in draws:
        if d["tag"].endswith("AM_box"):
            x1, x2 = X(max(d["b1"], first)) - xw / 2, X(min(d["b2"], last)) + xw / 2
            if x2 > x1:
                svg.append('<rect x="%.1f" y="%.1f" width="%.1f" height="%.1f" fill="#808080" fill-opacity="0.2"/>'
                           % (x1, Y(d["y1"]), x2 - x1, Y(d["y2"]) - Y(d["y1"])))
    for suffix, colour, label in (("S0_en", "#FFD700", "AM sell 21007.00 x5"), ("S0_sl", "#FF0000", "Stop 21026.00"),
                                  ("S0_tp", "#32CD32", "Target 20965.00 (-1.0 SD)")):
        d = next(x for x in draws if x["tag"].endswith(suffix))
        x1, x2 = X(max(d["b1"], first)), X(min(d["b2"], last))
        svg.append('<line x1="%.1f" x2="%.1f" y1="%.1f" y2="%.1f" stroke="%s" stroke-width="1"/>' % (x1, x2, Y(d["y1"]), Y(d["y1"]), colour))
        svg.append('<text x="%.1f" y="%.1f" fill="%s" font-size="11" text-anchor="middle">%s</text>'
                   % ((x1 + x2) / 2, Y(d["y1"]) - 4, colour, label))

    # note level lines (dotted, in the note's colour)
    for d in draws:
        if d["tag"].endswith("_line") and "_n_" in d["tag"]:
            x1, x2 = X(max(d["b1"], first)) - xw / 2, X(min(d["b2"], last)) + xw / 2
            if x2 > x1:
                svg.append('<line x1="%.1f" x2="%.1f" y1="%.1f" y2="%.1f" stroke="%s" stroke-width="1.2" stroke-dasharray="2,3"/>'
                           % (x1, x2, Y(d["y1"]), Y(d["y1"]), COLOURS.get(d["brush"], "#888")))

    # candles
    for i, _, o, h, l, c in bars:
        col = "#26a69a" if c >= o else "#ef5350"
        svg.append('<line x1="%.1f" x2="%.1f" y1="%.1f" y2="%.1f" stroke="%s"/>' % (X(i), X(i), Y(h), Y(l), col))
        svg.append('<rect x="%.1f" y="%.1f" width="%.1f" height="%.1f" fill="%s"/>'
                   % (X(i) - xw * 0.35, Y(max(o, c)), xw * 0.7, max(abs(Y(o) - Y(c)), 1), col))

    # notes: centred on the candle, pixel offset from the high (above) / low (below), as NinjaTrader draws them
    body = []
    for d in notes:
        if not first <= d["b1"] <= last:
            continue
        off = d["y2"]
        cy = Y(d["y1"]) - off * 1.3   # 1.3: the 8 pt NinjaTrader text is drawn at 11 px here
        body.append(note_div(X(d["b1"]), cy, d["text"], COLOURS.get(d["brush"], "#888")))

    legend = [
        ("\U0001F53AAM high", "Orange", "AM range high swept"),
        ("\U0001F53BLOR low", "DodgerBlue", "London range low swept"),
        ("\U0001F3AFNYKZ +1.0", "Gold", "NY kill zone +1.0 SD reached"),
        ("\u2705AM +415", "LimeGreen", "AM trade won (+$415)"),
        ("\u274CPM -198", "Red", "PM trade lost (-$198)"),
        ("\u23F9ASIA +42", "LimeGreen", "Asia trade closed at flatten"),
    ]
    rows = "".join('<div class="row"><span class="nb" style="background:%s">%s</span><span class="what">%s</span></div>'
                   % (rgba(COLOURS[c]), html.escape(t), html.escape(w)) for t, c, w in legend)

    page = """<!DOCTYPE html><html><head><meta charset="utf-8"><style>
body{margin:0;background:#141414;font-family:%s;color:#e6e6e6}
.wrap{display:flex;gap:18px;padding:16px}
.chart{position:relative;width:%dpx;height:%dpx;background:#141414;border:1px solid #333}
.chart svg{position:absolute;left:0;top:0}
.n{position:absolute;transform:translate(-50%%,-50%%);white-space:nowrap;font-size:11px;padding:1px 3px;color:#e6e6e6}
.panel{width:440px;border:1px solid #333;padding:14px 16px;background:#181818}
h2{font-size:15px;margin:0 0 4px 0;font-weight:600}
.sub{font-size:12px;color:#9a9a9a;margin:0 0 14px 0;line-height:1.4}
.row{display:flex;align-items:center;justify-content:space-between;margin:9px 0}
.nb{font-size:11px;padding:1px 3px;white-space:nowrap}
.what{font-size:12px;color:#9a9a9a;margin-left:10px;text-align:right}
.title{font-size:13px;color:#cfcfcf;padding:0 16px;margin-top:12px}
</style></head><body>
<div class="title">IctOpeningRangeStrategy - compact note boxes (scripted MNQ day, made-up prices, New York time)</div>
<div class="wrap">
<div class="chart"><svg width="%d" height="%d">%s</svg>%s</div>
<div class="panel"><h2>Note boxes</h2>
<p class="sub">Each note box sits <b>on the price</b> that was taken or reached (the range high / low, the SD level,
the exit price), over the candle where it happened, with a short dotted line at that level.
Compact (the default): emoji + range + what, no prices, light box (25%% opacity, no border).
"Detailed" adds the prices; "At the candle" puts the boxes above / below the candle instead (settings group 14).</p>%s</div>
</div></body></html>""" % (FONT, W, H, W, H, "".join(svg), "".join(body), rows)
    open(out, "w", encoding="utf-8").write(page)


def rgba(hex_colour):
    r, g, b = int(hex_colour[1:3], 16), int(hex_colour[3:5], 16), int(hex_colour[5:7], 16)
    return "rgba(%d,%d,%d,%.2f)" % (r, g, b, OPACITY)


def note_div(x, y, text, colour):
    return '<div class="n" style="left:%.1fpx;top:%.1fpx;background:%s">%s</div>' % (x, y, rgba(colour), html.escape(text))


if __name__ == "__main__":
    main(sys.argv[1], sys.argv[2])
