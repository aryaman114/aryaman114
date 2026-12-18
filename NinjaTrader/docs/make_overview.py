# Builds an illustrative overview of the IctAsiaSweepMss strategy as HTML/SVG.
import html

BG="#0f1117"; GRID="#1f2430"; TXT="#d7dbe3"; MUTED="#8a93a6"
UP="#26a69a"; DN="#ef5350"
ASIA="#9370db"; LON="#1e90ff"; NY="#ffa500"; LC="#808080"
ERLH="#ff4d4d"; ERLL="#32cd32"; STL="#daa520"; EQ="#9370db"
BULLF="#2e8b57"; BEARF="#cd5c5c"; OB="#4682b4"; OTE="#ffd700"; MSS="#ffffff"
SWEEP="#ff00ff"; ENTRY="#00bfff"; SL="#ff3b3b"; TP="#32cd32"; IRL="#ff69b4"; LRULE="#00ffff"

def esc(s): return html.escape(s)

class Chart:
    def __init__(s, x, y, w, h, candles, pmin, pmax, t0_label=None):
        s.x,s.y,s.w,s.h=x,y,w,h; s.c=candles; s.pmin,s.pmax=pmin,pmax
        s.n=len(candles); s.step=w/s.n; s.out=[]
    def X(s,i): return s.x+(i+0.5)*s.step
    def XL(s,i): return s.x+i*s.step
    def Y(s,p): return s.y+(s.pmax-p)/(s.pmax-s.pmin)*s.h
    def grid(s, every, fmt=lambda p:f"{p:,.0f}"):
        p=(int(s.pmin/every)+1)*every
        while p<s.pmax:
            y=s.Y(p); s.out.append(f'<line x1="{s.x}" y1="{y:.1f}" x2="{s.x+s.w}" y2="{y:.1f}" stroke="{GRID}" stroke-width="1"/>')
            s.out.append(f'<text x="{s.x+s.w+6}" y="{y+4:.1f}" fill="{MUTED}" font-size="11">{fmt(p)}</text>'); p+=every
    def times(s, labels):
        for i,l in labels:
            s.out.append(f'<text x="{s.XL(i):.1f}" y="{s.y+s.h+16}" fill="{MUTED}" font-size="11" text-anchor="middle">{l}</text>')
    def box(s,i0,i1,p0,p1,col,op=0.12,stroke=None,dash=None,sw=1.2):
        x0,x1=s.XL(i0),s.XL(i1+1); y0,y1=s.Y(max(p0,p1)),s.Y(min(p0,p1))
        d=f' stroke-dasharray="{dash}"' if dash else ''
        s.out.append(f'<rect x="{x0:.1f}" y="{y0:.1f}" width="{x1-x0:.1f}" height="{y1-y0:.1f}" fill="{col}" fill-opacity="{op}" stroke="{stroke or col}" stroke-width="{sw}"{d}/>')
    def band(s,i0,i1,col,label,op=0.07):
        x0,x1=s.XL(i0),s.XL(i1+1)
        s.out.append(f'<rect x="{x0:.1f}" y="{s.y}" width="{x1-x0:.1f}" height="{s.h}" fill="{col}" fill-opacity="{op}"/>')
        s.out.append(f'<text x="{(x0+x1)/2:.1f}" y="{s.y+16}" fill="{col}" font-size="13" font-weight="700" text-anchor="middle">{esc(label)}</text>')
    def hline(s,i0,i1,p,col,dash=None,sw=1.6,label=None,lpos="end",above=True,fs=11,lx=None,bold=False):
        x0=s.XL(i0) if i0 is not None else s.x; x1=s.XL(i1+1) if i1 is not None else s.x+s.w
        d=f' stroke-dasharray="{dash}"' if dash else ''
        y=s.Y(p); s.out.append(f'<line x1="{x0:.1f}" y1="{y:.1f}" x2="{x1:.1f}" y2="{y:.1f}" stroke="{col}" stroke-width="{sw}"{d}/>')
        if label:
            tx = lx if lx is not None else (x1-4 if lpos=="end" else x0+4)
            anc = "end" if lpos=="end" else "start"
            fw=' font-weight="700"' if bold else ''
            s.out.append(f'<text x="{tx:.1f}" y="{y-5 if above else y+13:.1f}" fill="{col}" font-size="{fs}" text-anchor="{anc}"{fw}>{esc(label)}</text>')
    def text(s,i,p,t,col,fs=11,anchor="middle",dy=0,bold=False):
        fw=' font-weight="700"' if bold else ''
        s.out.append(f'<text x="{s.X(i):.1f}" y="{s.Y(p)+dy:.1f}" fill="{col}" font-size="{fs}" text-anchor="{anchor}"{fw}>{esc(t)}</text>')
    def arrow(s,i,p,col,down=True,label=None):
        x=s.X(i); y=s.Y(p)
        if down: pts=f"{x-7},{y-16} {x+7},{y-16} {x},{y-4}"; ty=y-22
        else: pts=f"{x-7},{y+16} {x+7},{y+16} {x},{y+4}"; ty=y+32
        s.out.append(f'<polygon points="{pts}" fill="{col}"/>')
        if label: s.out.append(f'<text x="{x:.1f}" y="{ty:.1f}" fill="{col}" font-size="12" font-weight="700" text-anchor="middle">{esc(label)}</text>')
    def dot(s,i,p,col,r=3.5):
        s.out.append(f'<circle cx="{s.X(i):.1f}" cy="{s.Y(p):.1f}" r="{r}" fill="{col}"/>')
    def callout(s,i,p,t,col,dx,dy,fs=12):
        x,y=s.X(i),s.Y(p); tx,ty=x+dx,y+dy
        s.out.append(f'<line x1="{x:.1f}" y1="{y:.1f}" x2="{tx:.1f}" y2="{ty:.1f}" stroke="{col}" stroke-width="1" stroke-dasharray="2,2"/>')
        lines=t.split("\n")
        for k,l in enumerate(lines):
            s.out.append(f'<text x="{tx+(4 if dx>=0 else -4):.1f}" y="{ty+4+k*(fs+2):.1f}" fill="{col}" font-size="{fs}" text-anchor="{"start" if dx>=0 else "end"}" font-weight="600">{esc(l)}</text>')
    def candles(s):
        bw=max(3,s.step*0.62)
        for i,(o,h,l,c) in enumerate(s.c):
            col=UP if c>=o else DN; x=s.X(i)
            s.out.append(f'<line x1="{x:.1f}" y1="{s.Y(h):.1f}" x2="{x:.1f}" y2="{s.Y(l):.1f}" stroke="{col}" stroke-width="1.3"/>')
            y0=s.Y(max(o,c)); hh=max(1.2,s.Y(min(o,c))-y0)
            s.out.append(f'<rect x="{x-bw/2:.1f}" y="{y0:.1f}" width="{bw:.1f}" height="{hh:.1f}" fill="{col}"/>')
    def frame(s,title,sub=None):
        s.out.insert(0,f'<rect x="{s.x}" y="{s.y}" width="{s.w}" height="{s.h}" fill="{BG}" stroke="#2a3040"/>')
        s.out.append(f'<text x="{s.x}" y="{s.y-30}" fill="{TXT}" font-size="20" font-weight="800">{esc(title)}</text>')
        if sub: s.out.append(f'<text x="{s.x}" y="{s.y-10}" fill="{MUTED}" font-size="13">{esc(sub)}</text>')
    def svg(s): return "\n".join(s.out)

