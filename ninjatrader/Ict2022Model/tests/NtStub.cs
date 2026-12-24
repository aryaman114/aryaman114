// Stand-in for the parts of the NinjaTrader 8 API the strategy uses, with a bar-by-bar fill engine.
// Limits need a trade-through, a stop wins when a bar touches both stop and target.
using System; using System.Collections.Generic; using System.Linq;
namespace System.Windows.Media { public class Brush{} public static class Brushes{ public static Brush Transparent=new Brush(),Gold=Transparent,Red=Transparent,LimeGreen=Transparent,Aqua=Transparent,Orange=Transparent,DodgerBlue=Transparent,IndianRed=Transparent,SeaGreen=Transparent; } }
namespace NinjaTrader.Gui { public enum DashStyleHelper{Solid,Dash} }
namespace NinjaTrader.Gui.Tools { class _x{} }
namespace NinjaTrader.Core { public static class Globals{ public class G{public TimeZoneInfo TimeZoneInfo;} public static G GeneralOptions=new G(); } }
namespace NinjaTrader.Data { public enum BarsPeriodType{Tick,Minute} public class BarsPeriod{public BarsPeriodType BarsPeriodType=BarsPeriodType.Minute; public int Value=1;} }
namespace NinjaTrader.Cbi {
 public enum MarketPosition{Long,Short,Flat} public enum TimeInForce{Day,Gtc}
 public class Order{public string Name;} public class Execution{public Order Order;}
 public class Position{public MarketPosition MarketPosition=MarketPosition.Flat;}
 public class MasterInstrument{public double PointValue=2; public double RoundToTickSize(double p){return Math.Round(p/0.25)*0.25;} public string FormatPrice(double p){return p.ToString("0.00");}}
 public class Instrument{public MasterInstrument MasterInstrument=new MasterInstrument();} }
namespace NinjaTrader.NinjaScript { using NinjaTrader.Data;
 public enum State{SetDefaults,Configure,DataLoaded,Historical,Realtime} public enum Calculate{OnBarClose}
 public class NinjaScriptPropertyAttribute:Attribute{} public enum MaximumBarsLookBack{TwoHundredFiftySix}
 public enum CalculationMode{Price} }
namespace NinjaTrader.NinjaScript.Indicators { public class ATR{ public Func<int,double> F; public double this[int i]{get{return F(i);}} } }
namespace NinjaTrader.NinjaScript.DrawingTools { using System.Windows.Media; using NinjaTrader.Gui;
 public enum TextPosition{TopLeft}
 public static class Draw{ static void A(int a,double y){ if(a<0||a>255||double.IsNaN(y)||y<=0) throw new Exception("bad draw "+a+" "+y);}
  public static void Text(object o,string t,string x,int a,double y,Brush b){A(a,y);}
  public static void TextFixed(object o,string t,string x,TextPosition p){}
  public static void Line(object o,string t,bool s,int a,double y,int b,double y2,Brush c,DashStyleHelper d,int w){A(a,y);A(b,y2);}
  public static void Rectangle(object o,string t,bool s,int a,double y,int b,double y2,Brush c,Brush f,int op){A(a,y);A(b,y2);} } }
