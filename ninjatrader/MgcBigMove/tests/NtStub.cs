// Stand-in for the parts of the NinjaTrader 8 API the strategy uses, with a bar-by-bar fill engine.
// Limits need a trade-through; a stop wins when one bar touches both stop and target; no target on the fill bar.
using System; using System.Collections.Generic; using System.Linq;
namespace System.Windows { public enum TextAlignment { Left, Right, Center } }
namespace System.Windows.Media { public class Brush { public string Name; }
 public static class Brushes { static Brush B(string n){return new Brush{Name=n};} public static Brush Transparent=B("none"),Gold=B("gold"),Red=B("red"),LimeGreen=B("limegreen"),Gray=B("gray"),Black=B("black"),MediumPurple=B("mediumpurple"),DodgerBlue=B("dodgerblue"); } }
namespace NinjaTrader.Gui { public enum DashStyleHelper { Solid, Dash }
 public class ChartProperties { public System.Windows.Media.Brush ChartText=System.Windows.Media.Brushes.Gray; } public class ChartControl { public ChartProperties Properties=new ChartProperties(); } }
namespace NinjaTrader.Gui.Tools { public class SimpleFont { public SimpleFont(string f,int s){} } }
namespace NinjaTrader.Core { public static class Globals { public class G{public TimeZoneInfo TimeZoneInfo;} public static G GeneralOptions=new G(); public static string UserDataDir=System.IO.Path.GetTempPath(),InstallDir=""; } }
namespace NinjaTrader.Data { public enum BarsPeriodType{Tick,Minute} public class BarsPeriod{public BarsPeriodType BarsPeriodType=BarsPeriodType.Minute; public int Value=5;} }
namespace NinjaTrader.Cbi {
 public enum MarketPosition{Long,Short,Flat} public enum TimeInForce{Day,Gtc} public enum ErrorCode{NoError}
 public enum OrderState{Working,PartFilled,Filled,Cancelled,Rejected}
 public class Account{public string Name="Sim101";}
 public class Order{public string Name,FromEntrySignal="";public int Dir,Qty,Filled;public double Limit;public bool Live=true;}
 public class Execution{public Order Order;} public class Position{public MarketPosition MarketPosition=MarketPosition.Flat;}
 public class MasterInstrument{public string Name="MGC";public double PointValue=10; public double RoundToTickSize(double p){return Math.Round(Math.Round(p/0.1,MidpointRounding.AwayFromZero)*0.1,1);} public string FormatPrice(double p){return p.ToString("0.0");}}
 public class Instrument{public MasterInstrument MasterInstrument=new MasterInstrument();public DateTime Expiry=new DateTime(2099,12,1);} }
namespace NinjaTrader.NinjaScript { public enum State{SetDefaults,Configure,DataLoaded,Historical,Realtime} public enum Calculate{OnBarClose} public enum Priority{High}
 public class NinjaScriptPropertyAttribute:Attribute{} public enum MaximumBarsLookBack{TwoHundredFiftySix,Infinite} public enum CalculationMode{Price} }
namespace NinjaTrader.NinjaScript.DrawingTools { using System.Windows.Media; using NinjaTrader.Gui; using NinjaTrader.NinjaScript.Strategies;
 public enum TextPosition{TopLeft}
 public class Mark{public string Kind,Text,Color;public int A,B;public double Y1,Y2;}
 public static class Draw{ public static bool Record; public static Dictionary<string,Mark> Marks=new Dictionary<string,Mark>(); public static string Fixed="";
  static void Put(object o,string k,string t,string x,int a,double y,int b,double y2,Brush c){ if(c==null)throw new Exception("no brush"); int n=((Strategy)o).CurrentBar; if(a<0||a>n||b<0||b>a)throw new Exception("bad barsAgo "+t+" "+a+" "+b); if(double.IsNaN(y)||double.IsInfinity(y))throw new Exception("bad price"); if(Record)Marks[t]=new Mark{Kind=k,Text=x,Color=c.Name,A=n-a,B=n-b,Y1=y,Y2=y2}; }
  public static void Text(object o,string t,bool s,string x,int a,double y,int off,Brush b,NinjaTrader.Gui.Tools.SimpleFont f,System.Windows.TextAlignment al,Brush ob,Brush ab,int op){Put(o,"text",t,x,a,y,al==System.Windows.TextAlignment.Right?0:a,y,b);}
  public static void TextFixed(object o,string t,string x,TextPosition p,Brush b,NinjaTrader.Gui.Tools.SimpleFont f,Brush ob,Brush ab,int op){Fixed=x;}
  public static void Line(object o,string t,bool s,int a,double y,int e,double y2,Brush b,DashStyleHelper d,int w){Put(o,"line",t,"",a,y,e,y2,b);}
  public static void Rectangle(object o,string t,bool s,int a,double y,int e,double y2,Brush b,Brush f,int op){Put(o,"box",t,"",a,y,e,y2,f);} } }