def build(closes, wick=1.5, overrides={}):
    out=[]; prev=closes[0]
    for i,c in enumerate(closes):
        o=prev; h=max(o,c)+wick*(0.6+0.4*((i*7)%5)/4); l=min(o,c)-wick*(0.6+0.4*((i*3)%5)/4)
        out.append([o,h,l,c]); prev=c
    for i,v in overrides.items(): out[i]=list(v)
    for i in range(1,len(out)):  # keep opens continuous with overrides
        if i in overrides: continue
    return out

# ---------------- MAIN CHART: Asia sweep -> MSS -> FVG/OB/OTE ----------------
closes=[21404,21407,21405,21409,21406,21410,21408,21412,          # 18:00-19:45
        21416,21424,21431,21438,21443,21446,21447,21441,21434,21426,21418,21413,21417,21424,21431,21436, # Asia
        21433,21437,21440,21436,21432,21435,21438,21437,          # 00:00-01:45
        21436,21431,21440,21445,21452,21436,21424,21418,21430,21437,21425,21420,  # London
        21419,21417,21418,21415,21417,21416,21414,21415,          # 05:00-06:45
        21412,21409,21413,21416,21412,21415,21418,21414,21417,21420,21416,21418,  # NY
        21419,21422,21418,21421,21423,21420,21422,21421]          # London Close