namespace NinjaTrader.NinjaScript.Strategies { using NinjaTrader.Cbi; using NinjaTrader.Data; using NinjaTrader.NinjaScript.Indicators;
 public enum EntryHandling{AllEntries} public enum OrderFillResolution{Standard} public enum StartBehavior{WaitUntilFlat} public enum RealtimeErrorHandling{StopCancelClose} public enum StopTargetHandling{PerEntryExecution}
 public struct Bar{public DateTime Ny;public double O,H,L,C;}
 public class Ser<T>{ public Func<int,T> F; public T this[int i]{get{ if(i<0||i>255) throw new Exception("lookback "+i); return F(i);}} }
 public class Trade{public int Dir,Qty;public double E,S,T,X;public DateTime In,Out,Sent;public string Why;}
 // Managed-order engine: entry limits live one bar unless re-sent; opposite entries are refused while one works.
 public class Strategy{
  public string Description,Name; public Calculate Calculate; public int EntriesPerDirection,ExitOnSessionCloseSeconds,BarsRequiredToTrade; public double Slippage;
  public EntryHandling EntryHandling; public bool IsExitOnSessionCloseStrategy,IsFillLimitOnTouch,TraceOrders,IsInstantiatedOnEachOptimizationIteration;
  public MaximumBarsLookBack MaximumBarsLookBack; public OrderFillResolution OrderFillResolution; public StartBehavior StartBehavior; public TimeInForce TimeInForce; public RealtimeErrorHandling RealtimeErrorHandling; public StopTargetHandling StopTargetHandling;
  public State State; public BarsPeriod BarsPeriod=new BarsPeriod(); public int BarsInProgress,CurrentBar; public double TickSize=0.25;
  public Instrument Instrument=new Instrument(); public Position Position=new Position(); public Ser<double> Open,High,Low,Close; public Ser<DateTime> Time;
  protected virtual void OnStateChange(){} protected virtual void OnBarUpdate(){}
  protected virtual void OnExecutionUpdate(Execution e,string id,double p,int q,MarketPosition m,string o,DateTime t){}
  public List<string> Log=new List<string>(); public void Print(string s){Log.Add(s);} public void RemoveDrawObject(string t){}
  List<Bar> B; double[] atr; TimeZoneInfo tz,ny=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
  public ATR ATR(int n){ return new ATR{F=i=>atr[CurrentBar-i]}; }
  double sl,tp; public class Lim{public int Dir,Qty,Bar;public double P,S,T;} Lim w,prev; public Trade T; public List<Trade> Trades=new List<Trade>(); public List<Lim> Sent=new List<Lim>(); string exit;
  public void SetStopLoss(string s,CalculationMode m,double p,bool b){sl=p;} public void SetProfitTarget(string s,CalculationMode m,double p){tp=p;}
  void Ent(int d,int q,double p){ if(prev!=null&&prev.Dir!=d) throw new Exception("opposite entry while one works"); if(T!=null) throw new Exception("entry in position");
    if(Math.Abs(p*4-Math.Round(p*4))>1e-9||Math.Abs(sl*4-Math.Round(sl*4))>1e-9||Math.Abs(tp*4-Math.Round(tp*4))>1e-9) throw new Exception("off tick"); w=new Lim{Dir=d,Qty=q,P=p,S=sl,T=tp,Bar=CurrentBar}; Sent.Add(w);}
  public void EnterLongLimit(int q,double p,string s){Ent(1,q,p);} public void EnterShortLimit(int q,double p,string s){Ent(-1,q,p);}
  public void ExitLong(string n,string s){exit=n;} public void ExitShort(string n,string s){exit=n;}
  void Exec(string n,double p){ OnExecutionUpdate(new Execution{Order=new Order{Name=n}},"",p,1,MarketPosition.Flat,"",DateTime.MinValue); }
  void Out(double p,string why){ T.X=p;T.Why=why;T.Out=B[CurrentBar].Ny;Trades.Add(T);T=null;Position.MarketPosition=MarketPosition.Flat;Exec(why,p);}
  public void Run(List<Bar> bars,TimeZoneInfo pc,Action<Strategy> cfg){ B=bars;tz=pc;Core.Globals.GeneralOptions.TimeZoneInfo=pc;
   State=State.SetDefaults;OnStateChange(); if(cfg!=null)cfg(this);
   atr=new double[B.Count]; for(int i=0;i<B.Count;i++){double tr=i==0?B[i].H-B[i].L:Math.Max(B[i].H,B[i-1].C)-Math.Min(B[i].L,B[i-1].C);int n=Math.Min(i+1,14);atr[i]=i==0?tr:(atr[i-1]*(n-1)+tr)/n;}
   Open=new Ser<double>{F=i=>B[CurrentBar-i].O};High=new Ser<double>{F=i=>B[CurrentBar-i].H};Low=new Ser<double>{F=i=>B[CurrentBar-i].L};Close=new Ser<double>{F=i=>B[CurrentBar-i].C};Time=new Ser<DateTime>{F=i=>TimeZoneInfo.ConvertTime(B[CurrentBar-i].Ny,ny,tz)};
   State=State.DataLoaded;OnStateChange();
   for(CurrentBar=0;CurrentBar<B.Count;CurrentBar++){ Bar b=B[CurrentBar];
    if(exit!=null&&T!=null) Out(b.O,exit); exit=null;
    if(w!=null&&T==null){ bool hit=w.Dir>0?b.L<w.P:b.H>w.P; if(hit){ double p=w.Dir>0?Math.Min(w.P,b.O):Math.Max(w.P,b.O);
      T=new Trade{Dir=w.Dir,Qty=w.Qty,E=p,S=w.S,T=w.T,In=b.Ny,Sent=B[w.Bar].Ny};Position.MarketPosition=w.Dir>0?MarketPosition.Long:MarketPosition.Short;w=null;Exec(T.Dir>0?"ICT22 Long":"ICT22 Short",p);} }
    if(T!=null){ if(T.Dir>0?b.L<=T.S:b.H>=T.S) Out(T.In==b.Ny?T.S:T.Dir>0?Math.Min(T.S,b.O):Math.Max(T.S,b.O),"Stop loss"); else if(T.In!=b.Ny&&(T.Dir>0?b.H>T.T:b.L<T.T)) Out(T.T,"Profit target"); }
    prev=w; w=null; OnBarUpdate(); prev=null; // not re-sent = cancelled
   } } } }