namespace NinjaTrader.NinjaScript.Strategies { using NinjaTrader.Cbi; using NinjaTrader.Data;
 public enum EntryHandling{AllEntries,UniqueEntries} public enum OrderFillResolution{Standard} public enum StartBehavior{WaitUntilFlat} public enum RealtimeErrorHandling{StopCancelClose} public enum StopTargetHandling{PerEntryExecution}
 public struct Bar{public DateTime Ny;public double O,H,L,C;}      // Ny = bar CLOSE time, New York
 public class Ser<T>{public T[] A;public Strategy S;public T this[int i]{get{if(i<0||i>S.CurrentBar)throw new Exception("lookback "+i);return A[S.CurrentBar-i];}}}
 public class Trade{public string Signal,Why;public int Dir,Qty,Left;public double E,S,T,X,Pts;public DateTime Sent,In,Out;}
 public class Strategy{
  public string Description,Name;public Calculate Calculate;public int EntriesPerDirection,ExitOnSessionCloseSeconds,BarsRequiredToTrade;public double Slippage;
  public EntryHandling EntryHandling;public bool IsExitOnSessionCloseStrategy,IsFillLimitOnTouch,IsInstantiatedOnEachOptimizationIteration;
  public MaximumBarsLookBack MaximumBarsLookBack;public OrderFillResolution OrderFillResolution;public StartBehavior StartBehavior;public TimeInForce TimeInForce;public RealtimeErrorHandling RealtimeErrorHandling;public StopTargetHandling StopTargetHandling;
  public State State;public BarsPeriod BarsPeriod=new BarsPeriod();public int BarsInProgress,CurrentBar=-1;public Account Account=new Account();public NinjaTrader.Gui.ChartControl ChartControl=new NinjaTrader.Gui.ChartControl();
  public Instrument Instrument=new Instrument();public Position Position=new Position();public Ser<double> Open,High,Low,Close;public Ser<DateTime> Time;
  protected virtual void OnStateChange(){} protected virtual void OnBarUpdate(){}
  protected virtual void OnOrderUpdate(Order o,double l,double s,int q,int f,double a,OrderState st,DateTime t,ErrorCode e,string c){}
  protected virtual void OnExecutionUpdate(Execution e,string id,double p,int q,MarketPosition m,string o,DateTime t){}
  public List<string> Log=new List<string>(),Alarms=new List<string>();public void Print(string s){Log.Add(s);} public void Alert(string i,Priority p,string m,string s,int r,System.Windows.Media.Brush a,System.Windows.Media.Brush b){Alarms.Add(m);}
  public void RemoveDrawObject(string t){NinjaTrader.NinjaScript.DrawingTools.Draw.Marks.Remove(t);} public Order GetRealtimeOrder(Order o){return o;}
  // engine
  List<Bar> B;public double SlipPts=0.2;public Func<Order,int> PartFill;public int RealtimeFrom=-1;public bool RejectNext;
  Dictionary<string,double> sl=new Dictionary<string,double>(),tp=new Dictionary<string,double>();List<Order> work=new List<Order>();public List<Trade> OpenT=new List<Trade>(),Trades=new List<Trade>();Dictionary<string,string> exits=new Dictionary<string,string>();
  static double Tick(double p){if(Math.Abs(p*10-Math.Round(p*10))>1e-6)throw new Exception("off tick "+p);return p;}
  public void SetStopLoss(string s,CalculationMode m,double p,bool b){sl[s]=Tick(p);} public void SetProfitTarget(string s,CalculationMode m,double p){tp[s]=Tick(p);}
  void Ent(int d,int q,double p,string s){if(OpenT.Any(t=>t.Signal==s||t.Dir!=d)||work.Any(o=>o.Name==s||o.Dir!=d))throw new Exception("clash "+s);var o2=new Order{Name=s,Dir=d,Qty=q,Limit=Tick(p)};
    if((sl[s]-p)*d>=0||(tp[s]-p)*d<=0)throw new Exception("stop/target on the wrong side"); if(RejectNext){RejectNext=false;OnOrderUpdate(o2,p,0,q,0,0,OrderState.Rejected,DateTime.MinValue,ErrorCode.NoError,"test");return;} work.Add(o2);OnOrderUpdate(o2,p,0,q,0,0,OrderState.Working,DateTime.MinValue,ErrorCode.NoError,"");sent[s]=B[CurrentBar].Ny;}
  Dictionary<string,DateTime> sent=new Dictionary<string,DateTime>();
  public void EnterLongLimit(int b,bool k,int q,double p,string s){Ent(1,q,p,s);} public void EnterShortLimit(int b,bool k,int q,double p,string s){Ent(-1,q,p,s);}
  public void ExitLong(string n,string s){exits[s]=n;} public void ExitShort(string n,string s){exits[s]=n;}
  public void CancelOrder(Order o){if(!work.Remove(o))throw new Exception("cancel of a dead order");OnOrderUpdate(o,o.Limit,0,o.Qty,o.Filled,0,OrderState.Cancelled,DateTime.MinValue,ErrorCode.NoError,"");}
  void Pos(){Position.MarketPosition=OpenT.Count==0?MarketPosition.Flat:OpenT[0].Dir>0?MarketPosition.Long:MarketPosition.Short;}
  void Out(Trade t,double p,string why){OpenT.Remove(t);t.X=p;t.Why=why;t.Out=B[CurrentBar].Ny;t.Pts=(p-t.E)*t.Dir;Trades.Add(t);Pos();OnExecutionUpdate(new Execution{Order=new Order{Name=why,FromEntrySignal=why=="Exit on session close"?"":t.Signal}},"",p,t.Qty,MarketPosition.Flat,"",DateTime.MinValue);}
  public void Run(List<Bar> bars,TimeZoneInfo pc,Action<Strategy> cfg){B=bars;var ny=TimeZoneInfo.FindSystemTimeZoneById("America/New_York");Core.Globals.GeneralOptions.TimeZoneInfo=pc;
   State=State.SetDefaults;OnStateChange();if(cfg!=null)cfg(this);State=State.DataLoaded;OnStateChange();State=State.Historical;OnStateChange();
   Open=new Ser<double>{S=this,A=B.Select(b=>b.O).ToArray()};High=new Ser<double>{S=this,A=B.Select(b=>b.H).ToArray()};Low=new Ser<double>{S=this,A=B.Select(b=>b.L).ToArray()};Close=new Ser<double>{S=this,A=B.Select(b=>b.C).ToArray()};
   Time=new Ser<DateTime>{S=this,A=B.Select(b=>pc.Id==ny.Id?b.Ny:TimeZoneInfo.ConvertTime(b.Ny,ny,pc)).ToArray()};
   for(int i=0;i<B.Count;i++){Bar b=B[i];
    if(i>0&&b.Ny.AddMinutes(-5).AddHours(6).Date!=B[i-1].Ny.AddMinutes(-5).AddHours(6).Date)foreach(var t in OpenT.ToArray())Out(t,B[i-1].C-t.Dir*SlipPts,"Exit on session close");
    CurrentBar=i; if(i==RealtimeFrom){CurrentBar=i-1;State=State.Realtime;OnStateChange();CurrentBar=i;}
    foreach(var t in OpenT.ToArray()){string n;if(exits.TryGetValue(t.Signal,out n))Out(t,b.O-t.Dir*SlipPts,n);} exits.Clear();
    var fresh=new HashSet<Trade>();
    foreach(var o in work.ToArray())if(o.Dir>0?b.L<o.Limit-1e-9:b.H>o.Limit+1e-9){int q=o.Qty-o.Filled;if(PartFill!=null)q=Math.Min(q,PartFill(o));if(q<=0)continue;double p=o.Limit;o.Filled+=q;
      var t=new Trade{Signal=o.Name,Dir=o.Dir,Qty=q,E=p,S=sl[o.Name],T=tp[o.Name],Sent=sent[o.Name],In=b.Ny};OpenT.Add(t);fresh.Add(t);Pos();bool full=o.Filled==o.Qty;if(full)work.Remove(o);
      OnOrderUpdate(o,p,0,o.Qty,o.Filled,p,full?OrderState.Filled:OrderState.PartFilled,DateTime.MinValue,ErrorCode.NoError,"");OnExecutionUpdate(new Execution{Order=o},"",p,q,Position.MarketPosition,"",DateTime.MinValue);}
    foreach(var t in OpenT.ToArray()){bool f=fresh.Contains(t);
      if(t.Dir>0?b.L<=t.S+1e-9:b.H>=t.S-1e-9)Out(t,(f?t.S:t.Dir>0?Math.Min(t.S,b.O):Math.Max(t.S,b.O))-t.Dir*SlipPts,"Stop loss");
      else if(!f&&(t.Dir>0?b.H>t.T+1e-9:b.L<t.T-1e-9))Out(t,t.T,"Profit target");}
    OnBarUpdate();}
  } } }
namespace System.ComponentModel.DataAnnotations { public class RangeAttribute:Attribute{public double Lo,Hi;public RangeAttribute(double a,double b){Lo=a;Hi=b;}} public class DisplayAttribute:Attribute{public string Name{get;set;} public string Description{get;set;} public string GroupName{get;set;} public int Order{get;set;}} }
