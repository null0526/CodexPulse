"""Current-user Codex Desktop companion lifecycle. Does not start or stop Codex."""
import ctypes as C
from ctypes import wintypes as W
import os, re, sys, subprocess, json, time, winreg
from pathlib import Path
from collections import deque

BASE=Path(__file__).resolve().parent
DATA=BASE.parent/'work'
HERE=BASE/'lifecycle.py'
STOP=BASE/'STOP'
PAUSE=DATA/'pulse-paused.txt'
LOG=DATA/'lifecycle.log'
REG=r'Software\Microsoft\Windows\CurrentVersion\Run'
KEY='CodexPulse'
WATCH=r'Local\CodexPulseWatch'
MONITOR=r'Local\CodexPulse'
PY=Path(sys.executable).with_name('pythonw.exe')
COMMAND=subprocess.list2cmdline([str(PY),'-E','-s','-B',str(HERE),'--watch'])
K=C.WinDLL('kernel32',use_last_error=True)
for fn in ['OpenProcess','CreateToolhelp32Snapshot','OpenMutexW','CreateMutexW']:
    getattr(K,fn).restype=W.HANDLE
K.CloseHandle.argtypes=[W.HANDLE]
K.Process32NextW.argtypes=[W.HANDLE,C.c_void_p]
K.Process32FirstW.argtypes=[W.HANDLE,C.c_void_p]
K.QueryFullProcessImageNameW.argtypes=[W.HANDLE,W.DWORD,W.LPWSTR,C.POINTER(W.DWORD)]
K.GetProcessTimes.argtypes=[W.HANDLE]+[C.c_void_p]*4

class Process(C.Structure):
    _fields_=[('size',W.DWORD),('usage',W.DWORD),('pid',W.DWORD),('heap',C.c_size_t),
              ('mod',W.DWORD),('threads',W.DWORD),('ppid',W.DWORD),('priority',W.LONG),
              ('flags',W.DWORD),('name',W.WCHAR*260)]

def session(pid):
    n=W.DWORD()
    return n.value if K.ProcessIdToSessionId(pid,C.byref(n)) else -1

def codex():
    snap=K.CreateToolhelp32Snapshot(2,0)
    if snap==C.c_void_p(-1).value: raise C.WinError(C.get_last_error())
    p=Process();p.size=C.sizeof(p)
    hits=[]
    try:
        ok=K.Process32FirstW(snap,C.byref(p))
        while ok:
            if p.name.lower() in ('chatgpt.exe','codex.exe') and session(p.pid)==session(os.getpid()):
                handle=K.OpenProcess(0x1000,False,p.pid)
                if handle:
                    try:
                        path=C.create_unicode_buffer(4096);size=W.DWORD(4096)
                        if K.QueryFullProcessImageNameW(handle,0,path,C.byref(size)) and re.search(
                          r'\\WindowsApps\\OpenAI\.Codex_[^\\]+__2p2nqsd0c76g0\\app\\(?:ChatGPT|Codex)\.exe$',path.value,re.I):
                            times=(C.c_uint64*4)()
                            if K.GetProcessTimes(handle,*[C.byref(times,i*8) for i in range(4)]):
                                hits.append((times[0],p.pid))
                    finally: K.CloseHandle(handle)
            ok=K.Process32NextW(snap,C.byref(p))
    finally: K.CloseHandle(snap)
    return '%s-%s'%min(hits) if hits else ''

def running(name):
    h=K.OpenMutexW(0x100000,False,name)
    if h: K.CloseHandle(h)
    return bool(h)

def acquire(name):
    h=K.CreateMutexW(None,False,name)
    if not h: raise C.WinError(C.get_last_error())
    if C.get_last_error()==183:
        K.CloseHandle(h)
        return None
    return h

def log(event):
    try:
        DATA.mkdir(exist_ok=True)
        if LOG.exists() and LOG.stat().st_size>64000:
            LOG.replace(LOG.with_suffix('.prev'))
        with LOG.open('a',encoding='utf8') as f:
            f.write(time.strftime('%Y-%m-%d %H:%M:%S ')+event+'\n')
    except OSError: pass

def registered():
    try:
        with winreg.OpenKey(winreg.HKEY_CURRENT_USER,REG) as k:
            return winreg.QueryValueEx(k,KEY)[0]
    except FileNotFoundError: return None

def auto():
    return not STOP.exists() and registered()==COMMAND

def set_auto(enable):
    if registered() not in (None,COMMAND):
        raise RuntimeError('存在同名的其他启动项，已保留原设置。')
    if enable and (len(COMMAND)>259 or STOP.exists()):
        raise RuntimeError('请检查路径长度及 STOP 文件。')
    with winreg.OpenKey(winreg.HKEY_CURRENT_USER,REG,0,winreg.KEY_SET_VALUE) as k:
        if enable: winreg.SetValueEx(k,KEY,0,winreg.REG_SZ,COMMAND)
        elif registered()==COMMAND: winreg.DeleteValue(k,KEY)
    if enable:
        PAUSE.unlink(missing_ok=True)
        ensure_watch()
    log('login enabled' if enable else 'login disabled')

def spawn(script,*args):
    return subprocess.Popen([str(PY),'-E','-s','-B',str(script),*args],cwd=BASE,
        stdin=subprocess.DEVNULL,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,
        creationflags=subprocess.CREATE_NO_WINDOW)

def ensure_watch():
    if auto() and not running(WATCH):
        spawn(HERE,'--watch')
        return True
    return False

def pause(instance):
    if instance:
        DATA.mkdir(exist_ok=True)
        PAUSE.write_text(instance,encoding='ascii')

class Budget:
    def __init__(self):
        self.launches=deque()
    def allow(self,now):
        while self.launches and self.launches[0]<=now-86400:self.launches.popleft()
        return len(self.launches)<12 and sum(t>now-600 for t in self.launches)<4
    def take(self,now):
        if not self.allow(now):return False
        self.launches.append(now)
        return True

def watch():
    lock=acquire(WATCH)
    if not lock:return
    log('watch ready')
    last='';seen=False
    limit=Budget()
    failures=0
    while auto():
        try:
            instance=codex()
            if instance!=last:
                last=instance;seen=False
                log('desktop started' if last else 'desktop exited')
            if instance and not running(MONITOR):
                paused=PAUSE.read_text('ascii').strip() if PAUSE.exists() else ''
                if instance!=paused and (not seen or limit.take(time.time())):
                    log('recover monitor' if seen else 'start monitor')
                    seen=True
                    spawn(BASE/'CodexPulse.pyw','--linked')
            elif instance:seen=True
            failures=0
        except OSError as e:
            failures+=1
            log('watch '+type(e).__name__)
            if failures>=8: break
        time.sleep(4)
    log('watch off')

if __name__=='__main__':
    if '--watch' in sys.argv: watch()
    elif '--enable' in sys.argv or '--disable' in sys.argv:
        try:
            yes='--enable' in sys.argv
            set_auto(yes)
            msg='已开启当前用户的 Codex 联动。' if yes else '已移除登录启动项，联动看护将退出。仍可单独打开 Pulse。'
            if '--quiet' not in sys.argv:C.windll.user32.MessageBoxW(0,msg,'Codex Pulse',64)
        except Exception as ex:
            if '--quiet' in sys.argv:raise
            C.windll.user32.MessageBoxW(0,str(ex),'Codex Pulse',16)