ov={14:(21446,21450,21442,21447), 19:(21418,21419,21410,21413), 33:(21436,21437,21429,21431),
    36:(21445,21454,21444,21452), 37:(21452,21453,21435,21436), 38:(21436,21441,21422,21424),
    39:(21424,21426,21416,21418), 40:(21418,21431,21417,21430), 41:(21430,21442,21429,21437),
    42:(21437,21438,21424,21425), 53:(21412,21413,21406,21409), 26:(21437,21441,21436,21440),
    10:(21424,21432,21423,21431), 11:(21431,21439,21430,21438), 12:(21438,21444,21436,21443)}
C=build(closes,1.6,ov)
for i in range(1,len(C)): C[i][0]=C[i-1][3] if i not in ov else C[i][0]
for i in range(len(C)):
    o,h,l,c=C[i]; C[i]=[o,max(h,o,c),min(l,o,c),c]

M=Chart(40,150,1440,560,C,21396,21466)
M.band(8,23,ASIA,"ASIA  20:00–00:00 (range)"); M.band(32,43,LON,"LONDON  02:00–05:00")
M.band(52,63,NY,"NEW YORK  07:00–10:00"); M.band(64,71,LC,"LONDON CLOSE  10:00–11:59")
M.grid(10)
M.times([(0,"18:00"),(8,"20:00"),(16,"22:00"),(24,"00:00"),(32,"02:00"),(40,"04:00"),(44,"05:00"),(52,"07:00"),(60,"09:00"),(64,"10:00"),(72,"12:00")])
# session boxes
M.box(8,23,21450,21410,ASIA,0.10); M.box(32,43,21454,21416,LON,0.06,dash="4,3"); M.box(52,63,21420,21406,NY,0.06,dash="4,3"); M.box(64,71,21424,21417,LC,0.06,dash="4,3")
# IRL fvgs (faint) in Asia
M.box(10,17,21436,21432,BULLF,0.30); M.text(9,21434,"IRL: major FVG",BULLF,11,anchor="end",dy=4,bold=True)
# Asia EQ
M.hline(8,31,21430,EQ,"6,4",1.2,"Asia EQ 50% (IRL)",lpos="start",above=False,lx=M.XL(24)+2)
# ERL
M.hline(14,36,21450,ERLH,None,2,"Asia H · ERL (buy-side)",lpos="start",lx=M.XL(14)+4)
M.text(35,21450,"$ swept",ERLH,11,anchor="end",dy=14,bold=True)
M.hline(19,53,21410,ERLL,None,2,"Asia L · ERL (sell-side) = TARGET",lpos="start",above=False,lx=M.XL(19)+4,bold=True)
M.text(55,21404,"$ Asia L swept",ERLL,11,anchor="start",dy=12,bold=True)
M.hline(36,71,21454,ERLH,"8,4",1.4,"London H · ERL (unswept)",lpos="end")
M.hline(39,52,21416,ERLL,"8,4",1.4,"London L · ERL",lpos="start",above=False,lx=M.XL(44)+2)
# STL
M.dot(33,21429,STL); M.text(32,21429,"STL",STL,11,anchor="end",dy=4,bold=True)
M.dot(26,21441,STL); M.hline(26,36,21441,STL,"2,3",1.4,"STH",lpos="start")
M.text(36,21441,"x",STL,12,anchor="start",dy=-4)
# setup
M.arrow(36,21456,SWEEP,True,"BSL SWEEP")
M.box(36,47,21454,21444,OB,0.25); M.text(46,21454,"Bearish OB (SL = OB high)",OB,11,anchor="end",dy=-4,bold=True)
M.box(37,47,21444,21441,BEARF,0.55,stroke=BEARF); 
M.box(39,47,21446,21439.6,OTE,0.10,stroke=OTE,dash="3,3")
M.hline(33,38,21429,MSS,None,2.4); M.text(33,21429,"MSS (body close)",MSS,12,anchor="start",dy=16,bold=True)
# entry / sl / tp
M.hline(38,54,21441,ENTRY,None,2.2,"ENTRY 21,441 (FVG)",lpos="end",above=True,bold=True)
M.hline(38,54,21454,SL,"6,3",2.2,None)
M.hline(38,54,21410,TP,"6,3",2.2,"TP2 runner 21,410 = Asia L  (+31 pts · 2.4R)",lpos="start",above=False,lx=M.XL(39)+2,bold=True)
M.dot(41,21441,ENTRY,5); M.text(41,21441,"fill",ENTRY,11,dy=-8)
M.callout(38,21423,"MSS candle closes\nbelow STL → shift",MSS,-34,62)
M.callout(47,21442,"Fast FVG = entry zone",BEARF,24,44)
M.text(47,21446,"OTE 62–79%",OTE,11,anchor="end",dy=-4,bold=True)
M.text(53,21406,"TP hit",TP,12,dy=22,bold=True)
M.callout(54,21454,"SL 21,454 = OB high\nrisk 13 pts  ≤ 15 max ✔",SL,30,-34)
M.callout(70,21421,"12:00 time exit",MUTED,-10,-60)
M.hline(38,54,21428,TP,"2,3",1.4,"TP1 50% @ 1R = 21,428 → stop to BE",lpos="end",above=False,bold=True)
M.candles()
M.frame("MODEL 1 — Asia range sweep → MSS (body close) → FVG + OB  /  OTE entry",
        "Example short · 5-min or 15-min entry timeframe · all times New York · stop = order block high (OTE entry: session high) · max stop 15 pts")

