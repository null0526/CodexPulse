"""Single-instance launcher and local metric feed for the WPF window."""
import ctypes as ct
from ctypes import wintypes
import json, time, threading, subprocess, sys, sqlite3, re
from contextlib import closing
from pathlib import Path
from pulse import Monitor, route, preserve_reports, FRESH
import lifecycle as life
from tracepulse import Traces

BASE=Path(__file__).resolve().parent
FOLLOW=BASE.parent/'work'/'follow-view'
ROUTE_DB=Path.home()/'.codex'/'.codex-global-state.sqlite'
LOCAL_ID=re.compile(r'/local/([0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12})/?(?:[?#].*)?$',re.I)

def focused(db=ROUTE_DB):
    # The desktop updates this preference when the focused route changes.
    # Return no match for a home page, settings, a remote host or a draft.
    try:
        with closing(sqlite3.connect(db.as_uri()+'?mode=ro',uri=True,timeout=.05)) as conn:
            rows=conn.execute("SELECT value FROM settings WHERE key='desktop-last-route-v1' LIMIT 2").fetchall()
        if len(rows)!=1:return '-'
        value=json.loads(rows[0][0])
        route=value.get('route') if isinstance(value,dict) else value
        hit=LOCAL_ID.fullmatch(route) if isinstance(route,str) else None
        return hit[1].lower() if hit else '-'
    except (sqlite3.Error,ValueError,OSError,TypeError):
        return '?'
TITLE='Codex Pulse  ·  响应监测'
user=ct.windll.user32
kernel=ct.windll.kernel32
state=('',0)

def sample():
    global state
    while True:
        try:
            n=route()
        except Exception:
            n=''
        state=(n,time.time())
        time.sleep(4)

def view(t):
    return dict(key=t.key,state=t.state,stale=t.stale,start=t.start,end=t.end,model=t.model,
                effort=t.effort,sid=t.sid,name=t.name,last=t.last,
                ttft=t.ttft,first=t.first,tps=t.tps,cache=t.cache,node=t.node,initial=t.initial,
                output=t.out if t.samples else None,samples=list(t.samples))

class Collector:
    """Publish a complete snapshot or explicitly invalidate the last good one."""
    def __init__(self,monitor=None,traces=None):
        self.monitor=monitor or Monitor()
        self.traces=traces or Traces()
        self.snapshot={}
        self.last_ok=0

    def preview(self,selected):
        # Preview data never enters alerts, archived summaries, or the full reader.
        rows,active=[],[]
        diagnostics={}
        try:
            rows,active=self.monitor.preview(selected)
            diagnostics=self.traces.scan(rows,active,persist=False)
        except Exception as e:
            life.log('preview unavailable '+type(e).__name__)
            for t in active:
                t.stale |= time.time()-max(t.last,t.start)>FRESH
        return dict(loadingHistory=True,health='ok',lastOk=0,warning='',node='',
                    rows=list(map(view,rows)),openTurns=list(map(view,active)),alerts=[],
                    reports={},http={},traces=diagnostics)

    def collect(self,node,observed):
        try:
            rows,active,warning=self.monitor.scan(node,observed)
            warnings=[warning] if warning else []
            trace_data={}
            http={}
            extra=dict(alerts=[],reports={})
            try:
                trace_data=self.traces.scan(rows,active)
                http=self.traces.http
                if self.traces.warning:warnings.append(self.traces.warning)
            except Exception as e:
                warnings.append('请求与诊断日志不可用 · '+type(e).__name__)
                for t in active:
                    t.stale |= time.time()-max(t.last,t.start)>FRESH
            else:
                extra=self.monitor.diagnostics(http,active,traces=trace_data)
                try:
                    preserve_reports(extra['reports'],http)
                except (OSError,ValueError,TypeError,KeyError,AttributeError):
                    warnings.append('对比摘要不可用')
            data=dict(rows=list(map(view,rows)),openTurns=list(map(view,active)),node=node,
                      http=http,traces=trace_data,warning='  ·  '.join(warnings),**extra)
            if not warnings:self.last_ok=time.time()
            data.update(health='partial' if warnings else 'ok',lastOk=self.last_ok,loadingHistory=False)
            self.snapshot=data
            return data
        except Exception as e:
            previous=self.snapshot
            return dict(rows=previous.get('rows',[]),node='',warning='数据读取异常 · '+type(e).__name__,
                        openTurns=[dict(t,stale=True) for t in previous.get('openTurns',[])],
                        traces={k:dict(v,current=None,since=0,phase='采集暂停',why='显示上次采集快照。')
                                for k,v in previous.get('traces',{}).items()},
                        http=previous.get('http',{}),reports=previous.get('reports',{}),
                        alerts=[],health='failed',lastOk=self.last_ok,loadingHistory=False)

