// Rule checks on scripted and random prices. V picks the setting variants, e.g. V=0123456 mono rules.exe
using System; using System.Collections.Generic; using System.Linq; using NinjaTrader.NinjaScript.Strategies;
static class P{
 static TimeZoneInfo Z(string s){return TimeZoneInfo.FindSystemTimeZoneById(s);}
 static double R(double p){return Math.Round(p*4)/4;}
 // Path: day-1 & day-2 filler, then waypoints (minute-of-day, price) with linear 1-min bars on Wed.
 static List<Bar> Script(double[][] wp,bool flip){ var l=new List<Bar>(); DateTime d0=new DateTime(2026,3,2);
  Action<DateTime,double,double> add=(t,o,c)=>{ double h=Math.Max(o,c)+1,lo=Math.Min(o,c)-1; if(flip){double a=40000-o,b=40000-c;l.Add(new Bar{Ny=t,O=a,C=b,H=40000-lo,L=40000-h});} else l.Add(new Bar{Ny=t,O=o,C=c,H=h,L=lo}); };
  for(int d=0;d<2;d++) for(int m=1;m<=1380;m++){ double o=20000+(m%2)*2,c=20000+((m+1)%2)*2; add(d0.AddDays(d-1).AddHours(18).AddMinutes(m),o,c);}
  DateTime s=d0.AddDays(1).AddHours(18); double p=20001; for(int i=1;i<wp.Length;i++){int n=(int)(wp[i][0]-wp[i-1][0]);for(int k=1;k<=n;k++){double q=R(wp[i-1][1]+(wp[i][1]-wp[i-1][1])*k/n); add(s.AddMinutes(wp[i-1][0]+k),p,q);p=q;}} return l;}
 static double T(int h,int m){return h*60+m+360;} // minutes since 18:00
 static double[][] Sell(int shift,double retrace){ // Asian high swept, swing low, displacement, retrace, drop
  double b=T(9,30)+shift; return new[]{new[]{0.0,20001},new[]{T(2,0)-240,20040.0},new[]{T(2,0)-120,20001},new[]{b-20,20020},new[]{b-10,20036},new[]{b-6,20028},new[]{b,20060},
   new[]{b+2,20050},new[]{b+3,20022},new[]{b+4,20018},new[]{b+7,20010},new[]{b+15,retrace},new[]{b+30,19900},new[]{T(17,0),19900}}; }
 static Ict2022ModelStrategy Go(List<Bar> b,string pc,Action<Ict2022ModelStrategy> cfg=null){var s=new Ict2022ModelStrategy();s.Run(b,Z(pc),x=>{var y=(Ict2022ModelStrategy)x;if(SC){y.RequireHtfPda=false;}if(cfg!=null)cfg(y);});return s;}
 static void Show(string n,Ict2022ModelStrategy s){Console.WriteLine("--- "+n);foreach(var x in s.Log.Where(q=>q.Contains("2026-03-04")))Console.WriteLine("   "+x);}
 static void Check(bool ok,string m){ if(!ok) throw new Exception("FAIL "+m); }
 static double DR=0; static List<Bar> Rand(int seed,int days){var r=new Random(seed);Func<double> g=()=>Math.Sqrt(-2*Math.Log(1-r.NextDouble()))*Math.Cos(2*Math.PI*r.NextDouble());
  var l=new List<Bar>();DateTime d=new DateTime(2026,2,16);double p=20000;for(int k=0;k<days;k++,d=d.AddDays(1)){ if(d.DayOfWeek==DayOfWeek.Saturday||d.DayOfWeek==DayOfWeek.Sunday)continue; double drift=0;
   for(int m=1;m<=1380;m++){DateTime t=d.AddHours(-6).AddMinutes(m);int hm=t.Hour*60+t.Minute;double v=hm>=570&&hm<=960?3.2:hm>=120&&hm<570?1.6:0.9; if(r.Next(25)==0)drift=g()*0.5; if(r.Next(40)==0)v*=2.5;
    double o=p,h=p,lo=p;for(int i=0;i<20;i++){p+=(g()+drift*DR)*v;h=Math.Max(h,p);lo=Math.Min(lo,p);}p=R(p);l.Add(new Bar{Ny=t,O=R(o),H=Math.Max(R(h),Math.Max(R(o),p)),L=Math.Min(R(lo),Math.Min(R(o),p)),C=p});}}return l;}
 static bool SC=true; static void Rules(Ict2022ModelStrategy s,int start,int end,int flat){
  foreach(var t in s.Trades){ int i=t.In.Hour*60+t.In.Minute,se=t.Sent.Hour*60+t.Sent.Minute,o=t.Out.Hour*60+t.Out.Minute;
   Check(se>=start&&se<end&&i>start&&i<=end,"window "+t.In); Check(o<=flat+1&&t.Out.Date==t.In.Date,"flat "+t.Out);
   double risk=(t.S-t.E)*-t.Dir; Check(risk>0,"stop side"); Check((t.T-t.E)*t.Dir>=0,"target side"); }
  Check(s.Trades.GroupBy(t=>t.In.Date).All(g=>g.Count()<=s.MaxTradesPerDay),"max trades");
  foreach(var o in s.Sent){double risk=Math.Abs(o.S-o.P); Check(o.Qty>=1&&o.Qty<=s.Contracts&&(s.MaxRiskPerTrade==0||risk*2*o.Qty<=s.MaxRiskPerTrade),"risk"); Check(Math.Abs(o.T-o.P)>=risk*s.RewardRisk-0.26,"rr "+risk+" "+Math.Abs(o.T-o.P));}}
 static void Htf(Ict2022ModelStrategy s,List<Bar> b){ var c=b.GroupBy(x=>x.Ny.AddMinutes(-1).Date.AddHours(x.Ny.AddMinutes(-1).Hour)).Select(g=>new{End=g.Last().Ny,H=g.Max(x=>x.H),L=g.Min(x=>x.L)}).ToList();
  foreach(var t in s.Trades){ double e=t.S+t.Dir*s.StopBufferTicks*0.25; bool ok=false; for(int i=2;i<c.Count&&c[i].End<=t.Sent;i++) ok|=t.Dir<0?(e>=c[i].H&&e<=c[i-2].L):(e<=c[i].L&&e>=c[i-2].H); Check(ok,"sweep outside HTF FVG "+t.In);} }
 static void Main(string[] a0){
  if(a0.Length>0){ SC=false; DR=double.Parse(a0[0]); int from=int.Parse(a0[1]),n=int.Parse(a0[2]); int c=0,cw=0,cs=0,h=0,sb=0; double r=0,risk=0; for(int seed=from;seed<from+n;seed++){var b=Rand(seed,42);
     Action<Ict2022ModelStrategy> cfg=x=>{x.MaxRiskPerTrade=0;}; var s=Go(b,"America/New_York",cfg);Rules(s,540,719,719);Htf(s,b);
     var z=Go(b,"America/New_York",x=>{cfg(x);x.RequireHtfPda=false;});h+=z.Trades.Count;
     foreach(var t in s.Trades){c++;if(t.Why=="Profit target")cw++;if(t.Why=="Stop loss"){cs++;if(t.In==t.Out)sb++;}double k=Math.Abs(t.E-t.S);risk+=k;r+=(t.X-t.E)*t.Dir/k;}}
   Console.WriteLine("RES {0} {1} {2} {3} {4} {5} {6}",c,cw,cs,sb,h,r,risk);return;}
  foreach(bool f in new[]{false,true}){ var s=Go(Script(Sell(0,20053),f),"America/New_York"); Show(f?"BUY (mirror)":"SELL",s); Check(s.Trades.Count==1&&s.Trades[0].Why=="Profit target"&&s.Trades[0].Dir==(f?1:-1),"scenario"); }
  { NinjaTrader.NinjaScript.DrawingTools.Draw.Record=true; NinjaTrader.NinjaScript.DrawingTools.Draw.Marks.Clear(); var bars=Script(Sell(0,20053),false); Go(bars,"America/New_York"); NinjaTrader.NinjaScript.DrawingTools.Draw.Record=false; var m=NinjaTrader.NinjaScript.DrawingTools.Draw.Marks.Values.ToList();
    Check(m.Count>20&&m.All(x=>x.Width==1&&Math.Abs(x.Opacity-0.5)<1e-9&&(x.Rect==null||(x.Rect.OutlineStroke.Width==1&&x.Rect.OutlineStroke.Brush.Opacity==0.5))),"drawings"); Console.WriteLine(m.Count+" drawings, all width 1 and 50% opacity"); }
  { var a=Go(Script(Sell(0,20053),false),"America/New_York");var b=Go(Script(Sell(0,20053),false),"Asia/Kolkata"); Check(a.Log.SequenceEqual(b.Log),"time zone"); Console.WriteLine("PC time zone India = New York: same result");}
  { var s=Go(Script(Sell(-60,20053),false),"America/New_York"); Show("too early (sweep 08:30)",s); Check(s.Trades.Count==0,"early"); }
  { var s=Go(Script(Sell(148,20053),false),"America/New_York"); Show("too late (retest after 11:59)",s); Check(s.Trades.Count==0,"late"); }
  { var s=Go(Script(Sell(0,20020),false),"America/New_York"); Show("no retrace into the FVG",s); Check(s.Trades.Count==0,"noretrace"); }
  SC=false; int runs=0,tr=0,l=0,days=0,win=0,fl=0; var variants=new Action<Ict2022ModelStrategy>[]{null,x=>x.TargetMode=Ict2022Target.OpposingLiquidity,x=>x.TargetMode=Ict2022Target.StdDevProjection,x=>{x.RequireHtfPda=false;x.FlattenTime=1555;},x=>{x.Contracts=5;x.EntryFibPercent=50;},x=>{x.SwingStrength=3;x.SweepExpiryBars=200;x.SwingLookbackBars=200;x.SetupExpiryBars=200;x.MaxTradesPerDay=5;},x=>{x.EntryStart=930;x.EntryEnd=1100;x.FlattenTime=1200;}};
  string only=Environment.GetEnvironmentVariable("V")??"0123456"; for(int v=0;v<variants.Length;v++){ if(!only.Contains(v.ToString()))continue; int vt=0;for(int seed=1;seed<=12;seed++){var bars=Rand(seed,42);var s=Go(bars,seed%2==0?"Asia/Kolkata":"America/New_York",variants[v]);bool w=v==6;Rules(s,w?570:540,w?660:719,w?720:v==3?955:719);if(v!=3)Htf(s,bars);runs++;vt+=s.Trades.Count;
     if(v==0){tr+=s.Trades.Count;l+=s.Trades.Count(t=>t.Dir>0);days+=30;fl+=s.Trades.Count(t=>t.Why=="ICT22 flat");win+=s.Trades.Count(t=>t.Why=="Profit target");
      // symmetry: mirrored prices must give the mirrored trades
      var m=bars.Select(b=>new Bar{Ny=b.Ny,O=40000-b.O,C=40000-b.C,H=40000-b.L,L=40000-b.H}).ToList();var q=Go(m,"America/New_York",x=>{});
      // when both sides trigger together order matters, so compare one side at a time
      var a1=Go(bars,"America/New_York",x=>x.TradeLongs=false);var a2=Go(m,"America/New_York",x=>x.TradeShorts=false);
      Check(a1.Trades.Count==a2.Trades.Count&&a1.Trades.Zip(a2.Trades,(x,y)=>x.In==y.In&&Math.Abs(x.E+y.E-40000)<1e-6&&x.Why==y.Why).All(x=>x),"symmetry seed "+seed);}
     if(v==0&&seed==1)foreach(var g in s.Log.Select(x=>x.Substring(21)).Where(x=>x.Contains("dropped")).GroupBy(x=>x.Substring(x.IndexOf("dropped"))))Console.WriteLine("   "+g.Count()+" x "+g.Key);}
   Console.WriteLine("variant "+v+": "+vt+" trades in 12 runs of 30 days, rules OK");}
  Console.WriteLine(runs+" runs OK; default: "+tr+" trades ("+l+" buys) / "+days+" random days, target "+win+", flat "+fl);
 }}