# ---------------- PANEL B: Asia IRL model ----------------
cb=[21400,21402,21401,21403,21402,21404,  21410,21420,21428,21434,21442,21449,21454,21456,21458,21457,  21456,21455,21457,21456,21455,21456,21454,21455,
    21448,21443,21440,21444,21452,21460,21466,21470,21474,21476]
ovb={5:(21402,21404,21398,21404), 6:(21404,21412,21403,21410), 7:(21410,21421,21409,21420), 8:(21420,21431,21419,21430),
     9:(21430,21432,21427,21428), 10:(21428,21436,21427,21435), 11:(21435,21449,21434,21448), 12:(21448,21455,21441,21454),
     24:(21455,21456,21447,21448),25:(21448,21449,21442,21443),26:(21443,21444,21436.5,21440),27:(21440,21445,21439,21444)}
CB=build(cb,1.2,ovb)
for i in range(1,len(CB)):
    if i not in ovb: CB[i][0]=CB[i-1][3]
for i in range(len(CB)):
    o,h,l,c=CB[i]; CB[i]=[o,max(h,o,c),min(l,o,c),c]
B=Chart(40,840,700,330,CB,21390,21484)
B.band(0,15,ASIA,"ASIA"); B.band(24,33,LON,"LONDON")
B.grid(20); B.times([(0,"20:00"),(8,"22:00"),(16,"00:00"),(24,"02:00"),(32,"04:00")])
# first fvg (candles 5-7): low of 7 (21409) > high of 5 (21404)
B.box(5,33,21409,21404,IRL,0.0,stroke=IRL,sw=1.6); B.callout(8,21406,"1st Asia FVG — never tapped",IRL,40,40)
# last irl fvg (candles 9-11): low of 11 (21441) > high of 9 (21434)
B.box(10,33,21441,21436,IRL,0.40); B.callout(13,21437,"Asia LAST IRL (FVG)\n→ London entry zone",IRL,60,52)
B.box(9,9,21432,21427,OB,0.45); B.text(9,21427,"OB",OB,11,anchor="end",dy=12,bold=True)