def frame(data,previous,scanned):
    # Avoid a full WPF redraw when only the sample clock changes.
    if previous is not None and data==dict(previous,lastOk=data['lastOk']):
        if not scanned:return None
        return ('@'+str(time.time())+'\n').encode('ascii')
    return json.dumps(data,allow_nan=False).encode('ascii')+b'\n'

def initial_selection(focus):
    if FOLLOW.exists():return focus
    try:
        return FOLLOW.with_name('selected-session.txt').read_text(encoding='utf8').strip()
    except (ValueError,OSError):
        return ''

def publish(child,message):
    try:
        child.stdin.write(message)
        child.stdin.flush()
        return True
    except OSError:
        # Windows may report EINVAL as well as EPIPE if the window is closed
        # while a large snapshot is being written. Verify the receiver exited.
        if child.poll() is None:
            try:child.wait(timeout=.5)
            except subprocess.TimeoutExpired:pass
        if child.poll() is None:raise
        return False

def close_pipe(child):
    try:child.stdin.close()
    except OSError:
        if child.poll() is None:raise

class Startup:
    """One background replay, then normal incremental polling resumes on the caller."""
    def __init__(self,collector):
        self.collector=collector
        self.result=None
        self.thread=None
        self.started=time.monotonic()

    def begin(self,selected,node,when):
        preview=self.collector.preview(selected)
        def replay():
            self.result=self.collector.collect(node,when)
        self.thread=threading.Thread(target=replay,name='initial-replay',daemon=True)
        self.thread.start()
        return preview

def run():
    stop=BASE/'STOP'
    linked='--linked' in sys.argv
    if linked and not life.auto():return
    handle=life.acquire(life.MONITOR)
    if not handle:
        if linked:return
        hwnd=user.FindWindowW(None,TITLE)
        if hwnd:
            user.ShowWindow(hwnd,9)
            user.SetForegroundWindow(hwnd)
        return
    if stop.exists():
        if not linked:user.MessageBoxW(0,'请先移走目录中的 STOP 文件。',TITLE,64)
        return
    if not linked:life.PAUSE.unlink(missing_ok=True)
    instance=life.codex()
    if linked and not instance:return
    if instance and life.auto():linked=True
    next_check=0
    missing=0
    budget=life.Budget()
    life.log('monitor ready')
    threading.Thread(target=sample,daemon=True).start()
    collector=Collector()
    boot=Startup(collector)
    child=subprocess.Popen([str(BASE/'PulseUI.exe')],cwd=BASE,stdin=subprocess.PIPE,
                            stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
    prev=None
    next_scan=0
    next_focus=0
    focus='-'
    failures=0
    data=None
    try:
        while child.poll() is None and not stop.exists():
            if time.monotonic()>=next_check:
                next_check=time.monotonic()+4
                if life.auto():
                    if not life.running(life.WATCH) and budget.take(time.time()):
                        if life.ensure_watch():life.log('recover watcher')
                    if linked:
                        current=life.codex()
                        missing=0 if current else missing+1
                        if current:instance=current
                        if missing>=3:
                            life.log('desktop gone, close panel')
                            break
            if time.monotonic()>=next_focus:
                next_focus=time.monotonic()+.7
                match=focused() if FOLLOW.exists() else '-'
                failures=failures+1 if match=='?' else 0
                if failures==0 or failures>=3:focus=match
            scanned=False
            if boot is not None and boot.thread is None:
                n,when=state
                if time.time()-when>10:n=''
                data=boot.begin(initial_selection(focus),n,when)
                scanned=True
                life.log('first snapshot ms '+str(round(1000*(time.monotonic()-boot.started))))
            elif boot is not None and not boot.thread.is_alive():
                boot.thread.join()
                data=boot.result
                life.log('history ready ms '+str(round(1000*(time.monotonic()-boot.started))))
                boot=None
                scanned=True
                next_scan=time.monotonic()+.25
            elif boot is None and time.monotonic()>=next_scan:
                n,when=state
                if time.time()-when>10:n=''
                data=collector.collect(n,when)
                next_scan=time.monotonic()+2
                scanned=True
            if data is not None and (scanned or data.get('focus')!=focus):
                data=dict(data,focus=focus)
                message=frame(data,prev,scanned)
                if message:
                    if not publish(child,message):break
                    prev=data
            time.sleep(.05 if boot else .25)
    finally:
        if child.poll()==0 and not stop.exists() and life.auto():
            life.pause(instance)
            life.log('panel closed by user')
        elif child.poll() is not None:
            life.log('panel exited '+str(child.returncode))
        close_pipe(child)

if __name__=='__main__':
    try:
        run()
    except Exception as e:
        life.log('monitor '+type(e).__name__)
        if '--linked' not in sys.argv:user.MessageBoxW(0,str(e),TITLE,16)
