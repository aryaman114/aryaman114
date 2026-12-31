//+------------------------------------------------------------------+
//|                                        MgcIctBias_ExportNews.mq5 |
//|  Writes the US news history for backtests of MgcIctBias          |
//+------------------------------------------------------------------+
//  The Strategy Tester can neither download news nor read the MetaTrader calendar. This script saves the calendar once as
//  MgcIctBias_news.csv in the common files folder, where MgcIctBias finds it. Not needed for live trading.
//  Run it on any chart while the terminal is connected, then start the backtest.
//
//  One line per event, New York time:  2026-12-30 14:00,High,FOMC Meeting Minutes
//  The calendar comes in the broker's time. The distance to New York is read from US reports that always come out at 08:30.
//  "High impact" is the rating of MetaTrader; Forex Factory, which the bot uses live, rates some reports differently.
#property copyright "MgcIctBias"
#property version   "1.00"
#property script_show_inputs

input datetime FromDate=D'2022.01.01';   // First day
input datetime ToDate=0;                 // Last day (empty = today)

string Pad(const int v) { return(StringFormat("%02d",v)); }

// US reports that are always released at 08:30 New York time
bool At830(const string code)
  {
   return(StringFind(code,"initial-jobless-claims")==0 || StringFind(code,"nonfarm-payrolls")==0 || StringFind(code,"consumer-price-index")==0
          || StringFind(code,"producer-price-index")==0 || StringFind(code,"retail-sales")==0);
  }

void OnStart(void)
  {
   datetime last=ToDate>0 ? (datetime)((long)ToDate+86400) : TimeTradeServer();
   if(FromDate>=last) { Alert("MgcIctBias_ExportNews: the first day must be before the last day."); return; }

   datetime time[],refTime[];
   int      refDiff[],kind[],n=0,refs=0;
   string   title[];
   for(datetime from=FromDate; from<last; from=(datetime)((long)from+90*86400))
     {
      datetime to=(datetime)MathMin((long)last,(long)from+90*86400-1);
      MqlCalendarValue v[];
      ResetLastError();
      if(!CalendarValueHistory(v,from,to,"US"))
        {
         Alert("MgcIctBias_ExportNews: the calendar could not be read, error ",GetLastError(),". Check the connection and try again.");
         return;
        }
      for(int k=0; k<ArraySize(v) && !IsStopped(); k++)
        {
         MqlCalendarEvent e;
         if(!CalendarEventById(v[k].event_id,e)) continue;
         bool timed=e.time_mode==CALENDAR_TIMEMODE_DATETIME;
         if(timed && At830(e.event_code))
           {
            int d=(int)((long)v[k].time%86400)-(8*3600+1800);       // broker time minus New York time
            if(d<-43200) d+=86400;
            if(d>=43200) d-=86400;
            ArrayResize(refTime,refs+1,1024); ArrayResize(refDiff,refs+1,1024);
            refTime[refs]=v[k].time; refDiff[refs]=d; refs++;
           }
         bool isCpi=StringFind(e.event_code,"consumer-price-index")==0;
         int what=e.type==CALENDAR_TYPE_HOLIDAY ? 2 : timed && (isCpi || e.importance==CALENDAR_IMPORTANCE_HIGH) ? 1 : 0;
         if(what==0) continue;
         string name=e.name;
         if(isCpi && StringFind(name,"CPI ")!=0 && StringFind(name,"Core CPI ")!=0) name="CPI "+name;
         StringReplace(name,",",";");
         ArrayResize(time,n+1,1024); ArrayResize(kind,n+1,1024); ArrayResize(title,n+1,1024);
         time[n]=v[k].time; kind[n]=what; title[n]=name; n++;
        }
     }
   if(n==0 || refs==0) { Alert("MgcIctBias_ExportNews: the calendar is empty for these dates."); return; }

   // a report that came out at an unusual hour must not move the others: the usual distance, one hour more or less is allowed
   int usual=0,most=0;
   for(int h=-24; h<=24; h++)
     {
      int c=0;
      for(int k=0; k<refs; k++) if(refDiff[k]==h*1800) c++;
      if(c>most) { most=c; usual=h*1800; }
     }

   int f=FileOpen("MgcIctBias_news.csv",FILE_WRITE|FILE_TXT|FILE_ANSI|FILE_COMMON);
   if(f==INVALID_HANDLE) { Alert("MgcIctBias_ExportNews: could not write the file, error ",GetLastError()); return; }
   int high=0,holidays=0,cpi=0;
   for(int k=0; k<n; k++)
     {
      long t=(long)time[k];
      if(kind[k]==1)
        {
         long best=-1;
         int  diff=usual;
         for(int i=0; i<refs; i++)
           {
            if(MathAbs(refDiff[i]-usual)>3600) continue;
            long away=MathAbs((long)refTime[i]-t);
            if(best<0 || away<best) { best=away; diff=refDiff[i]; }
           }
         t-=diff;
         high++;
         if(StringFind(title[k],"CPI ")>=0) cpi++;
        }
      else { t-=t%86400; holidays++; }
      MqlDateTime x;
      TimeToStruct((datetime)t,x);
      FileWriteString(f,StringFormat("%04d-",x.year)+Pad(x.mon)+"-"+Pad(x.day)+" "+Pad(x.hour)+":"+Pad(x.min)+","+(kind[k]==1 ? "High," : "Holiday,")+title[k]+"\r\n");
     }
   FileClose(f);
   Print("MgcIctBias_ExportNews: broker time is usually ",DoubleToString(usual/3600.0,1)," hours ahead of New York.");
   Alert("MgcIctBias_ExportNews: ",high," high impact events (",cpi," CPI) and ",holidays," holidays saved for the Strategy Tester.");
  }
//+------------------------------------------------------------------+
