using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using System.Windows.Media.Effects;
using System.Web.Script.Serialization;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using Path=System.IO.Path;

public class Turn {
    public long? output;
    public double[][] samples=new double[0][];
    public int initial;
    public double start,end;
    public double? ttft,first,tps,cache;
    public string model="",effort="",node="",sid="",name="",key="",state="";
    public bool stale;
    public double last;
}
public class Request {public double start,end,mb;public int status;public string key="",turn="";}
public class HttpStats {
    public Request[] requests=new Request[0],pending=new Request[0];
    public double large;
    public int ambiguous;
}
public class Notice {public string sid,name,reason,detail;public int level;public double cut;}
public class Sample {public int count;public double? mb,seconds;}
public class Comparison {public double stamp;public Sample before,after;public bool legacy;}
public class Diagnosis {
    public string turn="";
    public Request current;
    public string activity="unknown",transfer="unknown",transferReason="",lastFullReason="";
    public double transferAt,lastFullAt;
    public int fullCount;
    public string protocol,phase,why,previous;
    public double since,sent,switched,retry,toolEnd,contextTime;
    public int used,limit,estimate,samples,toolMs;
}
public class Feed {
    public string focus="-";
    public string health="ok";
    public bool loadingHistory;
    public double lastOk;
    public Dictionary<string,Diagnosis> traces=new Dictionary<string,Diagnosis>();
    public Notice[] alerts=new Notice[0];
    public Dictionary<string,Comparison> reports=new Dictionary<string,Comparison>();
    public Turn[] rows=new Turn[0];
    public Turn[] openTurns=new Turn[0];
    public Dictionary<string,HttpStats> http=new Dictionary<string,HttpStats>();
    public string node="",warning="";
}
class Pulse:Window {
    const string ink="#191E2C", grey="#687081", faint="#8991A0", blue="#385BEB", coral="#DA5C36", edge="#E8EBF1", hover="#EDF1F9", white="#FFFFFF";
    const double pad=17;
    static FontFamily font=new FontFamily("Segoe UI, Microsoft YaHei UI");
    static DateTime epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc);
    static double Now {get{return (DateTime.UtcNow-epoch).TotalSeconds;}}
    Feed feed=new Feed();
    readonly Stopwatch sinceInput=Stopwatch.StartNew();
    bool silent;
    bool Offline{get{return silent||feed.health=="failed";}}
    bool Frozen(Turn t){return Offline||(t!=null&&t.stale);}
    static string StateLabel(Turn t){
        if(t==null)return "暂无记录";
        switch(t.state){
            case "aborted":return "已取消";
            case "compacted":return "已压缩";
            case "interrupted":return "已中断";
            default:return t.end==0?"进行中":"已结束";
        }
    }
    static string MissingTtft(Turn t){
        return t.state=="aborted"||t.state=="compacted"||t.state=="interrupted"?StateLabel(t):"未记录";
    }
    bool ready,wide,preview;
    enum Section { History, Diagnosis, Requests }
    Section section=Section.History;
    readonly string[] sections={"响应历史","卡顿诊断","HTTP 请求"};
    int days=1,pages=1;
    int[] offsets=new int[3];
    int page{get{return offsets[(int)section];}set{offsets[(int)section]=value;}}
    string[] filters={"","",""};
    string selected="";
    const string Follow="@follow";
    string lastPinned="";
    bool following;
    string followPath=Path.Combine(Path.GetDirectoryName(position),"follow-view");
    string themePath=Path.Combine(Path.GetDirectoryName(position),"appearance.txt");
    static bool night;
    Border shadow;
    Popup chooser;
    Border scope;
    Canvas content;
    bool picking{get{return chooser!=null&&chooser.IsOpen;}}
    const double Small=244,Large=696;
    string prefPath=Path.Combine(Path.GetDirectoryName(position),"panel-state.txt");
    void Remember(){
        if(preview)return;
        try{File.WriteAllText(prefPath,(Topmost?"1":"0")+(WindowState==WindowState.Minimized?"1":"0"));}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    Diagnosis TraceFor(Turn t){
        Diagnosis d;
        return t!=null&&feed.traces.TryGetValue(t.sid,out d)&&d.turn==t.key?d:null;
    }
    Diagnosis TraceNow{get{return TraceFor(Live??Rows.FirstOrDefault());}}
    bool Loading{get{return !ready||feed.loadingHistory;}}
    // The activity belongs to one turn. Transport and send mode are separate
    // evidence: an unknown send mode never cancels a known tool or stream.
    string Activity(Turn t){
        if(Frozen(t))return "unknown";
        if(t==null)return Loading?"loading":"idle";
        if(t.end>0)return "done";
        var d=TraceFor(t);
        if(d==null)return Loading?"loading":"unknown";
        switch(d.activity){
            case "work":case "tool":case "wait":case "retry":case "check":case "idle":return d.activity;
            default:return "unknown";
        }
    }
    static string ActivityName(string kind,Turn t){
        switch(kind){
            case "work":return "正在工作";
            case "tool":return "等工具返回";
            case "wait":return "等待响应";
            case "retry":return "正在重试";
            case "check":return "需要查看";
            case "idle":return t==null?"等待会话":"暂未更新";
            case "loading":return "正在读取";
            case "done":return StateLabel(t);
            default:return "状态待确认";
        }
    }
    string ActivityDetail(string kind,Turn t){
        if(t!=null&&!Frozen(t)&&t.end==0){
            var notice=feed.alerts.FirstOrDefault(a=>a.sid==t.sid);
            if(notice!=null&&(kind=="check"||notice.level>=2))return notice.detail;
        }
        switch(kind){
            case "work":return "有新活动，可以先忙别的";
            case "tool":return "工具尚未返回，久等时看看会话是否需要确认";
            case "wait":return "请求已发出，等待后续响应";
            case "retry":return "Codex 正在自动重试，先等一会儿";
            case "check":return "请求出现异常，请查看具体原因";
            case "idle":return t==null?"选择一个本机会话查看进度":"暂时没有活动记录，任务可能仍在运行";
            case "loading":return "正在读取本机会话";
            case "done":return t.state=="interrupted"?"本轮记录不完整，建议查看会话":"可以返回会话查看结果";
            default:return "暂时缺少可靠记录，无法判断工作进度";
        }
    }
    static string ActivityColor(string kind){
        switch(kind){
            case "work":return "#0D775E";
            case "tool":case "wait":return blue;
            case "check":return "#BA3929";
            case "retry":return "#945700";
            default:return grey;
        }
    }
    static string ActivityFill(string kind){
        switch(kind){
            case "work":return "#E5F7F0";
            case "tool":case "wait":return "#EAF0FF";
            case "check":return "#FFF0EC";
            case "retry":return "#FFF6DD";
            default:return "#F2F5FA";
        }
    }
    readonly Dictionary<string,double> snoozed=new Dictionary<string,double>();
    readonly Dictionary<string,double> flashed=new Dictionary<string,double>();
    string AlertKey(Notice a){return a.sid+"/"+a.level+"/"+a.cut;}
    void Snooze(Notice a){snoozed[AlertKey(a)]=Now+1800;Draw();}
    Notice[] ActiveAlerts(){
        if(Offline)return new Notice[0];
        return feed.alerts.Where(a=>feed.openTurns.Any(t=>t.sid==a.sid&&!t.stale)).ToArray();
    }
    Notice[] VisibleAlerts(){
        return ActiveAlerts().Where(a=>!snoozed.ContainsKey(AlertKey(a))||snoozed[AlertKey(a)]<=Now).ToArray();
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Blink {public uint size;public IntPtr hwnd;public uint flags,count,timeout;}
    [DllImport("user32.dll")] static extern bool FlashWindowEx(ref Blink info);
    void Signal(){
        if(preview)return;
        bool flash=false;
        foreach(var a in VisibleAlerts()){
            var key=AlertKey(a);
            if(flashed.ContainsKey(key)&&flashed[key]>Now)continue;
            flashed[key]=Now+1800;
            flash=true;
        }
        if(flash&&!IsActive){
            var f=new Blink{size=(uint)Marshal.SizeOf(typeof(Blink)),hwnd=new WindowInteropHelper(this).Handle,flags=2,count=3};
            if(f.hwnd!=IntPtr.Zero)FlashWindowEx(ref f);
        }
    }
    void Banner(){
        var list=VisibleAlerts();
        if(list.Length==0)return;
        var a=list[0];bool red=a.level==2;
        var fg=red?"#BA3929":"#945700";
        var bg=red?"#FFF0EC":"#FFF6DD";
        var over=red?"#FFE4DC":"#FFEEC0";
        double x=wide?25:13,y=h-64,width=w-2*x-2;
        Box(x,y,width,52,bg,10);
        Click(x,y,width-34,52,()=>{
            SelectSession(a.sid);
            section=CurrentHttp?Section.Requests:Section.Diagnosis;
            if(!wide)Toggle();else Draw();
        },a.name+" · "+a.detail+"\n点击查看该会话，不会自动压缩。",bg,over);
        Dot(x+15,y+16,4,red?"#EC5944":"#E49312");
        string more=list.Length>1?"  +"+(list.Length-1):"";
        Text(x+26,y+15,a.reason+more+"  ·  "+a.name,12,fg,true,width-63);
        Text(x+13,y+35,a.detail,11.5,fg,false,width-49);
        Icon(x+width-18,y+25,"M4,4 L12,12 M4,12 L12,4","此会话同级提醒静音 30 分钟",()=>Snooze(a),fg,over);
    }
    TextBlock elapsedText;
    double elapsedStart;
    string selectionPath=Path.Combine(Path.GetDirectoryName(position),"selected-session.txt");
    Turn[] Rows{get{return selected==""?feed.rows:feed.rows.Where(r=>r.sid==selected).ToArray();}}
    // In summary mode every current reading belongs to the same identified turn.
    Turn Live{get{
        if(selected!="")return feed.openTurns.FirstOrDefault(t=>t.sid==selected);
        return feed.openTurns.FirstOrDefault(t=>!t.stale)??feed.openTurns.FirstOrDefault();
    }}
    HttpStats Network{get{
        if(feed.http.ContainsKey(selected))return feed.http[selected];
        return feed.reports.ContainsKey(selected)?new HttpStats{requests=new Request[0],pending=new Request[0]}:null;
    }}
    Request CurrentFor(Turn active){
        if(active==null||active.end!=0||Frozen(active)||String.IsNullOrEmpty(active.key))return null;
        var d=TraceFor(active);
        return d!=null&&d.current!=null&&d.current.turn==active.key?d.current:null;
    }
    bool CurrentHttp{get{return CurrentFor(Live)!=null;}}
    string SessionName(){
        if(selected=="")return "全部会话";
        if(following&&selected=="?")return "无法读取当前会话";
        if(following&&selected=="-")return ready?"等待打开本机会话":"正在识别…";
        var r=Live??Rows.FirstOrDefault();
        return r!=null?r.name:(Loading?"正在读取 · ":"暂无近期记录 · ")+selected.Substring(Math.Max(0,selected.Length-6));
    }
    static string Duration(double seconds){
        int s=Math.Max(0,(int)seconds);
        return s<60?s+" s":(s/60)+" 分 "+(s%60).ToString("00")+" 秒";
    }
    Request Pending(){
        var q=CurrentFor(Live);
        return q!=null&&q.end==0?q:null;
    }
    Canvas surface=new Canvas();
    Border panel=new Border();
    Canvas menu=null;
    Grid root=new Grid();
    double w,h;
    static readonly Dictionary<string,SolidColorBrush> palette=new Dictionary<string,SolidColorBrush>();
    static readonly Dictionary<string,string> dim=new Dictionary<string,string>{
        {"#0D775E","#7EE4C4"},{"#E5F7F0","#173B38"},
        {white,"#171B25"},{ink,"#EEF2FB"},{grey,"#B1BBD0"},{faint,"#96A3BA"},{blue,"#93AEFF"},
        {coral,"#FFA380"},{edge,"#303746"},{hover,"#303B53"},{"#101932","#030509"},
        {"#11A67D","#54D5AD"},{"#12A171","#55DAB2"},{"#138460","#63DEBA"},
        {"#C2CBDB","#6C7890"},{"#C8CFDA","#545F75"},{"#CED6EE","#455676"},
        {"#DBE0EB","#404A60"},{"#D8DFEB","#3A455A"},{"#D8E0EC","#414D66"},
        {"#D9E4FF","#364D86"},{"#DDE5FF","#334C7E"},{"#E1E7F4","#303A51"},
        {"#E3E8F0","#353F55"},{"#E6EBF3","#38445C"},{"#E7EDFF","#293C69"},
        {"#E9EDF6","#303B51"},{"#EAF0FF","#263963"},{"#EDF1FB","#303B50"},
        {"#EFF2F7","#10141D"},{"#EFF4FF","#202E4C"},{"#F0F2F6","#10141D"},
        {"#F0F3F9","#323D54"},{"#F1F5FF","#202B42"},{"#F2F5FA","#252E40"},
        {"#F3F5F8","#252C3C"},{"#F4F7FC","#222B3E"},{"#F5F7FB","#222A3B"},
        {"#F5F7FC","#242F45"},{"#496BEE","#94B3FF"},{"#AEBFFF","#4563AC"},
        {"#32385BEB","#558BA8FF"},{"#00385BEB","#008BA8FF"},
        {"#F08052","#FFAF89"},{"#FFBE99","#B4573A"},{"#E49312","#F0B854"},
        {"#F19872","#E98F6B"},{"#F28A60","#FFA17C"},{"#EC5944","#FF866E"},
        {"#BA3929","#FFAC9B"},{"#945700","#FFD186"},{"#996A00","#FCC87C"},
        {"#FFF0EC","#49272B"},{"#FFE4DC","#613437"},{"#FFE8E3","#5D323B"},
        {"#FFF6DD","#40311D"},{"#FFEEC0","#564123"}
    };
    static SolidColorBrush B(string s){
        string mapped;
        if(night&&dim.TryGetValue(s,out mapped))s=mapped;
        if(!palette.ContainsKey(s)){
            var b=new SolidColorBrush((Color)ColorConverter.ConvertFromString(s));b.Freeze();palette[s]=b;
        }
        return palette[s];
    }
    static LinearGradientBrush Fade(string top,string bottom){
        return new LinearGradientBrush(B(top).Color,B(bottom).Color,90);
    }
    static void ScrollStyle(FrameworkElement host){
        var bar=new Style(typeof(ScrollBar));
        const string markup=@"<ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
            xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml' TargetType='ScrollBar'>
            <Track x:Name='PART_Track' Orientation='Vertical' IsDirectionReversed='True'>
             <Track.DecreaseRepeatButton><RepeatButton Command='ScrollBar.PageUpCommand' Opacity='0'/></Track.DecreaseRepeatButton>
             <Track.Thumb><Thumb><Thumb.Template><ControlTemplate TargetType='Thumb'>
                <Border Margin='2' CornerRadius='4' Background='#SCROLL'/>
             </ControlTemplate></Thumb.Template></Thumb></Track.Thumb>
             <Track.IncreaseRepeatButton><RepeatButton Command='ScrollBar.PageDownCommand' Opacity='0'/></Track.IncreaseRepeatButton>
            </Track></ControlTemplate>";
        var template=(ControlTemplate)System.Windows.Markup.XamlReader.Parse(markup.Replace("#SCROLL",night?"#586680":"#B4BFD0"));
        bar.Setters.Add(new Setter(Control.TemplateProperty,template));
        bar.Setters.Add(new Setter(FrameworkElement.WidthProperty,11.0));
        host.Resources[typeof(ScrollBar)]=bar;
    }
    static string F(double? v,string fmt="0.00"){return v.HasValue?v.Value.ToString(fmt):"—";}
    static string When(double t,string fmt="MM/dd  HH:mm"){return epoch.AddSeconds(t).ToLocalTime().ToString(fmt);}
    static string Model(Turn t){return String.IsNullOrEmpty(t.model)?"—":t.model.Replace("gpt-","GPT-").Replace("-astra"," Astra").Replace("-sol"," Sol");}
    static string Effort(Turn t){return String.IsNullOrEmpty(t.effort)?"—":Char.ToUpper(t.effort[0])+t.effort.Substring(1);}
    static string Node(Turn t){return String.IsNullOrEmpty(t.node)?"未记录":t.node;}
    T Add<T>(T el,double x,double y,Canvas parent=null) where T:FrameworkElement {
        Canvas.SetLeft(el,x);Canvas.SetTop(el,y);(parent??content??surface).Children.Add(el);return el;
    }
    Border Box(double x,double y,double width,double height,string fill,double radius=0,Canvas parent=null){
        return Add(new Border{Width=width,Height=height,Background=B(fill),CornerRadius=new CornerRadius(radius)},x,y,parent);
    }
    TextBlock Text(double x,double y,string s,double size=12,string color=ink,bool bold=false,double max=0,Canvas parent=null){
        var t=new TextBlock{Text=s,FontFamily=font,FontSize=size,FontWeight=bold?FontWeights.SemiBold:FontWeights.Normal,Foreground=B(color),
            TextWrapping=TextWrapping.NoWrap,TextTrimming=TextTrimming.CharacterEllipsis,IsHitTestVisible=false};
        if(max>0)t.MaxWidth=max;
        t.Measure(new Size(double.PositiveInfinity,double.PositiveInfinity));
        return Add(t,x,y-t.DesiredSize.Height/2,parent);
    }
    void Right(double right,double y,string s,double size=12,string color=ink,bool bold=false){
        var t=Text(0,y,s,size,color,bold);Canvas.SetLeft(t,right-t.DesiredSize.Width);
    }
    void Dot(double x,double y,double r,string color,Canvas parent=null){
        Add(new Ellipse{Width=2*r,Height=2*r,Fill=B(color),IsHitTestVisible=false},x-r,y-r,parent);
    }
    void Stroke(double x,double y,double x2,double y2,string color,double thick=1,Canvas parent=null){
        Add(new Line{X1=0,Y1=0,X2=x2-x,Y2=y2-y,Stroke=B(color),StrokeThickness=thick,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,IsHitTestVisible=false},x,y,parent);
    }
    void Glyph(double x,double y,string g,string color,double thick=1.4,Canvas parent=null){
        Add(new System.Windows.Shapes.Path{Data=Geometry.Parse(g),Stroke=B(color),StrokeThickness=thick,StrokeLineJoin=PenLineJoin.Round,StrokeStartLineCap=PenLineCap.Round,StrokeEndLineCap=PenLineCap.Round,IsHitTestVisible=false},x,y,parent);
    }
    static void Hint(FrameworkElement el,string hint){
        if(String.IsNullOrEmpty(hint))return;
        el.ToolTip=new ToolTip{Content=hint,FontFamily=font,FontSize=12,Foreground=B(white),Background=B(ink),BorderThickness=new Thickness(0),Padding=new Thickness(10,6,10,6)};
        ToolTipService.SetInitialShowDelay(el,320);
    }
    Border Click(double x,double y,double width,double height,Action action,string hint="",string normal="#00FFFFFF",string over=hover,Canvas parent=null){
        var b=Box(x,y,width,height,normal,7,parent);
        b.Cursor=Cursors.Hand;
        b.MouseEnter+=(s,e)=>b.Background=B(over);
        b.MouseLeave+=(s,e)=>b.Background=B(normal);
        b.MouseLeftButtonDown+=(s,e)=>e.Handled=true;
        b.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;action();};
        Hint(b,hint);return b;
    }
    new void Icon(double x,double y,string g,string hint,Action action,string color=grey,string over=hover){
        Click(x-13,y-13,26,26,action,hint,"#00FFFFFF",over);
        Glyph(x-8,y-8,g,color,1.4);
    }
    void Logo(double x,double y,Canvas parent=null){
        for(int i=0;i<5;i++){
            double len=new double[]{5,13,20,11,6}[i];
            double dy=new double[]{1,0,0,-1,0}[i];
            Stroke(x+4.4*i,y-len/2+dy,x+4.4*i,y+len/2+dy,blue,2.9,parent);
        }
    }
    public Pulse(bool test) {
        preview=test;
        night=false;
        if(!test&&File.Exists(selectionPath)){
            try{string s=File.ReadAllText(selectionPath).Trim();Guid id;if(Guid.TryParse(s,out id))selected=s;}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        lastPinned=selected;
        following=!test&&File.Exists(followPath);
        if(following)selected="-";
        if(!test&&File.Exists(themePath)){
            try{night=File.ReadAllText(themePath).Trim()=="dark";}
            catch(IOException){}catch(UnauthorizedAccessException){}
        }
        Title="Codex Pulse  ·  响应监测";
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;
        AllowsTransparency=true;Background=Brushes.Transparent;Topmost=true;
        ShowActivated=false;WindowStartupLocation=WindowStartupLocation.Manual;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Ideal);
        shadow=new Border{Background=B("#FFFFFF"),CornerRadius=new CornerRadius(19),Margin=new Thickness(pad),
            Effect=new DropShadowEffect{ShadowDepth=4,BlurRadius=21,Color=B("#101932").Color,Opacity=.22,RenderingBias=RenderingBias.Quality}};
        root.Children.Add(shadow);
        panel.Margin=new Thickness(pad);panel.CornerRadius=new CornerRadius(19);
        panel.Background=B(white);panel.BorderBrush=B("#DBE0EB");panel.BorderThickness=new Thickness(.8);
        panel.Child=surface;root.Children.Add(panel);Content=root;
        ApplyColors();
        SizePanel(true);
        surface.Background=Brushes.Transparent;
        surface.MouseLeftButtonDown+=(s,e)=>{
            if(menu!=null){Draw();return;}
            if(e.GetPosition(surface).Y>44)return;
            if(e.LeftButton==MouseButtonState.Pressed){DragMove();RememberPosition();}
        };
        MouseWheel+=(s,e)=>{if(wide&&menu==null&&!picking&&pages>1)MovePage(e.Delta>0?-1:1);};
        KeyDown+=(s,e)=>{
            if(picking){if(e.Key==Key.Escape)EndPick();return;}
            if(e.Key==Key.Space&&!e.IsRepeat)Toggle();
            if(e.Key==Key.Escape){if(menu!=null)Draw();else if(wide)Toggle();}
            if(e.Key==Key.F4&&Keyboard.Modifiers==ModifierKeys.None)Pick();
            if(!e.IsRepeat&&Keyboard.Modifiers==ModifierKeys.Control&&e.Key==Key.D)Theme();
            if(wide&&Keyboard.Modifiers==ModifierKeys.Control&&e.Key>=Key.D1&&e.Key<=Key.D3)ChooseTab((int)e.Key-(int)Key.D1);
        };
        Deactivated+=(s,e)=>{if(menu!=null)Draw();};
        if(!preview&&File.Exists(prefPath)){
            try{
                var prefs=File.ReadAllText(prefPath).Trim();
                Topmost=!prefs.StartsWith("0");
                if(prefs.Length==2&&prefs[1]=='1')WindowState=WindowState.Minimized;
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        StateChanged+=(s,e)=>{Remember();if(WindowState==WindowState.Normal)Draw();};
        Draw();
    }
    void IconImage(ImageSource bmp){base.Icon=bmp;}
    void ApplyColors(){
        shadow.Background=panel.Background=B(white);
        panel.BorderBrush=B("#DBE0EB");
        var icon=new Canvas{Width=32,Height=32};Box(0,0,32,32,white,8,icon);Logo(7,16,icon);
        icon.Measure(new Size(32,32));icon.Arrange(new Rect(0,0,32,32));
        var bmp=new RenderTargetBitmap(64,64,192,192,PixelFormats.Pbgra32);bmp.Render(icon);IconImage(bmp);
    }
    void Theme(){
        night=!night;ApplyColors();
        if(!preview){
            try{File.WriteAllText(themePath,night?"dark":"light");}
            catch(IOException){feed.warning="主题未保存";}
            catch(UnauthorizedAccessException){feed.warning="主题未保存";}
        }
        Draw();
    }
    static string position=Path.GetFullPath(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,@"..\work\window-position.txt"));
    void RememberPosition(){
        if(preview||WindowState!=WindowState.Normal)return;
        try{File.WriteAllText(position,Math.Round(Left+Width/2)+" "+Math.Round(Top));}
        catch(IOException){}catch(UnauthorizedAccessException){}
    }
    void SizePanel(bool initial){
        var area=SystemParameters.WorkArea;
        double center=initial?area.Right-192:Left+Width/2;
        double top=initial?area.Top+63:Top;
        bool restore=false;
        if(initial&&!preview&&File.Exists(position)){
            try{
                string[] v=File.ReadAllText(position).Trim().Split(' ');
                int cx,cy;
                if(v.Length==2&&int.TryParse(v[0],out cx)&&int.TryParse(v[1],out cy)){
                    center=cx;top=cy;restore=true;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        if(!preview){
            double dpi;
            using(var g=System.Drawing.Graphics.FromHwnd(IntPtr.Zero))dpi=g.DpiX/96.0;
            var rect=System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point((int)(center*dpi),(int)((top+65)*dpi))).WorkingArea;
            area=new Rect(rect.Left/dpi,rect.Top/dpi,rect.Width/dpi,rect.Height/dpi);
        }
        w=wide?734:332; h=(wide?Large:Small)+(VisibleAlerts().Length>0?60:0);
        double scale=Math.Min(1,Math.Min((area.Width-4)/(w+2*pad),(area.Height-4)/(h+2*pad)));
        double width=(w+2*pad)*scale;
        double x=initial?(restore?center-width/2:area.Right-width-9):
            (center<area.Left+area.Width/2?Left:Left+Width-width);
        Width=width;Height=(h+2*pad)*scale;
        root.Width=w+2*pad;root.Height=h+2*pad;
        root.LayoutTransform=new ScaleTransform(scale,scale);
        Left=Math.Max(area.Left,Math.Min(x,area.Right-Width));
        Top=Math.Max(area.Top,Math.Min(top,area.Bottom-Height));
    }
    double smallX,smallY,bigX,bigY;
    void Toggle(){
        if(picking)EndPick();
        if(!wide){smallX=Left;smallY=Top;}
        bool back=wide&&Math.Abs(Left-bigX)<2&&Math.Abs(Top-bigY)<2;
        wide=!wide;SizePanel(false);
        if(wide){bigX=Left;bigY=Top;}
        if(back){Left=smallX;Top=smallY;SizePanel(false);}
        Draw();
    }
    void MovePage(int d){page=Math.Max(0,Math.Min(pages-1,page+d));Draw();}
    void ChooseTab(int index){section=(Section)index;Draw();}
    void Header(){
        double left=wide?29:20;
        Logo(left,25);
        Text(left+28,24,"Codex Pulse",wide?15:14,ink,true);
        if(wide)Icon(w-233,25,"M8,1 A7,7 0 1 0 8.01,1 M8,7 L8,11 M8,4.7 L8,4.8","指标说明",()=>Process.Start(Path.Combine(AppDomain.CurrentDomain.BaseDirectory,"说明.txt")));
        double x=w-(wide?29:23);
        Click(x-175,11,62,27,Toggle,wide?"回到监测小窗 · 空格":"查看响应历史、卡顿诊断和 HTTP 请求 · 空格","#EAF0FF","#D9E4FF");
        Text(x-163,24,wide?"收起":"展开",12,blue,true);
        Glyph(x-133,22,wide?"M0,5 L4,1 L8,5":"M0,1 L4,5 L8,1",blue);
        Icon(x-91,25,night?"M8,4 A4,4 0 1 0 8.01,4 M8,0 L8,1.6 M8,14.4 L8,16 M0,8 L1.6,8 M14.4,8 L16,8 M2,2 L3.2,3.2 M12.8,12.8 L14,14 M2,14 L3.2,12.8 M12.8,3.2 L14,2":"M14.9,10 A7,7 0 1 1 6,1.1 A6.7,6.7 0 0 0 14.9,10 Z",
            night?"切换到浅色 · Ctrl+D":"切换到夜间模式 · Ctrl+D",Theme,night?"#F5C778":grey);
        Icon(x-58,25,"M6,2 L14,10 M7,3 L3,8 L2,8 L8,14 L8,13 L13,9 M5,11 L1,15",Topmost?"取消置顶":"置顶",()=>{Topmost=!Topmost;Remember();Draw();},Topmost?blue:grey);
        Icon(x-29,25,"M2,8 L14,8","最小化",()=>WindowState=WindowState.Minimized);
        Icon(x,25,"M3,3 L13,13 M3,13 L13,3","关闭监测",Close,grey,"#FFE8E3");
        double sx=wide?27:14,sw=wide?328:302;
        scope=Click(sx,49,sw,33,Pick,"选择监测会话 · F4\n"+SessionName(),"#F5F7FB","#EDF1FB");
        scope.BorderBrush=B("#E3E8F0");scope.BorderThickness=new Thickness(1);
        Text(sx+11,65,following?"跟随":selected==""?"汇总":"固定",11.5,following?blue:grey,true);
        Stroke(sx+46,58,sx+46,73,"#D8DFEB");
        string caption=SessionName();
        var current=Live??Rows.FirstOrDefault();
        if(!wide&&selected==""&&current!=null)caption+=" · "+current.name;
        Text(sx+57,65,caption,12,ink,true,sw-88);
        Glyph(sx+sw-21,62,"M0,1 L4,5 L8,1",grey);
        if(!wide)return;
        Box(376,48,330,35,"#EFF2F7",10);
        for(int i=0;i<3;i++){
            int index=i;double start=379+108*i;bool on=section==(Section)i;
            string active=night?"#263963":white;
            var button=Click(start,51,107,29,()=>ChooseTab(index),sections[i]+" · Ctrl+"+(i+1),on?active:"#00FFFFFF",on?active:"#E1E7F4");
            if(on)button.Effect=new DropShadowEffect{ShadowDepth=1,BlurRadius=4,Opacity=.14};
            var title=Text(0,65,sections[i],13,on?blue:grey,on);
            Canvas.SetLeft(title,start+(107-title.DesiredSize.Width)/2);
        }
        Stroke(27,95,705,95,edge);
    }
    void Number(double x,double y,double? v,double size,string color=ink){
        var t=Text(x,y,F(v),size,color,true);
        if(v.HasValue)Text(x+t.DesiredSize.Width+4,y+size*.17,"s",size*.5,grey);
    }
    void Spark(Turn[] rows){
        if(rows.Length<1)return;
        double x=149,y=94,width=157;
        var v=rows.Take(30).Reverse().Select(r=>Math.Log(1+r.ttft.Value)).ToList();
        double max=v.Max(),min=v.Min()*.82;
        var points=v.Select((z,i)=>new Point(x+width*(v.Count==1?1.0:(double)i/(v.Count-1)),y-30*(z-min)/Math.Max(.05,max-min))).ToList();
        var g=new StreamGeometry();
        using(var ctx=g.Open()){
            ctx.BeginFigure(new Point(points[0].X,y+5),true,false);ctx.LineTo(points[0],false,false);
            for(int i=1;i<points.Count;i++){
                var p=points[i-1];var q=points[i];double m=(p.X+q.X)/2;
                ctx.BezierTo(new Point(m,p.Y),new Point(m,q.Y),q,true,true);
            }
            ctx.LineTo(new Point(x+width,y+5),false,false);
        }
        Add(new System.Windows.Shapes.Path{Data=g,Fill=Fade("#32385BEB","#00385BEB"),Stroke=B(blue),StrokeThickness=1.7,StrokeLineJoin=PenLineJoin.Round,IsHitTestVisible=false},0,0);
        Point last=points.Last();
        Dot(last.X,last.Y,5.7,"#DDE5FF");Dot(last.X,last.Y,3,blue);
    }
    Turn measured;
    TextBlock effectiveText,recentText,shareText;
    static double? Effective(Turn t,double now,bool recent=false){
        if(t==null||!t.output.HasValue)return null;
        double end=t.end>0?t.end:now;
        double span=end-t.start;
        if(span<1)return null;
        if(!recent||span<=300)return t.output.Value/span;
        return t.samples.Where(q=>q[0]>end-300&&q[0]<=end).Sum(q=>q[1])/300;
    }
    static double? Share(Turn t,HttpStats h,double now,Request p){
        if(t==null||h==null)return null;
        double end=t.end>0?t.end:now,begin=Math.Max(t.start,end-300);
        if(end-begin<1)return null;
        if(String.IsNullOrEmpty(t.key))return null;
        var items=h.requests.Where(q=>q.turn==t.key&&q.end>begin&&q.start<end).ToList();
        if(p!=null&&p.turn==t.key&&p.start<end&&t.end==0)items.Add(new Request{start=p.start,end=end});
        if(items.Count==0)return null;
        double last=begin,seconds=0;
        foreach(var q in items.OrderBy(q=>q.start)){
            double right=Math.Min(end,q.end);
            seconds+=Math.Max(0,right-Math.Max(q.start,last));
            last=Math.Max(last,right);
        }
        return 100*seconds/(end-begin);
    }
    void UpdateRates(){
        if(measured==null||measured.end==0&&Frozen(measured))return;
        double now=Now;
        if(effectiveText!=null)effectiveText.Text=F(Effective(measured,now),"0.0");
        if(Loading)return; // A tail-only preview cannot establish five-minute coverage.
        if(recentText!=null)recentText.Text=F(Effective(measured,now,true),"0.0");
        if(shareText!=null){
            HttpStats h;
            feed.http.TryGetValue(measured.sid,out h);
            double? ratio=Share(measured,h,now,measured.end==0?Pending():null);
            shareText.Text=ratio.HasValue?F(ratio,"0")+"%":"—";
        }
    }
    void Compact(){
        var rows=Rows;var a=Live;
        var graph=Loading?new Turn[0]:rows.Where(r=>r.ttft.HasValue).Take(30).ToArray();
        var t=a==null?rows.FirstOrDefault():Loading?null:rows.FirstOrDefault(r=>r.sid==a.sid&&r.end<=a.start);
        var q=CurrentFor(a);var p=Pending();
        string hint=q!=null?"HTTP 耗时从请求压缩完成到收到状态码，和首条回复分别计时。":
            a==null?"最近一轮的正式 TTFT。缺失时不借用更早的记录。":"首条回复按消息开始计时，正式 TTFT 在本轮结束后记录。";
        if(graph.Length>1&&q==null)hint+="\n曲线只统计"+(selected==""?"全部会话":"所选会话")+"最近 "+graph.Length+" 个有效 TTFT 样本。";
        Hint(Box(12,43,w-24,62,"#00FFFFFF"),hint);
        if(q!=null){
            var wait=(p==null?q.end:Now)-q.start;
            Text(19,54,p==null?"HTTP "+q.status+" 耗时":"HTTP 已等待",11.5,grey);
            var clock=Text(18,81,p==null&&wait<60?F(wait)+" s":Duration(wait),22,p!=null&&wait>=10?coral:ink,true);
            if(p!=null){elapsedText=clock;elapsedStart=p.start;}
            Right(311,54,"压缩后  "+F(q.mb,"0.0")+" MB",12,grey);
            Right(311,79,a.first.HasValue?"本轮首条  "+F(a.first)+" s":"尚无首条回复记录",12,blue);
        }else{
            bool waiting=a!=null&&!a.first.HasValue&&!Frozen(a);
            Text(19,54,a==null?"上轮 TTFT":waiting?"本轮已过":"本轮首条回复",11.5,grey);
            if(waiting){
                turnSince=a.start;
                turnClock=Text(18,81,Duration(Now-a.start),21,ink,true,127);
            }else{
                double? v=a!=null?a.first:t!=null?t.ttft:null;
                Number(18,80,v,v>=100?29:36,ink);
            }
            string label=!ready?"正在读取本机记录":a!=null&&Frozen(a)?"上次记录 · 状态待确认":Loading?"历史加载中":
                waiting?"尚无首条回复记录":a!=null&&graph.Length>0?(selected==""?"全部":"历史")+" TTFT · "+graph.Length+" 轮":
                a!=null?"本轮开始":t==null?"暂无记录":
                !t.ttft.HasValue?MissingTtft(t)+" · 无 TTFT":"完成于 "+When(t.end,"MM/dd HH:mm");
            Right(310,51,label,11.5,grey);
            if(graph.Length>1)Spark(graph);
            else if(graph.Length==1)Right(310,80,"样本不足，暂无趋势",11.5,grey);
            else if(a!=null)Right(310,80,(Loading||waiting||Frozen(a)?"开始于  ":"")+When(a.start,"HH:mm:ss"),12,grey);
        }
        Stroke(20,109,w-20,109,edge);
        measured=a??t;
        Text(19,124,"有效 TPS",11,grey);
        effectiveText=Text(19,144,"—",16,blue,true,65);
        Text(94,124,a==null?"末答 TPS":"上轮末答",11,grey);
        Text(94,144,t!=null&&t.tps.HasValue?"≈"+F(t.tps,"0.0"):"—",14,ink,true,66);
        Text(166,124,"缓存",11,grey);
        Text(166,144,measured==null||measured.cache==null?"—":F(measured.cache,"0.0")+"%",13,ink,true,62);
        var node=Offline?"":feed.node;
        Dot(236,124,3.1,node==""?faint:"#12A171");
        Text(245,124,"线路",11,grey);
        Text(232,144,node==""?"未观测":node,11.5,ink,true,86);
        Hint(Box(14,112,76,44,"#00FFFFFF"),(a!=null?"当前轮":"最近完成轮")+"累计输出 ÷ 整轮秒数，含工具与网络等待。点击诊断查看最近 5 分钟。");
        Hint(Box(90,112,72,44,"#00FFFFFF"),"同一会话最近一轮的末条回答估算 TPS。缺少可靠样本时留空。");
        Hint(Box(162,112,68,44,"#00FFFFFF"),"整轮输入缓存命中率");
        Hint(Box(230,112,88,44,"#00FFFFFF"),node==""?"当前没有可识别的连接":"进程级采样 · "+node);
    }

    string FilterValue(Turn r,int i){return i==0?Model(r):i==1?Effort(r):Node(r);}
    void Choice(int index,double x,double width){
        var all=new[]{"全部模型","推理档位","全部线路"};
        var sel=filters[index];
        var label=sel==""?all[index]:sel;
        Click(x,60,width,29,()=>Options(index,x,width),label,sel==""?"#F3F5F8":"#E7EDFF","#E6EBF3");
        Text(x+11,74,label,12,sel==""?ink:blue,false,width-34);
        Glyph(x+width-21,71,"M0,1 L4,5 L8,1",grey,1.25);
    }
    void Options(int i,double x,double width){
        if(menu!=null){Draw();return;}
        var vals=new[]{""}.Concat(Rows.Select(t=>FilterValue(t,i)).Distinct().OrderBy(s=>s)).ToArray();
        Click(0,96,w-2,550,Draw,"","#00FFFFFF","#00FFFFFF").Cursor=Cursors.Arrow;
        width=Math.Max(width,165);
        double height=Math.Min(330,vals.Length*31+10);
        var b=Box(x,144,width,height,white,11);
        b.Effect=new DropShadowEffect{BlurRadius=19,ShadowDepth=3,Opacity=.17};
        menu=new Canvas{Width=width-10,Height=vals.Length*31};
        var scroll=Add(new ScrollViewer{Content=menu,VerticalScrollBarVisibility=ScrollBarVisibility.Auto,HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,Width=width-10,Height=height-10},x+5,149);
        ScrollStyle(scroll);
        for(int j=0;j<vals.Length;j++){
            string value=vals[j];bool selected=value==filters[i];
            Click(0,j*31,width-10,30,()=>{filters[i]=value;page=0;Draw();},value,selected?"#EAF0FF":white,hover,menu);
            Text(11,j*31+15,value==""?"全部":value,12,selected?blue:ink,selected,width-39,menu);
        }
    }
    void Detail(){
        if(Loading){
            Text(28,76,"响应历史",19,ink,true);
            LoadingCard("历史加载中","近 7 天的记录读完后，图表和统计会自动显示。");
            return;
        }
        Choice(0,27,147);Choice(1,181,121);Choice(2,309,150);
        Box(w-164,59,136,31,"#F0F2F6",9);
        for(int j=0;j<2;j++){
            int d=j==0?1:7;
            double x=w-161+j*65;
            bool on=d==days;
            var btn=Click(x,62,64,25,()=>{days=d;page=0;Draw();},"",on?white:"#00FFFFFF",on?white:edge);
            if(on)btn.Effect=new DropShadowEffect{ShadowDepth=1,BlurRadius=3,Opacity=.12};
            Text(x+(j==0?11:22),74,j==0?"24 小时":"7 天",12,on?ink:grey,on);
        }
        double cutoff=Now-days*86400;
        var data=Rows.Where(t=>t.end>=cutoff&&Enumerable.Range(0,3).All(i=>filters[i]==""||filters[i]==FilterValue(t,i))).ToArray();
        var samples=data.Where(t=>t.ttft.HasValue).ToArray();
        var v=samples.Select(t=>t.ttft.Value).OrderBy(z=>z).ToArray();
        int n=v.Length;
        double? mid=n>0?(v[(n-1)/2]+v[n/2])/2:(double?)null;
        double? p90=n>0?v[(int)Math.Ceiling(.90*n)-1]:(double?)null;
        Text(28,126,"TTFT 中位数",12.5,grey);
        Number(26,158,mid,34,blue);
        Text(217,126,"P90",12.5,grey);
        Number(216,158,p90,30);
        Text(402,126,"至少 10 秒",12.5,grey);
        var slow=Text(401,158,v.Count(z=>z>=10).ToString(),30,ink,true);
        Text(405+slow.DesiredSize.Width,163,"轮",12,grey);
        Text(579,126,"TTFT 样本",12.5,grey);
        Text(578,158,n.ToString(),30,ink,true);
        Stroke(28,193,w-28,193,edge);
        Text(28,217,"首 Token 延迟",14,ink,true);
        Dot(562,218,3.5,blue);Text(572,217,"< 10 s",12,grey);
        Dot(641,218,3.5,"#F28A60");Text(651,217,"≥ 10 s",12,grey);
        Chart(samples.Reverse().ToArray());
        Stroke(28,384,w-28,384,edge);
        Text(28,406,"结束时间",11.5,grey);
        Text(138,406,selected==""?"会话":"模型 / 推理档位",11.5,grey);
        Right(374,406,"TTFT",11.5,grey);
        Right(452,406,"首条回复",11.5,grey);
        Right(523,406,"末答 TPS",11.5,grey);
        Right(594,406,"缓存",11.5,grey);
        Text(616,406,"起始线路",11.5,grey);
        pages=Math.Max(1,(data.Length+3)/4);page=Math.Min(page,pages-1);
        int idx=0;
        foreach(var r in data.Skip(page*4).Take(4)){
            double y=438+idx*35;
            var row=Box(19,y-16,w-38,33,"#00FFFFFF",6);
            row.MouseEnter+=(s,e)=>row.Background=B("#F5F7FC");
            row.MouseLeave+=(s,e)=>row.Background=Brushes.Transparent;
            Hint(row,r.name+"   "+When(r.end,"MM/dd HH:mm:ss")+"   "+Model(r)+" · "+Effort(r)+"    "+Node(r)+"\n"+StateLabel(r)+(r.ttft.HasValue?"":" · 本轮没有记录 TTFT"));
            Text(28,y,When(r.end),12.5,ink);
            if(selected==""){
                Text(138,y,r.name,12,ink,false,163);
                row.Cursor=Cursors.Hand;
                row.MouseLeftButtonDown+=(s,e)=>e.Handled=true;
                row.MouseLeftButtonUp+=(s,e)=>{e.Handled=true;SelectSession(r.sid);};
            }else{
                var m=Text(138,y,Model(r),12.5,ink,true,105);
                Text(146+m.DesiredSize.Width,y,Effort(r),11.5,grey,false,161-m.DesiredSize.Width);
            }
            Right(374,y,r.ttft.HasValue?F(r.ttft)+" s":MissingTtft(r),r.ttft.HasValue?12.5:11.5,!r.ttft.HasValue?grey:r.ttft>=10?coral:blue,true);
            Right(452,y,F(r.first)+(r.first.HasValue?" s":""),12.5);
            Right(523,y,F(r.tps,"0.0"),12.5);
            Right(594,y,F(r.cache,"0.0")+(r.cache.HasValue?"%":""),12.5);
            Text(616,y,r.node==""?"—":r.node,11.5,r.node==""?faint:ink,false,96);
            idx++;
        }
        Stroke(28,564,w-28,564,edge);
        string info="按结束时间排列   ·   本机时间   ·   "+data.Length+" 轮";
        if(n!=data.Length)info+="   ·   "+(data.Length-n)+" 轮无 TTFT，未计入图表";
        Text(28,586,info,11.5,grey,false,490);
        Icon(605,586,"M10,3 L5,8 L10,13","上一页",()=>MovePage(-1),page==0?"#C8CFDA":ink);
        Right(672,585,(page+1)+"  /  "+pages,12,grey,true);
        Icon(694,586,"M6,3 L11,8 L6,13","下一页",()=>MovePage(1),page+1==pages?"#C8CFDA":ink);
    }
    void Chart(Turn[] rows){
        int n=rows.Length;
        double left=66,right=w-28,top=242,bottom=344;
        double peak=n==0?10:Math.Max(10,rows.Max(t=>t.ttft.Value));
        double high=peak<=12?12:peak<=35?35:Math.Max(100,peak);
        Func<double,double> y=v=>bottom-(bottom-top)*Math.Log(1+v)/Math.Log(1+high);
        foreach(double mark in new double[]{0,1,3,10,30,100}){
            if(mark>high)continue;
            var l=Add(new Line{X1=0,X2=right-left,Y1=0,Y2=0,Stroke=B(edge),StrokeThickness=1,StrokeDashArray=mark>0?new DoubleCollection{3,4}:null},left,y(mark));
            l.IsHitTestVisible=false;
            Right(54,y(mark),mark+" s",10.5,faint);
        }
        if(n==0){Text(300,292,ready?"暂无有效 TTFT 样本":"正在读取本机记录…",13,grey);return;}
        double step=(right-left)/n,bw=Math.Min(17,step*.66);
        var bars=new List<Border>();
        for(int i=0;i<n;i++){
            var t=rows[i];double v=t.ttft.Value;
            double bh=Math.Max(2,bottom-y(v));
            var bar=Box(left+(i+.5)*step-bw/2,bottom-bh,bw,bh,blue);
            bar.CornerRadius=new CornerRadius(Math.Min(bw/2,4),Math.Min(bw/2,4),1,1);
            bar.Background=v>=10?Fade("#F08052","#FFBE99"):Fade("#496BEE","#AEBFFF");
            bars.Add(bar);
        }
        int count=Math.Min(n,5);
        for(int j=0;j<count;j++){
            int i=count==1?0:(int)Math.Round(j*(n-1.0)/(count-1));
            string label=When(rows[i].end,days==1?"HH:mm":"MM/dd HH:mm");
            double x=left+step*(i+.5);
            var t=Text(0,362,label,11,faint);
            Canvas.SetLeft(t,Math.Max(left,Math.Min(x-t.DesiredSize.Width/2,right-t.DesiredSize.Width)));
        }
        var hit=Box(left,237,right-left,110,"#00FFFFFF");
        Canvas tip=Add(new Canvas{IsHitTestVisible=false,Visibility=Visibility.Hidden},0,0);
        hit.MouseMove+=(s,e)=>{
            double x=e.GetPosition(surface).X;
            int which=Math.Max(0,Math.Min(n-1,(int)((x-left)/step)));
            var t=rows[which];
            for(int k=0;k<n;k++)bars[k].Opacity=k==which?1:.54;
            tip.Children.Clear();tip.Visibility=Visibility.Visible;
            Canvas.SetLeft(tip,x>520?x-190:x+12);Canvas.SetTop(tip,237);
            Box(0,0,178,76,ink,10,tip);
            Text(12,15,When(t.end,"MM/dd  HH:mm:ss"),11.5,"#CED6EE",false,155,tip);
            Text(12,36,"TTFT   "+F(t.ttft)+" s",14,white,true,155,tip);
            Text(12,58,selected==""?t.name:Model(t)+" · "+Effort(t),11.5,"#CED6EE",false,155,tip);
        };
        hit.MouseLeave+=(s,e)=>{tip.Visibility=Visibility.Hidden;foreach(var b in bars)b.Opacity=1;};
    }
    class Entry {
        public string id,name,desc;
        public Notice alert;
        public Turn turn;
    }
    List<Entry> SessionEntries(){
        var list=new List<Entry>();
        list.Add(new Entry{id="",name="全部会话",desc=Loading?"历史加载中，先看已读取的会话":"汇总最近 7 天的记录"});
        var alerts=ActiveAlerts();
        foreach(var group in feed.openTurns.Concat(feed.rows).GroupBy(t=>t.sid)
           .OrderByDescending(g=>alerts.Where(a=>a.sid==g.Key).Select(a=>a.level).DefaultIfEmpty().Max())
           .ThenByDescending(g=>Activity(g.First())=="check")
           .ThenByDescending(g=>g.Any(t=>t.end==0&&!Frozen(t))).ThenByDescending(g=>g.Max(t=>Math.Max(t.end,t.last)))){
            Turn t=group.First();
            var alert=alerts.FirstOrDefault(a=>a.sid==t.sid);
            bool stale=Frozen(t)&&t.end==0;
            var d=TraceFor(t);
            var mode=d==null||stale?"待确认":d.protocol;
            string info=alert!=null?alert.reason:t.end==0?ActivityName(Activity(t),t):When(t.end,"MM/dd HH:mm");
            string metric=t.ttft.HasValue?"TTFT "+F(t.ttft)+" s":MissingTtft(t);
            if(t.end==0)metric=t.first.HasValue?"首条 "+F(t.first)+" s":stale?"首条未记录":"等待首条";
            info+="  ·  "+mode+"  ·  "+(metric=="未记录"?"无 TTFT":metric);
            list.Add(new Entry{id=t.sid,name=t.name,desc=info,alert=alert,turn=t});
        }
        return list;
    }
    void FollowView(){
        if(!following||picking||menu!=null)return;
        string sid=String.IsNullOrEmpty(feed.focus)?"-":feed.focus;
        if(selected==sid)return;
        selected=sid;offsets=new int[3];filters=new[]{"","",""};
    }
    void ApplySelection(string id){
        following=id==Follow;
        if(following)FollowView();
        else{
            if(selected!=id){offsets=new int[3];filters=new[]{"","",""};}
            selected=id;
            if(id!="")lastPinned=id;
        }
        if(!preview){
            try{
                if(following)File.WriteAllText(followPath,"auto");
                else{
                    File.WriteAllText(selectionPath,selected);
                    if(File.Exists(followPath))File.Delete(followPath);
                }
            }catch(IOException){feed.warning="会话选择未保存";}
            catch(UnauthorizedAccessException){feed.warning="会话选择未保存";}
        }
    }
    TextBox search;
    ListBox choices;
    Border PickerBody(){
        var entries=SessionEntries();
        var last=entries.FirstOrDefault(e=>e.id==lastPinned&&lastPinned!="");
        if(last!=null){
            entries.Remove(last);if(following)last.name="上次固定  ·  "+last.name;
            entries.Insert(1,last);
        }
        entries.Insert(0,new Entry{id=Follow,name="自动跟随 Codex",desc="切换到你最近查看的本机会话"});
        double width=wide?466:370;
        var stack=new StackPanel();
        var card=new Border{Width=width,Padding=new Thickness(10),Background=B(white),BorderBrush=B("#D8E0EC"),BorderThickness=new Thickness(1),CornerRadius=new CornerRadius(13),Child=stack};
        var label=new TextBlock{Text="自动跟随，或选择一个会话固定",FontFamily=font,FontWeight=FontWeights.SemiBold,FontSize=14,Foreground=B(ink),Margin=new Thickness(6,3,0,9)};
        stack.Children.Add(label);
        var input=new Grid();
        search=new TextBox{FontFamily=font,FontSize=13,Foreground=B(ink),Background=Brushes.Transparent,BorderThickness=new Thickness(0),VerticalContentAlignment=VerticalAlignment.Center,Padding=new Thickness(2,0,0,0)};
        var placeholder=new TextBlock{Text="搜索会话名或编号",VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(4,0,0,0),FontFamily=font,FontSize=12,Foreground=B(faint),IsHitTestVisible=false};
        input.Children.Add(search);input.Children.Add(placeholder);
        search.CaretBrush=B(blue);
        stack.Children.Add(new Border{Background=B("#F2F5FA"),CornerRadius=new CornerRadius(7),Padding=new Thickness(7,0,7,0),Height=33,Child=input,Margin=new Thickness(2,0,2,6)});
        choices=new ListBox{Background=Brushes.Transparent,BorderThickness=new Thickness(0),MaxHeight=wide?408:306,HorizontalContentAlignment=HorizontalAlignment.Stretch};
        ScrollStyle(choices);
        ScrollViewer.SetHorizontalScrollBarVisibility(choices,ScrollBarVisibility.Disabled);
        stack.Children.Add(choices);
        var empty=new TextBlock{Text="没有匹配的会话",FontFamily=font,Foreground=B(grey),Margin=new Thickness(8,12,8,12)};
        stack.Children.Add(empty);
        Action render=()=>{
            string q=search.Text.Trim();placeholder.Visibility=search.Text.Length==0?Visibility.Visible:Visibility.Hidden;
            choices.Items.Clear();
            foreach(var item in entries){
                if(q.Length>0&&(item.name+" "+item.id).IndexOf(q,StringComparison.OrdinalIgnoreCase)<0)continue;
                var row=new Canvas{Width=width-54,Height=49};
                bool current=following?item.id==Follow:selected==item.id;
                if(current)Box(0,1,width-54,47,"#EAF0FF",7,row);
                string tone=item.alert==null?grey:item.alert.level==2?coral:"#996A00";
                Dot(13,17,3.5,item.id==Follow?blue:item.alert!=null?tone:item.turn==null?"#C2CBDB":ActivityColor(Activity(item.turn)),row);
                Text(25,15,item.name,12.5,current?blue:ink,true,width-130,row);
                string suffix=item.id!=Follow&&item.id.Length>=6?"  ·  "+item.id.Substring(item.id.Length-6):"";
                Text(25,34,item.desc+suffix,11,tone,false,width-84,row);
                if(current)Glyph(width-81,12,"M0,4 L4,8 L12,0",blue,1.8,row);
                var opt=new ListBoxItem{Content=row,Tag=item.id,Padding=new Thickness(0),BorderThickness=new Thickness(0),Cursor=Cursors.Hand};
                var presenter=new FrameworkElementFactory(typeof(ContentPresenter));
                opt.Template=new ControlTemplate(typeof(ListBoxItem)){VisualTree=presenter};
                Action paint=()=>row.Background=opt.IsMouseOver||opt.IsSelected?B(hover):Brushes.Transparent;
                opt.MouseEnter+=(s,e)=>paint();opt.MouseLeave+=(s,e)=>paint();
                opt.Selected+=(s,e)=>paint();opt.Unselected+=(s,e)=>paint();
                Hint(opt,item.name+"\n"+item.desc+suffix);
                opt.PreviewMouseLeftButtonUp+=(s,e)=>{e.Handled=true;SelectSession(item.id);};
                choices.Items.Add(opt);
            }
            empty.Visibility=choices.Items.Count==0?Visibility.Visible:Visibility.Collapsed;
            if(q.Length>0&&choices.Items.Count>0)choices.SelectedIndex=0;
        };
        search.TextChanged+=(s,e)=>render();
        card.PreviewKeyDown+=(s,e)=>{
            if(e.Key==Key.Escape){e.Handled=true;EndPick();}
            else if((e.Key==Key.Down||e.Key==Key.Up)&&choices.Items.Count>0){
                e.Handled=true;
                choices.SelectedIndex=Math.Max(0,Math.Min(choices.Items.Count-1,choices.SelectedIndex+(e.Key==Key.Down?1:-1)));
                choices.ScrollIntoView(choices.SelectedItem);
            }else if(e.Key==Key.Enter&&choices.SelectedItem!=null){
                e.Handled=true;SelectSession((string)((ListBoxItem)choices.SelectedItem).Tag);
            }
        };
        render();return card;
    }
    void Pick(){
        if(picking){EndPick();return;}
        var card=PickerBody();
        chooser=new Popup{AllowsTransparency=true,PlacementTarget=scope,Placement=PlacementMode.Bottom,
            VerticalOffset=4,HorizontalOffset=wide?0:-15,StaysOpen=false,Child=card};
        chooser.Opened+=(s,e)=>{search.Focus();Keyboard.Focus(search);};
        chooser.Closed+=(s,e)=>{if(!picking){FollowView();Draw();}};
        chooser.IsOpen=true;
    }
    void EndPick(){if(picking)chooser.IsOpen=false;}
    void SelectSession(string sid){
        EndPick();
        ApplySelection(sid);
        Draw();
    }
    string SizeMB(double? v){
        return v.HasValue?F(v,v>=10?"0.0":v>=.01?"0.00":"0.000")+" MB":"—";
    }
    void Compare(Comparison c){
        var b=c.before;var a=c.after;
        Box(26,218,680,78,"#EFF4FF",12);
        Text(45,240,"上下文压缩前后",13,ink,true);
        Text(45,268,When(c.stamp,"HH:mm:ss")+" 完成",11.5,grey);
        Text(200,239,"请求大小",11.5,grey);
        Text(200,266,SizeMB(b.mb)+"  →  "+SizeMB(a.mb),14,ink,true);
        Text(422,239,"等待时间",11.5,grey);
        Text(422,266,(b.count==0?"—":F(b.seconds)+" s")+"  →  "+(a.count==0?"—":F(a.seconds)+" s"),14,ink,true);
        Right(686,239,c.legacy?"旧版摘要 · 未复核":"中位数",11.5,c.legacy?"#996A00":grey,c.legacy);
        Right(686,266,"前 "+b.count+" / 后 "+a.count+" 次",12,blue,true);
        Hint(Box(26,218,680,78,"#00FFFFFF"),"最近一次上下文压缩前后，各取相邻最多 5 次成功 HTTP 请求的中位数。\n"+
          (c.legacy?"旧版保存的摘要，原始日志已不完整，无法复核请求配对。仅供参考。":"只有可匹配的日志才计入，缺失时显示 —。"));
    }
    void Requests(){
        var hst=Network;var p=Pending();var a=Live;var d=TraceNow;
        var r=hst.requests;
        var latest=CurrentFor(a)??r.FirstOrDefault();
        Text(28,78,"HTTP 请求记录",19,ink,true);
        var provenance=Loading?"历史加载中 · 仅显示已读取的记录":d!=null&&d.protocol=="WebSocket"?"最近观测为 WebSocket，下方为历史 HTTP 记录":
           hst.large>0?When(hst.large)+"  曾记录 WebSocket 消息过大":"最近 7 天内可匹配的日志";
        if(hst.ambiguous>0)provenance+="   ·   已排除 "+hst.ambiguous+" 条歧义请求";
        Right(703,78,provenance,12,hst.ambiguous>0?"#996A00":grey);
        Box(26,107,680,98,"#F4F7FC",12);
        Text(46,132,p!=null?"尚无状态码 · 已等待":CurrentFor(a)!=null?"本轮最近 HTTP 耗时":"历史 HTTP 耗时",12,grey);
        double? elapsed=latest!=null?(p!=null?Now:latest.end)-latest.start:(double?)null;
        var clock=Text(45,168,elapsed.HasValue?Duration(elapsed.Value):"—",23,p!=null&&elapsed>=10?coral:blue,true);
        if(p!=null){elapsedText=clock;elapsedStart=p.start;}
        Text(254,132,"压缩后请求大小",12,grey);
        Text(253,168,latest==null?"—":SizeMB(latest.mb),23,ink,true);
        Text(476,132,a==null?"最近结束轮次 TTFT":"本轮首条回复",12,grey);
        var recent=a??Rows.FirstOrDefault();
        double? response=recent==null?null:a==null?recent.ttft:recent.first;
        Text(475,168,response.HasValue?F(response)+" s":recent!=null&&a==null?MissingTtft(recent):"—",23,ink,true);
        bool report=!Loading&&feed.reports.ContainsKey(selected);
        if(report)Compare(feed.reports[selected]);
        int count=report?5:7,dy=report?80:0;
        Text(29,235+dy,"请求时间",12,grey);
        Text(170,235+dy,"请求大小",12,grey);
        Text(310,235+dy,"到状态码的耗时",12,grey);
        Text(631,235+dy,"状态码",12,grey);
        Stroke(29,252+dy,704,252+dy,edge);
        pages=Math.Max(1,(r.Length+count-1)/count);page=Math.Min(page,pages-1);
        var section=r.Skip(page*count).Take(count).ToArray();
        double peak=Math.Max(1,section.Select(q=>q.end-q.start).DefaultIfEmpty().Max());
        int i=0;
        if(r.Length==0)Text(255,report?435:385,Loading?"正在读取历史 HTTP 请求…":"暂无可配对的已完成 HTTP 请求",13,grey);
        foreach(var q in section){
            double v=q.end-q.start,y=275+dy+i++*40;
            Text(29,y,When(q.start,"MM/dd HH:mm:ss"),12,ink);
            Text(170,y,SizeMB(q.mb),13,ink);
            Box(310,y-4,163,8,"#F0F3F9",4);
            Box(310,y-4,Math.Max(2,163*v/peak),8,v>=10?"#F19872":blue,4);
            Text(490,y,v<60?F(v)+" s":Duration(v),13,ink,true);
            Text(631,y,q.status.ToString(),13,q.status>=200&&q.status<300?"#138460":coral,true);
        }
        Stroke(28,554,706,554,edge);
        Text(28,579,"从压缩完成到收到状态码，含上传与服务端等待。该时长不等于 TTFT。",12,grey);
        Icon(605,580,"M10,3 L5,8 L10,13","上一页",()=>MovePage(-1),page==0?"#C8CFDA":ink);
        Right(672,579,(page+1)+"  /  "+pages,12,grey,true);
        Icon(694,580,"M6,3 L11,8 L6,13","下一页",()=>MovePage(1),page+1==pages?"#C8CFDA":ink);
    }
    TextBlock phaseTime,turnClock;
    double phaseSince,turnSince;
    string phaseKind;
    string PhaseDuration(){
        double seconds=Math.Max(0,Now-phaseSince);
        string elapsed=seconds<60?(int)seconds+" 秒":Duration(seconds);
        if(phaseKind=="work"||phaseKind=="idle")return seconds<2?"刚刚更新":(seconds<60?elapsed:(int)(seconds/60)+" 分钟")+"前更新";
        return (phaseKind=="retry"?"已过 ":"已等 ")+elapsed;
    }
    void LoadingCard(string title,string explanation){
        Box(27,241,678,117,"#F4F7FC",14);
        Logo(57,286);
        Text(95,284,title,16,ink,true);
        Text(95,316,explanation,13,grey,false,570);
    }
    string HealthNote(){
        if(Offline){
            if(silent&&Loading)return "读取时间较长 · 等待新的采集结果";
            string last=feed.lastOk>0?"上次正常 "+When(feed.lastOk,wide?"MM/dd HH:mm:ss":"HH:mm:ss"):"尚无可靠记录";
            return (silent?"采集中断":"采集失败")+(feed.lastOk>0?" · 历史快照":"")+" · "+last;
        }
        var t=Live;
        if(t!=null&&t.stale&&(!wide||selected!="")){
            return "本轮状态待确认 · "+(feed.health=="partial"&&!String.IsNullOrEmpty(feed.warning)?
                feed.warning:"最近会话记录 "+Stamp(Math.Max(t.start,t.last)));
        }
        if(feed.health=="partial")return "采集不完整"+(String.IsNullOrEmpty(feed.warning)?"":" · "+feed.warning);
        return feed.warning;
    }
    void StatusLine(){
        var d=TraceNow;
        var t=Live??Rows.FirstOrDefault();
        double y=wide?671:105,left=wide?28:14;
        if(wide)Stroke(left,y-17,w-left-2,y-17,edge);
        string note=HealthNote();
        if(!String.IsNullOrEmpty(note)){
            if(t!=null&&t.end==0&&!Frozen(t)&&(!wide||selected!=""))note=ActivityName(Activity(t),t)+" · "+note;
            string detail=note;
            if(!String.IsNullOrEmpty(feed.warning)&&!note.Contains(feed.warning))detail+="\n"+feed.warning;
            if(Offline)detail+="\n实时计时和预警已暂停，恢复采集后自动更新。";
            else if(feed.health=="partial"&&feed.lastOk>0)detail+="\n上次完整采集 "+When(feed.lastOk,"MM/dd HH:mm:ss");
            string tone=Offline?"#BA3929":"#945700";
            Hint(Box(left,y-16,w-left*2-2,32,Offline?"#FFF0EC":"#FFF6DD",9),detail);
            Dot(left+13,y,3,tone);
            Text(left+24,y,note,11.5,tone,true,w-left*2-34);
            return;
        }
        if(wide&&selected==""){
            Text(left,y,Loading?"历史加载中 · 先显示已读取的会话":"全部会话   ·   近 7 天",12,grey);
            var activities=feed.openTurns.Select(Activity).ToArray();
            int unknown=activities.Count(k=>k=="unknown"),idle=activities.Count(k=>k=="idle"),check=activities.Count(k=>k=="check");
            int active=activities.Count(k=>k=="work"||k=="tool"||k=="wait"||k=="retry");
            Right(w-left,y,(check>0?check+" 个需查看   ·   ":"")+(unknown>0?unknown+" 个待确认   ·   ":"")+(idle>0?idle+" 个暂未更新   ·   ":"")+
                 (Loading&&active==0?"正在核对状态":"进行中  "+active+" 个会话"),12,check>0?"#BA3929":blue);
            return;
        }
        var kind=Activity(t);
        string title=ActivityName(kind,t),meaning=ActivityDetail(kind,t),toneColor=ActivityColor(kind);
        string protocol=d!=null&&d.protocol!="待确认"&&t!=null&&d.sent>=t.start?d.protocol:"";
        string hint=meaning+(d==null||String.IsNullOrEmpty(d.why)?"":"\n"+d.why);
        double right=wide?w-left:w-left-26;
        if(!wide){
            Click(left,y-16,w-left*2-2,32,()=>{section=Section.Diagnosis;Toggle();},
                "查看卡顿诊断 · "+meaning+(d==null?"":"\n"+d.phase+" · "+d.why),ActivityFill(kind),hover);
            Glyph(w-left-18,y-4,"M0,0 L4,4 L0,8",toneColor);
        }else Hint(Box(left,y-15,w-left*2,30,"#00FFFFFF"),hint);
        Dot(left+(wide?4:13),y,3.6,toneColor);
        Text(left+(wide?16:24),y,title,13,toneColor,true,82);
        if(wide){
            Text(left+106,y,meaning,12,grey,false,329);
            Right(right-132,y,protocol,12,blue,true);
        }else{
            string middle=kind=="check"&&d!=null?d.phase:protocol;
            Text(left+102,y,middle,11.5,grey,false,80);
        }
        if(d!=null&&d.since>0&&(kind=="work"||kind=="idle"||kind=="tool"||kind=="retry"||kind=="wait"&&(wide||Pending()==null))){
            phaseKind=kind;
            phaseSince=d.since;
            phaseTime=Text(0,y,PhaseDuration(),11.5,grey,true);
            phaseTime.TextAlignment=TextAlignment.Right;phaseTime.Width=wide?120:94;Canvas.SetLeft(phaseTime,right-phaseTime.Width);
        }else{
            string action=kind=="check"?"查看原因":kind=="done"?Stamp(t.end):kind=="loading"?"请稍候":
                kind=="unknown"?"等新记录":kind=="work"?"有新活动":kind=="idle"?"":wide?"请稍候":"查看详情";
            if(!wide&&selected==""&&kind=="check")action="查看会话";
            Right(right,y,action,11.5,toneColor,true);
        }
    }
    static string Stamp(double stamp){return stamp>0?When(stamp,"HH:mm:ss"):"—";}
    static string Band(Turn r){return r.initial<=0?"":r.initial<32000?"<32K":r.initial<128000?"32–128K":"≥128K";}
    static string Median(IEnumerable<double> src){
        var v=src.OrderBy(f=>f).ToArray();
        return F((v[(v.Length-1)/2]+v[v.Length/2])/2)+" s";
    }
    static bool InTurn(Turn t,double stamp){
        return stamp>0&&stamp>=t.start&&(t.end==0||stamp<=t.end);
    }
    void TransferLine(Turn t,Diagnosis d){
        bool known=InTurn(t,d.transferAt);
        bool full=known&&d.transfer=="full",incremental=known&&d.transfer=="incremental";
        bool previous=InTurn(t,d.lastFullAt)&&d.fullCount>0;
        string title=incremental?"增量发送":full?"全量发送":"发送方式待确认";
        string reason=String.IsNullOrEmpty(d.transferReason)?"缺少发送记录":d.transferReason;
        string explanation=d.transfer=="unknown"?reason:"缺少发送记录";
        if(incremental)explanation="复用上次响应，只发送新增输入";
        if(full)explanation="完整发送本次输入"+(String.IsNullOrEmpty(d.transferReason)?"":" · "+reason);
        string prior=previous?"上次全量 "+Stamp(d.lastFullAt)+(String.IsNullOrEmpty(d.lastFullReason)?"":" · "+d.lastFullReason):"";
        string tooltip=(full||incremental?"本轮最近一次已确认的 WebSocket 请求 · "+Stamp(d.transferAt):
            "这次请求缺少明确的发送记录。仅凭 WebSocket 连接无法判断是否复用了上次响应。")+
            "\n首个请求可能需要完整发送。发送方式不能说明实际传输了多少字节。";
        if(previous)tooltip+="\n"+prior+(Loading?"":" · 本轮当前上下文已有 "+d.fullCount+" 次全量发送记录");
        Stroke(45,194,686,194,"#D8E0EC");
        Text(45,213,title,12.5,incremental?blue:ink,true);
        bool showPrevious=!full&&!incremental&&previous;
        Text(167,213,explanation,12,grey,false,showPrevious?235:415);
        if(showPrevious)Text(411,213,prior,11.5,grey,false,276);
        else if(full||incremental)Right(686,213,Stamp(d.transferAt),12,grey);
        Hint(Box(32,195,667,36,"#00FFFFFF"),tooltip);
    }
    void Diagnose(){
        var d=TraceNow;
        var t=Live??Rows.FirstOrDefault();
        Text(28,74,"卡顿诊断",20,ink,true);
        if(t==null||d==null){
            if(Loading)LoadingCard("正在核对会话","会话记录读取完成后，诊断会自动更新。");
            else Text(28,128,"尚未匹配到会话日志。可从顶部选择一个近期会话。",13,grey);
            return;
        }
        Text(140,76,t.name,13,grey,false,553);
        bool ws=d.protocol=="WebSocket";
        Box(26,101,680,ws?132:110,"#F1F5FF",14);
        Text(45,121,"最近协议",12,grey);
        Text(44,148,d.protocol,21,blue,true);
        Text(209,121,"最近阶段",12,grey);
        bool unconfirmed=Frozen(t)&&t.end==0;
        Text(208,148,unconfirmed?"状态待确认":d.phase,19,ink,true,250);
        Text(504,121,"最近请求记录",12,grey);
        Text(503,148,Stamp(d.sent),20,ink,true);
        Text(45,177,unconfirmed?(Offline?"已暂停实时计时。以下为上次采集的数据。":"暂时缺少可靠的活动记录，已暂停本轮计时和预警。"):d.why,12,grey,false,643);
        if(ws)TransferLine(t,d);
        int top=ws?252:242;
        string change=d.switched>0?Stamp(d.switched)+"   "+d.previous+" → "+d.protocol:"日志内未见协议切换";
        Text(28,top,"协议切换",12,grey);
        Text(28,top+23,change,13,ink,true);
        Text(326,top,"最近重试",12,grey);
        Text(326,top+23,Stamp(d.retry),13,ink,true);
        Text(500,top,"最近一次工具耗时",12,grey);
        Text(500,top+23,d.toolEnd==0?"—":F(d.toolMs/1000.0)+" s   ·   "+Stamp(d.toolEnd),13,ink,true);
        Stroke(27,296,705,296,edge);
        Text(28,319,"上下文增长",15,ink,true);
        if(d.limit>0){
            double frac=Math.Min(1.0,(double)d.used/d.limit);
            Right(702,319,(d.used/1000.0).ToString("0.0")+"K  /  "+(d.limit/1000.0).ToString("0.0")+"K    "+(frac*100).ToString("0")+"%",13,ink,true);
            Box(28,342,674,8,"#E9EDF6",4);Box(28,342,Math.Max(3,frac*674),8,frac>=.85?coral:blue,4);
            string more=Loading?"历史加载中，暂不预测":d.estimate>0?"按最近 "+d.samples+" 次用量粗估，"+(d.estimate>100?"距阈值超过 100 次模型请求":"约 "+d.estimate+" 次模型请求后接近自动压缩阈值"):"趋势不足，暂不预测";
            Text(28,374,more+"   ·   采样 "+Stamp(d.contextTime),12,grey,false,674);
        }else Text(28,353,Loading?"正在读取自动压缩阈值…":"当前日志没有可用的自动压缩阈值。",12,grey);
        Stroke(27,400,705,400,edge);
        measured=t;
        Text(28,420,"整轮有效 TPS",12,grey);
        effectiveText=Text(27,445,"—",18,blue,true);
        Text(200,420,"近 5 分钟 TPS",12,grey);
        recentText=Text(199,445,"—",18,ink,true);
        Text(363,420,"近 5 分钟 HTTP 等待",12,grey);
        shareText=Text(362,445,"—",18,ink,true);
        Text(583,420,"累计输出",12,grey);
        Text(582,445,t.output.HasValue?t.output.Value.ToString("N0"):"—",18,ink,true);
        Hint(Box(27,406,678,55,"#00FFFFFF"),"近 5 分钟只统计本轮，短轮次按实际时长。按用量落盘时间统计输出，含推理。HTTP 等待按匹配到的时间段去重，不含 WebSocket。");
        Stroke(27,466,705,466,edge);
        Text(28,486,"线路对比",14,ink,true);
        if(Loading){
            Text(28,525,"历史加载中，完成后会补齐近 5 分钟的数据和线路对比。",13,grey);
            return;
        }
        string band=Band(t);
        var groups=feed.rows.Where(r=>r.model==t.model&&r.effort==t.effort&&band!=""&&Band(r)==band&&
           r.node!=""&&r.node!="多线路"&&r.ttft.HasValue).GroupBy(r=>r.node).OrderByDescending(g=>g.Count()).Take(3).ToList();
        Text(119,486,"近 7 天  ·  "+Model(t)+"  ·  "+Effort(t)+"  ·  "+(band==""?"等待首请求用量":band+" tokens"),12,grey,false,573);
        if(groups.Count==0)Text(28,525,"暂无同条件线路样本。后续匹配的轮次会自动计入。",13,grey);
        int i=0;
        foreach(var g in groups){
            double y=512+i++*22;
            Text(28,y,g.Key,13,ink,true,285);
            Text(353,y,g.Count()+" 轮",12,grey);
            Right(702,y,"TTFT 中位数    "+Median(g.Select(q=>q.ttft.Value)),13,blue,true);
        }
        Text(28,579,"线路来自进程级采样，样本不足时不宜排名。HTTP 等待无法拆分上传与服务端耗时。",11.5,grey);
        Stroke(27,600,705,600,edge);
    }
    void Overview(){
        bool http=section==Section.Requests;
        var list=SessionEntries().Skip(1).Where(e=>!http||feed.http.ContainsKey(e.id)||feed.reports.ContainsKey(e.id)).ToArray();
        Text(28,77,http?"各会话 HTTP 请求":"各会话运行状态",18,ink,true);
        Right(704,77,Loading?"历史加载中 · 当前为已读取的会话":"选择一行查看该会话详情",12,grey);
        Text(30,121,"会话",12,grey);
        Text(329,121,http?"最近请求":"当前状态",12,grey);
        Text(462,121,http?"请求大小":"最近协议",12,grey);
        Right(697,121,http?"HTTP 耗时":"最近重试",12,grey);
        Stroke(29,141,704,141,edge);
        pages=Math.Max(1,(list.Length+7)/8);page=Math.Min(page,pages-1);
        int i=0;
        if(list.Length==0)Text(222,287,Loading?"正在读取会话记录…":http?"近 7 天暂无 HTTP 请求记录":"暂无可用会话记录",14,grey);
        foreach(var entry in list.Skip(page*8).Take(8)){
            double y=168+i++*48;
            var state=Activity(entry.turn);
            var d=TraceFor(entry.turn);
            var info=entry.name+"\n"+ActivityDetail(state,entry.turn);
            if(d!=null&&!Frozen(entry.turn))info+="\n"+d.phase+" · "+d.why;
            Click(22,y-21,688,43,()=>SelectSession(entry.id),info);
            Dot(35,y,3.5,ActivityColor(state));
            Text(47,y,entry.name,12.5,ink,true,262);
            if(http){
                HttpStats net;
                feed.http.TryGetValue(entry.id,out net);
                var q=CurrentFor(entry.turn)??(net==null?null:net.requests.FirstOrDefault());
                string missing=Loading?"正在读取":net!=null&&net.ambiguous>0?"已排除歧义请求":"暂无已完成请求";
                Text(329,y,q!=null?When(q.start):missing,12,grey);
                Text(462,y,q!=null?SizeMB(q.mb):"—",12,ink);
                Right(697,y,q==null?"—":q.end==0?"待状态码":F(q.end-q.start)+" s",13,ink,true);
            }else{
                Text(329,y,ActivityName(state,entry.turn),12.5,ActivityColor(state),true);
                Text(462,y,d==null?"待确认":d.protocol,12.5,ink,false,152);
                Right(697,y,d==null?"—":Stamp(d.retry),12,grey);
            }
        }
        Stroke(28,553,704,553,edge);
        Text(29,581,(Loading?"已读取 ":"")+list.Length+" 个会话",12,grey);
        Icon(605,580,"M10,3 L5,8 L10,13","上一页",()=>MovePage(-1),page==0?"#C8CFDA":ink);
        Right(672,579,(page+1)+"  /  "+pages,12,grey,true);
        Icon(694,580,"M6,3 L11,8 L6,13","下一页",()=>MovePage(1),page+1==pages?"#C8CFDA":ink);
    }
    void Draw(){
        if(!picking){menu=null;FollowView();}
        phaseTime=turnClock=null;
        measured=null;effectiveText=recentText=shareText=null;
        if(WindowState==WindowState.Normal&&h!=(wide?Large:Small)+(VisibleAlerts().Length>0?60:0))SizePanel(false);
        elapsedText=null;menu=null;content=null;pages=1;surface.Children.Clear();Header();
        content=Add(new Canvas{Width=w-2,Height=wide?600:156},0,wide?50:82);
        if(!wide)Compact();
        else if(section==Section.History)Detail();
        else if(selected=="")Overview();
        else if(section==Section.Diagnosis)Diagnose();
        else if(Network!=null)Requests();
        else {
            Text(28,77,"HTTP 请求",19,ink,true);
            if(Loading)LoadingCard("历史加载中","正在读取本机会话的 HTTP 请求记录。");
            else {
                Text(231,230,"这个会话近期没有 HTTP 请求记录",16,ink,true);
                Text(186,268,"WebSocket 不计入这里。切到「卡顿诊断」查看会话当前状态。",12,grey);
            }
        }
        content=null;
        StatusLine();
        UpdateRates();
        Banner();
    }
    void Refresh(Feed value){
        // A chooser or filter can defer normal repainting, but a lost source
        // must stop current timers and retire its notices even while open.
        bool healthChange=silent||value.health!=feed.health||value.warning!=feed.warning||
          !value.openTurns.Where(t=>t.stale).Select(t=>t.sid).SequenceEqual(feed.openTurns.Where(t=>t.stale).Select(t=>t.sid));
        feed=value;ready=true;silent=false;sinceInput.Restart();
        if(healthChange){EndPick();menu=null;}
        FollowView();
        if(menu==null&&!picking)Draw();
        Signal();
    }
    void Heartbeat(double stamp){
        sinceInput.Restart();
        if(!Loading&&feed.health=="ok")feed.lastOk=stamp;
        if(silent){
            silent=false;
            EndPick();Draw();Signal();
        }
    }
    void CheckFreshness(double seconds){
        if(!silent&&seconds>=10){
            silent=true;
            EndPick();Draw();
        }
    }
    void SavePicker(string name){
        var body=PickerBody();
        body.Measure(new Size(480,600));body.Arrange(new Rect(body.DesiredSize));body.UpdateLayout();
        var image=new RenderTargetBitmap((int)(body.ActualWidth*1.5),(int)(body.ActualHeight*1.5),144,144,PixelFormats.Pbgra32);
        image.Render(body);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(image));
        using(var f=File.Create(name+".png"))png.Save(f);
    }
    void CheckNavigation(){
        var items=SessionEntries();
        if(items.Count<2)return;
        var target=items[1];
        SelectSession(target.id);
        SavePicker("picker");
        search.Text=target.id;
        if(choices.Items.Count!=1||wide||selected!=target.id)Environment.Exit(10);
        search.Text="no-such-session-14591";
        if(choices.Items.Count!=0)Environment.Exit(11);
        Toggle();ChooseTab(1);Refresh(feed);SelectSession("");
        if(!wide||section!=Section.Diagnosis)Environment.Exit(12);
        Toggle();Toggle();
        if(!wide||section!=Section.Diagnosis||selected!="")Environment.Exit(13);
        ChooseTab(2);SelectSession(target.id);Refresh(feed);
        if(!wide||selected!=target.id||section!=Section.Requests)Environment.Exit(14);
        Toggle();ChooseTab(0);SelectSession("");
    }
    void Save(string name){
        root.Measure(new Size(root.Width,root.Height));root.Arrange(new Rect(0,0,root.Width,root.Height));root.UpdateLayout();
        var bmp=new RenderTargetBitmap((int)(root.Width*1.5),(int)(root.Height*1.5),144,144,PixelFormats.Pbgra32);
        bmp.Render(root);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bmp));
        using(var f=File.Create(name+".png"))png.Save(f);
    }
    [STAThread] public static void Main(string[] args){
        bool test=args.Length>0&&args[0]=="--preview";
        var json=new JavaScriptSerializer{MaxJsonLength=Int32.MaxValue};
        var win=new Pulse(test);
        if(test){
            win.Refresh(json.Deserialize<Feed>(Console.ReadLine()));
            if(args.Length>1&&args[1]=="alerts"){
                var alerts=win.VisibleAlerts();
                if(alerts.Length!=2||alerts[0].level!=2)Environment.Exit(3);
                win.Save("danger");win.Theme();win.Save("dark-danger");win.Snooze(alerts[0]);win.Save("caution");
                if(win.VisibleAlerts().Length!=1)Environment.Exit(4);
                win.Snooze(alerts[1]);if(win.h!=Small)Environment.Exit(5);
                alerts[1].level=2;if(win.VisibleAlerts().Length!=1)Environment.Exit(6);
                win.snoozed.Clear();win.Draw();win.Save("flags");
                win.SelectSession(alerts[0].sid);
                if(win.selected!=alerts[0].sid||win.wide)Environment.Exit(7);
                return;
            }
            win.CheckNavigation();win.Save("compact");
            if(win.feed.http.Count>0){
                win.SelectSession(win.feed.http.Keys.First());win.Save("locked");
                win.Toggle();win.Save("defaultDetail");win.ChooseTab(2);win.Save("network");win.ChooseTab(1);win.Save("diagnose");win.SelectSession("");
                win.Save("overview");win.ChooseTab(0);
            }else{win.Toggle();}
            win.Save("today");win.days=7;win.Draw();win.Save("week");
            win.MovePage(1);win.Options(0,27,147);win.Save("menu");
            win.filters[0]="empty";win.Draw();win.Save("empty");
            win.Toggle();win.Theme();
            win.SelectSession(Follow);win.Save("night");win.SavePicker("night-picker");
            win.Toggle();win.Save("night-history");win.ChooseTab(1);win.Save("night-diagnose");
            win.ChooseTab(2);win.Save("night-http");win.Theme();win.Theme();
            if(!night||!win.following||win.section!=Section.Requests)Environment.Exit(15);
            win.SelectSession("");win.ChooseTab(0);win.Save("night-all");
            return;
        }
        var timer=new DispatcherTimer{Interval=TimeSpan.FromSeconds(1)};
        int ticks=0;
        timer.Tick+=(s,e)=>{
            ticks++;
            win.CheckFreshness(win.sinceInput.Elapsed.TotalSeconds);
            win.UpdateRates();
            if(win.phaseTime!=null)win.phaseTime.Text=win.PhaseDuration();
            if(win.turnClock!=null)win.turnClock.Text=Duration(Now-win.turnSince);
            if(win.elapsedText!=null){
                win.elapsedText.Text=Duration(Now-win.elapsedStart);
                if(Now-win.elapsedStart>=10)win.elapsedText.Foreground=B(coral);
            }
            if(win.picking)return;
            if(ticks%10==0&&win.snoozed.Values.Any(t=>t<=Now)){
                foreach(var key in win.snoozed.Where(k=>k.Value<=Now).Select(k=>k.Key).ToArray())win.snoozed.Remove(key);
                win.Draw();win.Signal();
            }else if(win.menu==null&&!win.IsMouseOver&&win.wide&&ticks%30==0)win.Draw();
        };timer.Start();
        var thread=new Thread(()=>{
            try{
                string line;
                while((line=Console.ReadLine())!=null){
                    if(line.StartsWith("@",StringComparison.Ordinal)){
                        double stamp;
                        if(double.TryParse(line.Substring(1),System.Globalization.NumberStyles.Float,
                            System.Globalization.CultureInfo.InvariantCulture,out stamp)&&stamp>0&&stamp<253402300799)
                            win.Dispatcher.Invoke(new Action(()=>win.Heartbeat(stamp)));
                        continue;
                    }
                    var data=json.Deserialize<Feed>(line);
                    win.Dispatcher.Invoke(new Action(()=>win.Refresh(data)));
                }
            }finally{win.Dispatcher.BeginInvoke(new Action(win.Close));}
        });
        thread.IsBackground=true;thread.Start();
        new Application().Run(win);
    }
}
