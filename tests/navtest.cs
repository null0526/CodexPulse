using System;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using System.Linq;
using System.Collections.Generic;
using System.Windows.Controls.Primitives;
class NavTest{
 static Pulse win;
 const BindingFlags BF=BindingFlags.Instance|BindingFlags.NonPublic;
 static T Get<T>(string n){return (T)typeof(Pulse).GetField(n,BF).GetValue(win);}
 static void Call(string name,params object[] args){typeof(Pulse).GetMethod(name,BF).Invoke(win,args);}
 static T Invoke<T>(string name,params object[] args){return (T)typeof(Pulse).GetMethod(name,BF).Invoke(win,args);}
 static IEnumerable<string> Labels(Canvas canvas){
    foreach(var label in canvas.Children.OfType<TextBlock>())yield return label.Text;
    foreach(var child in canvas.Children.OfType<Canvas>())foreach(var label in Labels(child))yield return label;
 }
 static bool Has(string s){return Labels(Get<Canvas>("surface")).Any(l=>l!=null&&l.Contains(s));}
 static bool NoClocks(){return Get<TextBlock>("elapsedText")==null&&Get<TextBlock>("phaseTime")==null&&Get<TextBlock>("turnClock")==null;}
 static bool save;
 static void Capture(string name){
    if(save)Call("Save",System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ui-check",name));
 }
 static Turn Demo(string sid,string key,string state,double start,double end){
    return new Turn{sid=sid,name="演示任务 "+sid.Substring(0,2),key=key,state=state,start=start,end=end,last=end>0?end:start+3,model="demo-model",effort="high"};
 }
 static void CheckMetrics(double now){
    string sid="QA-demo";
    var done=Demo(sid,"prev","completed",now-380,now-300);
    done.ttft=46.231;done.first=61.605;done.tps=13.6;
    var current=Demo(sid,"open","running",now-100,0);
    current.first=3.142;current.output=300;current.cache=78;
    var other=Demo("Q2-other","else","completed",now-200,now-120);
    other.ttft=2.1;other.tps=999.0;
    var f=new Feed{focus=sid,rows=new[]{other,done},openTurns=new[]{current},lastOk=now};
    var d=new Diagnosis{turn=current.key,activity="work",protocol="WebSocket",phase="最近流事件",why="测试日志",since=now-4};
    f.traces[sid]=d;
    Call("Refresh",f);Call("SelectSession","");
    Check(Get<Turn>("measured")==current&&Has("演示任务 QA")&&Has("3.14")&&!Has("999.0")&&Has("正在工作"),"summary binds one session's live metrics");
    Call("SelectSession",sid);
    Check(Has("本轮首条回复")&&Has("3.14")&&!Has("46.23")&&Has("13.6"),"first reply and previous TTFT remain distinct");
    Capture("active");
    var q=new Request{key="r1",turn=current.key,start=current.start+1,mb=60};
    var net=new HttpStats{pending=new[]{q},ambiguous=2};
    f.http[sid]=net;
    d.protocol="HTTP";d.phase="等待 HTTP 响应";d.current=q;d.since=q.start;d.activity="wait";
    Call("Refresh",f);
    Check(Get<TextBlock>("elapsedText")!=null&&Has("60.0 MB")&&Has("HTTP 已等待"),"unrelated last event does not cancel current HTTP");
    q.turn=done.key;Call("Refresh",f);
    Check(Get<TextBlock>("elapsedText")==null&&!Has("HTTP 已等待"),"wrong request identity rejected");
    q.turn=current.key;d.turn=done.key;Call("Refresh",f);
    Check(Get<TextBlock>("elapsedText")==null&&Get<TextBlock>("phaseTime")==null,"wrong trace identity rejected");
    d.turn=current.key;d.current=null;d.protocol="WebSocket";d.phase="最近流事件";d.activity="work";Call("Refresh",f);
    Check(Get<TextBlock>("elapsedText")==null&&!Has("60.0 MB"),"confirmed WS hides old pending HTTP");
    d.current=q;d.protocol="HTTP";d.phase="等待 HTTP 响应";d.activity="wait";
    f.alerts=new[]{new Notice{sid=sid,level=1,name="演示任务",reason="请求偏大",detail="仅供测试"}};
    f.reports[sid]=new Comparison{stamp=now-240,legacy=true,before=new Sample{count=5,mb=173,seconds=386},after=new Sample{count=5,mb=1.25,seconds=2.8}};
    Call("Refresh",f);Check(Invoke<Notice[]>("VisibleAlerts").Length==1,"live notices available");
    Capture("pending");
    Call("Toggle");Call("ChooseTab",2);
    Check(Has("已排除 2 条歧义请求")&&Has("旧版摘要")&&Has("未复核"),"quarantine and unverifiable history annotated");
    Capture("legacy");
    d.current=null;q.end=q.start+38;q.status=429;net.requests=new[]{q};
    Call("Refresh",f);Call("Toggle");
    Check(!Has("HTTP 429 耗时"),"raw completed request not treated as current");
    d.current=q;Call("Refresh",f);
    Check(Has("HTTP 429 耗时")&&Get<TextBlock>("elapsedText")==null,"error response distinct from pending");
    q.end=0;q.status=0;
    net.requests=new[]{new Request{turn=done.key,start=current.start+40,end=now-1,mb=2,status=200}};
    Call("Toggle");Call("ChooseTab",1);d.current=null;Call("Refresh",f);
    Check(Get<TextBlock>("shareText").Text=="—","HTTP ratio ignores mismatched turns");
    d.current=q;Call("Refresh",f);
    Check(Get<TextBlock>("shareText").Text=="99%","HTTP ratio uses current pending only");
    f.health="partial";f.warning="部分日志不可用";Call("Refresh",f);
    Check(Has("部分日志不可用")&&Has("等待响应")&&Invoke<Notice[]>("VisibleAlerts").Length==1,"partial data preserves unaffected activity and alerts");
    current.stale=true;Call("Refresh",f);
    Check(NoClocks()&&Invoke<Notice[]>("VisibleAlerts").Length==0&&Get<TextBlock>("effectiveText").Text=="—"&&Has("本轮状态待确认"),"one inactive turn pauses its clocks, rates and notices");
    Capture("stale");
    f.health="failed";f.warning="模拟读取异常";current.stale=false;Call("Refresh",f);
    foreach(int section in new[]{0,1,2}){
      Call("ChooseTab",section);
      Check(Has("采集失败")&&Has("上次正常")&&NoClocks()&&Invoke<Notice[]>("VisibleAlerts").Length==0,"failure visible on tab "+section);
    }
    Call("Toggle");current.first=null;Call("Refresh",f);
    Check(Has("采集失败")&&Has("上次正常")&&NoClocks()&&Get<TextBlock>("effectiveText").Text=="—","failure stops compact timers and live TPS");
    Capture("failed");
    f.health="ok";f.warning="";Call("Refresh",f);
    Check(!NoClocks()&&Get<TextBlock>("effectiveText").Text!="—","new healthy snapshot recovers");
    Call("CheckFreshness",9.9);Check(!NoClocks(),"short jitter tolerated");
    Call("CheckFreshness",10.1);
    Check(Has("采集中断")&&NoClocks()&&Invoke<Notice[]>("VisibleAlerts").Length==0,"heartbeat loss pauses data");
    Capture("silent");Call("Heartbeat",now+2);
    Check(!NoClocks()&&Get<Feed>("feed").lastOk==now+2&&Invoke<Notice[]>("VisibleAlerts").Length==1,"heartbeat resumes unchanged healthy feed");
    f.health="failed";Call("Refresh",f);Call("Heartbeat",now+3);
    Check(NoClocks()&&Get<Feed>("feed").lastOk==now+2,"heartbeat cannot overwrite failure");
    f.health="ok";f.alerts=new Notice[0];f.openTurns=new Turn[0];
    var compact=Demo(sid,"c","compacted",now-80,now-50);
    var aborted=Demo(sid,"a","aborted",now-110,now-90);
    var interrupted=Demo(sid,"i","interrupted",now-180,now-120);
    var unknown=Demo(sid,"u","completed",now-240,now-190);
    f.rows=new[]{compact,aborted,interrupted,unknown,done};
    f.traces[sid]=new Diagnosis{turn=compact.key,protocol="WebSocket",phase="已压缩"};
    Call("Refresh",f);
    Check(Has("已压缩")&&!Has("46.23")&&Get<Turn>("measured")==compact&&NoClocks(),"no old TTFT when latest turn compacted");
    Capture("compacted");if(save)Call("SavePicker",System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ui-check","picker"));
    Call("Toggle");Call("ChooseTab",0);
    Check(Get<int>("pages")==2&&Has("已取消")&&Has("已中断")&&Has("未记录")&&Has("4 轮无 TTFT")&&Has("46.23"),"history shows all outcomes and valid-only samples");
    Capture("history");Call("MovePage",1);
    Check(Has("61.61")||Has("61.60"),"valid turn reachable on next page");
    f.rows=new[]{compact};Call("Refresh",f);
    Check(Get<int>("pages")==1&&Has("暂无有效 TTFT 样本"),"history handles zero samples");
 }
 static void CheckActivity(double now){
    var turns=new List<Turn>();
    string[] keys={"work","tool","wait","retry","check","unknown","idle","done"};
    string[] names={"大厅 · 匹配倒计时","关卡 · 测试路径","菜单 · 手柄操作","水面 · 反射效果","音效 · 脚步声","角色 · 动作衔接","结算 · 动画","碰撞 · 平台边缘"};
    string[] status={"正在工作","等工具返回","等待响应","正在重试","需要查看","状态待确认","暂未更新","已结束"};
    string[] phases={"最近流事件","等待工具返回","等待 WebSocket","连接重试","HTTP 429","请求待确认","暂无活动","本轮已结束"};
    var f=new Feed{focus=keys[0],lastOk=now,node="主线路",loadingHistory=true};
    Call("Refresh",f);Call("SelectSession","@follow");Call("ChooseTab",0);
    Check(Has("历史加载中")&&!Has("暂无有效")&&!Has("已结束")&&!Has("中位数"),"cold feed does not publish incomplete history or claim completion");
    Capture("loading-history");
    Call("ChooseTab",2);Check(Has("历史加载中")&&!Has("没有 HTTP"),"HTTP waits for full history");
    Call("ChooseTab",1);Check(Has("正在核对")&&!Has("未匹配"),"selection pending while sessions load");
    Call("Toggle");
    for(int i=0;i<keys.Length;i++){
        var t=Demo(keys[i],"turn-"+i,i==7?"completed":"running",now-120-i,i==7?now-40:0);
        t.name=names[i];t.first=3.25;t.initial=73000;t.output=1104;t.cache=88.1;t.last=now-3;
        var d=new Diagnosis{turn=t.key,protocol=i==4?"HTTP":"WebSocket",phase=phases[i],activity=keys[i],
          since=now-(i==0?3:71),why="计时从最近的流事件开始。没有新日志并不证明模型卡住。",sent=now-79,
          switched=now-99,previous="HTTP",used=104020,limit=256000,estimate=24,samples=9,contextTime=now-40,toolEnd=now-82,toolMs=567};
        if(i==3)d.retry=now-71;
        if(i==7)t.ttft=1.4;
        turns.Add(t);f.traces[t.sid]=d;
    }
    var past=Enumerable.Range(0,12).Select(i=>{
        var t=Demo("work","old-"+i,"completed",now-350-180*i,now-260-180*i);
        t.name=names[0];t.ttft=new[]{1.57,4.53,8.61,1.15,3.7,6.4,5.2,9.7,12.05,4.81,3.97,2.6}[i];
        t.node="主线路";t.tps=21.6;t.initial=76000;return t;
    }).ToArray();
    f.rows=new[]{turns.Last()}.Concat(past).ToArray();f.openTurns=turns.Take(7).ToArray();
    Call("Refresh",f);
    Check(Has("历史加载中")&&Has("正在工作")&&!Has("21.6")&&!Has("12 轮"),"live signal while loading, graph and previous rate withheld");
    Capture("loading-small");
    Call("CheckFreshness",11.0);
    Check(Has("读取时间较长")&&!Has("采集中断")&&NoClocks(),"slow history pauses preview without claiming lost collector");
    Call("Heartbeat",now+2);
    Check(f.lastOk==now,"a preview is not a complete successful sample");
    Call("Refresh",f);
    Click("查看卡顿诊断");
    Check(Get<bool>("wide")&&Get<bool>("following")&&Get<object>("section").ToString()=="Diagnosis"&&Has("历史加载中")&&!Has("TTFT 中位数"),"status opens diagnosis without pinning or partial node statistics");
    Call("SelectSession","tool");f.loadingHistory=false;Call("Refresh",f);
    Check(Get<string>("selected")=="tool"&&Has("等工具返回")&&!Has("历史加载中"),"manual pin survives history completion");
    f.loadingHistory=true;Call("SelectSession","@follow");f.focus="wait";Call("Refresh",f);
    f.loadingHistory=false;Call("Refresh",f);
    Check(Get<string>("selected")=="wait"&&Get<bool>("following")&&Get<object>("section").ToString()=="Diagnosis","follow switches while preloading, completion preserves focus and tab");
    Call("Toggle");
    for(int i=0;i<keys.Length;i++){
        f.focus=keys[i];Call("Refresh",f);
        Check(Has(status[i])&&(!Has("正在工作")||i==0),"plain status "+keys[i]);
        if(i==5)Check(Get<TextBlock>("phaseTime")==null,"unknown activity cannot advance a stage clock");
        Capture("compact-"+keys[i]);
    }
    f.focus="work";var active=turns[0];var trace=f.traces[f.focus];
    trace.sent=active.start-4;Call("Refresh",f);
    Check(!Has("WebSocket")&&Has("正在工作"),"previous turn protocol not shown as current in compact panel");
    trace.sent=now-79;
    trace.transfer="incremental";trace.transferAt=trace.sent;trace.transferReason="复用上次响应";
    active.stale=true;Call("Refresh",f);
    Check(Has("状态待确认")&&!Has("正在工作")&&NoClocks(),"stale wins over transport and activity");
    active.stale=false;Call("Refresh",f);
    Click("查看卡顿诊断");
    Check(Has("增量发送")&&Has("新增输入")&&Has("正在工作"),"incremental explained independently from activity");
    Capture("incremental");
    f.alerts=new[]{new Notice{sid=active.sid,name=active.name,reason="建议压缩",level=2,detail="请先查看请求记录"}};
    Call("Refresh",f);
    Check(!Has("可以先忙别的")&&Has("请先查看请求记录"),"serious alert supersedes all-clear advice");
    f.alerts=new Notice[0];
    trace.transfer="full";trace.transferReason="首次请求";trace.lastFullReason="首次请求";trace.lastFullAt=trace.sent;trace.fullCount=1;
    Call("Refresh",f);
    Check(Has("全量发送")&&Has("首次请求")&&!Has("需要查看")&&Invoke<Notice[]>("VisibleAlerts").Length==0,"first full send is neutral");
    Capture("full");
    trace.transferAt=active.start-1;Call("Refresh",f);
    Check(Has("发送方式待确认")&&!Has("完整发送本次输入"),"prior turn transfer rejected");
    trace.transfer="unknown";trace.transferAt=0;trace.sent=now-12;trace.transferReason="缺少发送记录";trace.lastFullReason="恢复历史";trace.fullCount=2;
    Call("Refresh",f);
    Check(Has("发送方式待确认")&&Has("上次全量")&&Has("恢复历史")&&!Has("增量发送")&&Has("正在工作"),"historical full cannot stand in for latest transfer");
    Capture("unknown-previous");
    trace.turn="previous";Call("Refresh",f);
    Check(!Has("正在工作")&&!Has("上次全量")&&!Has("增量发送")&&!Has("全量发送"),"mismatched diagnosis cannot claim a send mode or current activity");
    trace.turn=active.key;
    trace.protocol="HTTP";Call("Refresh",f);
    Check(!Has("上次全量")&&!Has("发送方式待确认"),"HTTP cannot inherit WebSocket evidence");
    trace.protocol="WebSocket";trace.lastFullAt=active.start-1;Call("Refresh",f);
    Check(!Has("上次全量")&&Has("发送方式待确认"),"unknown mode does not resurrect stale full history");
    trace.lastFullAt=trace.sent;Call("Refresh",f);
    Call("Theme");Capture("dark-unknown-previous");
    trace.transfer="incremental";trace.transferAt=now-5;Call("Refresh",f);Capture("dark-incremental");
    Call("SelectSession","");
    Check(Has("1 个需查看")&&Has("1 个待确认")&&Has("1 个暂未更新")&&Has("进行中  4 个会话")&&Has("等工具返回"),"multi-session overview keeps uncertain work separate");
    Capture("dark-overview");
    Call("SelectSession","@follow");Call("Toggle");
    for(int i=0;i<keys.Length;i++){f.focus=keys[i];Call("Refresh",f);Capture("dark-"+keys[i]);}
    f.focus="work";f.health="failed";Call("Refresh",f);
    Check(!Has("正在工作")&&Has("采集失败")&&NoClocks(),"failed feed wins over a working snapshot");
    Capture("dark-failed");
 }
 static void Check(bool ok,string test){if(!ok)throw new Exception(test);Console.WriteLine(test+" OK");}
 static void KeyTo(UIElement obj,Key key){
     obj.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice,PresentationSource.FromVisual(obj),0,key){RoutedEvent=Keyboard.PreviewKeyDownEvent});
 }
 static void Release(UIElement control){
     control.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.MouseLeftButtonUpEvent});
 }
 static void Click(string name){
   var b=Get<Canvas>("surface").Children.OfType<Border>().First(x=>x.ToolTip!=null&&((ToolTip)x.ToolTip).Content.ToString().StartsWith(name));Release(b);
 }
 [STAThread] static int Main(){
  try{
   save=Environment.GetCommandLineArgs().Contains("--capture");
   if(save)System.IO.Directory.CreateDirectory(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"ui-check"));
   win=new Pulse(true);win.Title="Pulse isolated UI check";win.Topmost=false;win.ShowInTaskbar=false;
   win.Left=-5000;win.Top=-5000;win.Opacity=0;win.Show();
   var turns=new[]{new Turn{sid="test-123456",name="Sample",model="demo",node="",effort="high",end=1234,ttft=4.1}};
   var feed=new Feed{rows=turns,node="",warning=""};
   Call("Refresh",feed);win.UpdateLayout();
   Click("选择监测");var p=Get<Popup>("chooser");
   Check(p.IsOpen&&!Get<bool>("wide"),"popup");
   Get<TextBox>("search").Text="Sample";Check(Get<ListBox>("choices").Items.Count==1,"search");
   KeyTo(p.Child,Key.Escape);
   Check(!p.IsOpen&&Get<string>("selected")=="","cancel");
   Click("选择监测");p=Get<Popup>("chooser");Get<TextBox>("search").Text="123456";KeyTo(p.Child,Key.Enter);
   Check(!p.IsOpen&&Get<string>("selected")=="test-123456"&&!Get<bool>("wide"),"enter");
   Click("查看响应历史");Click("卡顿诊断");Call("Refresh",feed);
   Check(Get<bool>("wide")&&Get<object>("section").ToString()=="Diagnosis","diagnosis");
   Click("回到监测");Click("查看响应历史");Check(Get<object>("section").ToString()=="Diagnosis","remember");
   Click("HTTP 请求");Check(Get<object>("section").ToString()=="Requests","no logs");
   Click("选择监测");((ListBoxItem)Get<ListBox>("choices").Items[1]).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent});
   Check(Get<string>("selected")==""&&Get<object>("section").ToString()=="Requests"&&Get<bool>("wide"),"all sessions");
   feed.focus="test-123456";Call("Refresh",feed);Click("选择监测");
   ((ListBoxItem)Get<ListBox>("choices").Items[0]).RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice,Environment.TickCount,MouseButton.Left){RoutedEvent=UIElement.PreviewMouseLeftButtonUpEvent});
   Check(Get<bool>("following")&&Get<string>("selected")==feed.focus,"follow via picker");
   feed.focus="test-other";Call("Refresh",feed);
   Check(Get<string>("selected")=="test-other"&&Get<object>("section").ToString()=="Requests","track without tab change");
   Call("SelectSession","test-other");feed.focus="test-123456";Call("Refresh",feed);
   Check(!Get<bool>("following")&&Get<string>("selected")=="test-other","pin same session during follow");
   Click("切换到夜间");Click("切换到浅色");
   Check(Get<string>("selected")=="test-other"&&Get<bool>("wide"),"theme does not affect session");
   Call("SelectSession","@follow");feed.focus="-";Call("Refresh",feed);
   Check(Get<string>("selected")=="-","no wrong fallback on unknown route");
   Call("SelectSession","test-123456");
   double now=(DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds;
   turns[0].end=now-200;
   var missing=new Turn{sid="test-123456",name="Sample",model="demo",node="",effort="high",end=now-100};
   feed.rows=new[]{missing,turns[0]};
   Call("Refresh",feed);Click("响应历史");
   Check(Get<int>("pages")==1,"history accepts missing TTFT");
   Click("回到监测");
   Check(Get<Turn>("measured")==missing,"compact uses latest turn without TTFT");
   CheckMetrics(now);
   CheckActivity((DateTime.UtcNow-new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc)).TotalSeconds);
   win.Close();return 0;
  }catch(Exception ex){Console.WriteLine(ex.ToString());return 1;}
 }
}