B.hline(9,33,21427,SL,"6,3",2,"SL = OB low  (14 pts ≤ 15 ✔)",lpos="end",above=False,bold=True)
B.hline(16,33,21441,ENTRY,None,2,"ENTRY: London taps Asia last IRL",lpos="start",above=True,lx=B.XL(16)+2,bold=True)
B.hline(13,33,21458,ERLH,None,1.8,"Asia H · ERL",lpos="start",lx=B.XL(13)+2)
B.hline(18,33,21470,TP,"6,3",2,"TP: next ERL ≥ 1.5R (else 2R)",lpos="start",lx=B.XL(18)+2,bold=True)
B.dot(26,21441,ENTRY,5)
B.candles()
B.frame("MODEL 2 — Asia IRL continuation (London)",
        "Asia displaces without tapping its 1st FVG → London retraces into Asia's last FVG → long/short with the Asia move")

# ---------------- PANEL C: London inside Asia ----------------
cc=[21430,21436,21442,21447,21440,21432,21422,21414,21418,21426,21434,21438,
    21436,21432,21428,21433,21437,21434,21430,21432,21435,21433,
    21436,21440,21446,21453,21440,21426,21420,21428,21434,21426,21416,21408,21404,21406]
ovc={3:(21442,21449,21440,21447),7:(21422,21423,21411,21414),25:(21446,21456,21445,21453),26:(21453,21454,21437,21440),
     27:(21440,21442,21424,21426),28:(21426,21428,21418,21420),29:(21420,21432,21419,21428),30:(21428,21439,21427,21434)}
CC=build(cc,1.2,ovc)
for i in range(1,len(CC)):
    if i not in ovc: CC[i][0]=CC[i-1][3]
for i in range(len(CC)):
    o,h,l,c=CC[i]; CC[i]=[o,max(h,o,c),min(l,o,c),c]
Cc=Chart(800,840,680,330,CC,21396,21470)
Cc.band(0,11,ASIA,"ASIA"); Cc.band(12,21,LON,"LONDON"); Cc.band(22,35,NY,"NEW YORK")
Cc.grid(20); Cc.times([(0,"20:00"),(12,"02:00"),(22,"07:00"),(36,"10:00")])
Cc.box(0,11,21449,21411,ASIA,0.10); Cc.box(12,21,21439,21426,LON,0.12,dash="4,3")
Cc.text(16.5,21442,"London closes INSIDE Asia → no London trade",LRULE,11,bold=True)
Cc.hline(3,25,21449,LRULE,"6,3",1.8,"post-London sweep H",lpos="start",lx=Cc.XL(12))
Cc.hline(7,35,21411,LRULE,"6,3",1.8,"post-London range L = TP",lpos="start",above=False,lx=Cc.XL(12)+2,bold=True)
Cc.arrow(25,21458,SWEEP,True,"NY SWEEP")
Cc.hline(22,28,21428,MSS,None,2.2); Cc.text(23,21428,"MSS",MSS,11,anchor="start",dy=14,bold=True)
Cc.box(25,35,21445,21442,BEARF,0.55); Cc.box(25,35,21456,21445,OB,0.22)
Cc.hline(29,35,21442,ENTRY,None,2,"ENTRY",lpos="end",bold=True)
Cc.hline(29,35,21456,SL,"6,3",2,"SL = OB high",lpos="end",bold=True)
Cc.candles()
Cc.frame("RULE — London closes inside Asia",
         "Wait for a fresh liquidity sweep AFTER London ends (NY / London Close), then MSS → FVG/OB/OTE")

svg_parts=[M.svg(),B.svg(),Cc.svg()]

def card(x,y,w,h,title,col,lines):
    out=[f'<rect x="{x}" y="{y}" width="{w}" height="{h}" rx="10" fill="#151a24" stroke="{col}" stroke-opacity="0.7"/>',
         f'<text x="{x+16}" y="{y+28}" fill="{col}" font-size="16" font-weight="800">{esc(title)}</text>']
    yy=y+52
    for l in lines:
        bold = l.startswith("!"); l=l.lstrip("!")
        out.append(f'<text x="{x+16}" y="{yy}" fill="{TXT if not bold else "#ffffff"}" font-size="13"{" font-weight=\"700\"" if bold else ""}>{esc(l)}</text>'); yy+=20
    return "\n".join(out)

cy=1230; cw=280; gap=12
cards=[
 ("1 · TIMEFRAME & SESSIONS",LON,["!Entry TF: 5-min (or 15-min)","Chart can be any timeframe","Times = New York (auto DST)","Asia 20:00–00:00 (the range)","London 02:00–05:00","New York 07:00–10:00","London Close 10:00–11:59","Time exit 12:00 · 2 trades/day"]),
 ("2 · LIQUIDITY MARKED",ERLH,["!ERL = session highs / lows","  rays until swept → \"$ swept\"","!Latest swing HIGH + swing LOW only","!ONE FVG + ONE OB per swing","  extended to end of day (17:00)","+ the trade setup's FVG + OB","+ Asia 50% equilibrium","Older swings/zones are removed"]),
 ("3 · ENTRY CHECKLIST",SWEEP,["!1. Asia closes → range set","!2. ONE side swept (BSL / SSL)","!3. MSS = BODY close through","     last STL / STH","!4. Fast FVG + order block","!5. Limit on retrace into FVG","     or OTE 62–79% (70.5%)","Killzone: London / NY"]),
 ("4 · STOP LOSS",SL,["!FVG / OB entry → OB low/high","!OTE entry → session low/high","!IRL model → OB of the FVG","!Max stop 15 points","  wider → trade SKIPPED","Buffer: 0 ticks (adjustable)","SL label shows its source",""]),
 ("5 · TARGET & MANAGEMENT",TP,["!TP1 = 50% of contracts at 1R","!At 1R → stop to BREAKEVEN","!Runner TP = next untouched ERL","  (session H/L) ≥ 1.5R, else 2R","Alt: opposite Asia side / RR","Cancel: new extreme, TP first,","  expiry, left killzone","Max 2 trades/day · editable"]),
]
cardsvg=[card(40+k*(cw+gap),cy,cw,220,*c) for k,c in enumerate(cards)]

legend=[("Asia",ASIA),("London",LON),("New York",NY),("London Close",LC),("ERL high",ERLH),("ERL low",ERLL),("STL/STH",STL),("FVG (IRL)",BULLF),("Order block",OB),("OTE",OTE),("MSS",MSS),("Entry",ENTRY),("Stop",SL),("Target",TP),("Asia IRL",IRL),("London rule",LRULE)]
lx=40; ly=1480; lg=[]
for name,col in legend:
    lg.append(f'<rect x="{lx}" y="{ly-11}" width="14" height="14" rx="2" fill="{col}"/><text x="{lx+20}" y="{ly}" fill="{TXT}" font-size="12">{esc(name)}</text>')
    lx+=20+len(name)*7+22

W,H=1540,1510
page=f'''<!DOCTYPE html><html><head><meta charset="utf-8"><style>body{{margin:0;background:#0b0d12;font-family:"Segoe UI",Inter,Arial,sans-serif}}</style></head><body>
<svg xmlns="http://www.w3.org/2000/svg" width="{W}" height="{H}" viewBox="0 0 {W} {H}" font-family="Segoe UI, Inter, Arial, sans-serif">
<rect width="{W}" height="{H}" fill="#0b0d12"/>
<text x="40" y="44" fill="#ffffff" font-size="28" font-weight="900">IctAsiaSweepMss — NinjaTrader 8 ICT strategy (complete overview)</text>
<text x="40" y="66" fill="{MUTED}" font-size="14">Illustration with example prices (index-futures style). Sessions · ERL / IRL / STL · Asia sweep · MSS · FVG + OB · OTE · stops · targets · rules</text>
{"".join(svg_parts)}
{"".join(cardsvg)}
{"".join(lg)}
</svg></body></html>'''
open("/tmp/claude-0/s/497386761888/scratchpad/img/overview.html","w").write(page)
print("ok")
