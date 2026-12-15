"""Local Codex Desktop turn measurements. No prompt or response text retained."""
from pathlib import Path
from datetime import datetime
import json, time, io, os, http.client, sqlite3, math, statistics, re
from dataclasses import dataclass, replace, field
from contextlib import closing

HOME = Path.home()/'.codex'
DAY = 86400
FRESH = 15*60
ROUTES = Path(__file__).resolve().parent.parent/'work'/'routes.json'
REPORTS=ROUTES.with_name('comparisons.json')

def preserve_reports(current, http=None):
    """Preserve summaries across log retention, but never reinstate a disputed match."""
    old=json.loads(REPORTS.read_text('utf8')) if REPORTS.exists() else {}
    kept={sid:q for sid,q in old.items() if q['stamp']>=time.time()-7*DAY}
    for sid,q in current.items():
        prev=kept.get(sid)
        net=(http or {}).get(sid,{})
        q['legacy']=False
        if prev and q['stamp']==prev['stamp'] and not net.get('ambiguous'):
            for key in ('before','after'):
                if prev[key]['count']>q[key]['count']:
                    q[key]=prev[key]
                    q['legacy'] |= prev.get('legacy',True)
        kept[sid]=q
    if kept!=old:
        tmp=REPORTS.with_suffix('.tmp')
        tmp.write_text(json.dumps(kept),encoding='utf8')
        tmp.replace(REPORTS)

IMAGE_URL=re.compile(rb'data:image/[\w+.-]+;base64,')
YELLOW_MB, RED_MB, RED_SECONDS = 20,50,30
SLOW_SECONDS=15

def compression_report(cuts,requests):
    """Nearest five successful POSTs on either side of a real compaction."""
    if not cuts:
        return None
    start,end=cuts[-1]
    floor=cuts[-2][1] if len(cuts)>1 else 0
    matched=sorted((q for q in requests if 200<=q['status']<300),key=lambda q:q['start'])
    before=[q for q in matched if q['start']>=floor and q['end']<=start][-5:]
    after=[q for q in matched if q['start']>=end][:5]
    def med(group):
        return dict(count=len(group),mb=statistics.median(q['mb'] for q in group) if group else None,
                    seconds=statistics.median(q['end']-q['start'] for q in group) if group else None)
    return dict(stamp=end,before=med(before),after=med(after))

def current_http(t,net,cut,now):
    """One projection for the compact panel, phase, wait share and notices."""
    if t.end or t.stale:
        return None
    start=max(t.start,cut,now-FRESH)
    barrier=max(net.get(k,0) for k in ('ws','retry','conflict','failed'))
    def eligible(q):
        return (q.get('turn',t.key)==t.key and q['start']>=max(t.start,cut)
                and q['start']>barrier and (q.get('end') or q['start'])>=start)
    pending=[q for q in net.get('pending',[]) if eligible(q)]
    last=next((q for q in net.get('requests',[]) if eligible(q)),None)
    if pending:
        if len(pending)>1:
            return None
        q=pending[0]
        # A later matching response/stream makes an orphaned start uncertain.
        if max(net.get('stream',0),last['end'] if last else 0)>q['start']:
            return None
        return q
    return last

def assess(t,net,images,cut,now):
    """Only make actionable claims about the active turn."""
    if t.end or t.stale:
        return None
    start=max(t.start,cut,now-FRESH)
    current=current_http(t,net,cut,now)
    large=net.get('large',0)
    def alert(level,reason,detail):
        return dict(sid=t.sid,name=t.name,level=level,reason=reason,detail=detail,cut=cut)
    if now-max(t.last,t.start,large,net.get('activity',0),
               (current.get('end') or current['start']) if current else 0)>FRESH:
        return None
    status=current.get('status',0) if current else 0
    failed=net.get('failed',0)
    if failed and failed>=start and failed>max(net.get(k,0) for k in ('http','retry','ws','stream')):
        return alert(1,'HTTP 请求失败','没有状态码  ·  留意重试结果')
    if status and not 200<=status<300:
        if status==413:
            return alert(2,'建议压缩','HTTP 413  ·  请求过大，先保存进度')
        if status==429:
            return alert(1,'HTTP 429','请求受限  ·  留意重试与用量限制')
        return alert(1,'HTTP '+str(status),'服务端错误  ·  留意重试结果' if 500<=status<600
                     else '请求异常  ·  请查看具体错误')
    if (large>=start and large>net.get('ws',0) and net.get('largeTurn',t.key)==t.key and
            not any(q['start']>large and q['mb']<=YELLOW_MB and 200<=q['status']<300
                    for q in net.get('requests',[]))):
        return alert(2,'建议压缩','WebSocket 消息过大  ·  先保存进度')
    if current:
        size=current['mb']
        if status and size>RED_MB and current['end']-current['start']>RED_SECONDS:
            return alert(2,'建议压缩',f"请求 {size:.1f} MB  ·  等待超过 {RED_SECONDS} 秒")
        if size>YELLOW_MB:
            detail='尚无状态码，留意后续' if not status else '留意后续耗时'
            return alert(1,'请求偏大',f"{size:.1f} MB  ·  {detail}")
        # Consecutive successes can span turns, but the newest must belong to this one.
        if status:
            floor=max(cut,now-FRESH,net.get('ws',0),net.get('conflict',0),net.get('retry',0),failed)
            done=[q for q in net.get('requests',[]) if q['start']>=floor]
            if (len(done)>=3 and done[0]==current and
                all(200<=q['status']<300 and q['end']-q['start']>=SLOW_SECONDS and q.get('turn',True)
                    for q in done[:3])):
                if size>=5 and size-done[2]['mb']>=.5:
                    action='先减少大图回传' if images>1 else '先减少大段回传'
                    return alert(1,'连续慢请求',f"请求增至 {size:.1f} MB  ·  {action}")
                return alert(1,'连续慢请求',f"连续 3 次等待 ≥ {SLOW_SECONDS} 秒  ·  检查线路与服务")
    elif (images>YELLOW_MB and max(net.get('conflict',0),net.get('http',0),net.get('retry',0),large)<t.start
          and not any(q['start']>=t.start for q in net.get('pending',[]))):
        return alert(1,'图片较多',f"累计图片约 {images:.1f} MB  ·  可减少大图回传")
    return None

def route():
    # Use only the existing local read endpoint. Never load proxy config or secrets.
    base = r'\\.\pipe'
    names = [x for x in os.listdir(base) if x.startswith('verge-mihomo-production-')]
    if len(names)!=1:
        return ''
    class Pipe:
        def makefile(self,*args,**kw):
            return io.BufferedReader(f)
    with open(base+'\\'+names[0],'r+b',buffering=0) as f:
        f.write(b'GET /connections HTTP/1.1\r\nHost: localhost\r\nConnection: close\r\n\r\n')
        r=http.client.HTTPResponse(Pipe())
        r.begin()
        if r.status!=200:
            return ''
        nodes=set()
        for row in json.loads(r.read(8*1024*1024))['connections'] or []:
            meta=row['metadata']
            if (meta.get('process','').lower()=='codex.exe' and
                meta.get('host') in ('chatgpt.com','api.openai.com') and row.get('chains')):
                nodes.add(row['chains'][0][:100])
        return next(iter(nodes)) if len(nodes)==1 else ('多线路' if nodes else '')

def paths(now):
    with closing(sqlite3.connect((HOME/'state_5.sqlite').as_uri()+'?mode=ro',uri=True,timeout=.4)) as c:
        rows=c.execute("""SELECT rollout_path,id,substr(name,1,90) FROM threads WHERE originator='Codex Desktop'
        AND source='vscode' AND archived=0 AND updated_at>=? ORDER BY updated_at DESC""",(int(now-8*DAY),)).fetchall()
    for path,sid,name in rows:
        p=Path(path)
        if p.name.startswith('rollout-') and p.suffix=='.jsonl' and p.parent.parent.parent.parent.name=='sessions':
            yield p,(sid,' '.join((name or '').split()) or '会话 '+sid[-6:])

@dataclass
class Turn:
    key:str
    start:float
    end:float=0
    model:str=''
    effort:str=''
    ttft:float|None=None
    first:float|None=None
    inp:int=0
    cached:int=0
    out:int=0
    tps:float|None=None
    node:str=''
    final:float=0
    has_user:bool=False
    sid:str=''
    name:str=''
    last:float=0
    tool:float=0
    initial:int=0
    samples:list=field(default_factory=list)
    state:str='running'
    stale:bool=False
    cut:float=0

    @property
    def cache(self):
        return self.cached/self.inp*100 if self.inp else None

class Reader:
    def __init__(self):
        self.offset=0
        self.rows={}
        self.live=None
        self.bad=0
        self.images=0
        self.cuts=[]
        self.calls={}
        self.unreadable=False
        self.file_id=None

    def invalid(self):
        self.bad+=1
        if self.live:self.live.stale=True

    def update(self,path,now,max_read=None):
        info=path.stat()
        if info.st_size<self.offset or self.file_id not in (None,info.st_ino):
            self.__init__()
        self.file_id=info.st_ino
        if info.st_size==self.offset:
            return
        if max_read is not None and info.st_size-self.offset>max_read:
            raise ValueError('preview budget')
        latest=None
        buf=1024*1024 if info.st_size-self.offset>256*1024 else -1
        with path.open('rb',buffering=buf) as f:
            f.seek(self.offset)
            while self.offset<info.st_size:
                line=f.readline(info.st_size-self.offset)
                if not line:break
                if not line.endswith(b'\n'):
                    break
                self.offset+=len(line)
                head=line[:180]
                if not head.startswith(b'{"timestamp":"'):
                    if line.strip():self.invalid()
                    continue
                latest=head[14:head.find(b'"',14)]
                try:
                    when=datetime.fromisoformat(latest.decode('ascii')).timestamp()
                except (ValueError,UnicodeError,OverflowError,OSError):
                    latest=None
                    self.invalid()
                    continue
                if b'"type":"compacted"' in head and latest:
                    end=when
                    # A dedicated /compact turn has no model usage before compaction
                    # except the immediate summary. Don't exclude an entire long auto-compacted turn.
                    start=self.live.start if self.live and not self.live.has_user and self.live.first is None else end
                    self.cuts.append((start,end))
                    if self.live:
                        self.live.cut=end
                        if start<end:self.live.state='compacted'
                    self.images=0
                    continue
                if b'"response_item"' in head and len(line)>1024:
                    for match in IMAGE_URL.finditer(line):
                        stop=line.find(b'"',match.end())
                        if stop>match.end():
                            self.images+=(stop-match.end())*.75/1e6
                if self.live and latest and b'"response_item"' in head and b'_call' in head:
                    match=re.search(rb'"call_id":"([^"]+)"',line[:768])
                    if match:
                        if b'_call_output"' in head:self.calls.pop(match[1],None)
                        elif b'_call"' in head:self.calls[match[1]]=when
                if b'"event_msg"' in head:
                    if not any(t in head for t in (b'"task_started"',b'"task_complete"',b'"turn_aborted"',b'"item_completed"')):
                        continue
                    if b'"item_completed"' in head and not (b'"AgentMessage"' in line[:400] or b'"UserMessage"' in line[:400]):
                        continue
                elif b'"turn_context"' not in head and b'"token_usage_record"' not in head:
                    continue
                try:
                    event=json.loads(line)
                    self.feed(event['type'],event['payload'],event['timestamp'],now)
                except (ValueError,TypeError,KeyError,AttributeError,OverflowError,OSError):
                    latest=None
                    self.invalid()
        if self.live and latest:
            self.live.tool=min(self.calls.values(),default=0)
            self.live.last=when

    def finish(self,t,when,state,now):
        t.end=when
        t.state=state
        if when>=now-7*DAY:
            self.rows[t.key]=t
        self.live=None
        self.calls.clear()

    def feed(self,kind,p,stamp,now):
        typ=p.get('type')
        if typ=='task_started':
            if p.get('root_turn_id') not in (None,p['turn_id']):return
            start=datetime.fromisoformat(stamp).timestamp()
            if self.live:
                if self.live.key==p['turn_id']:return
                self.finish(self.live,start,'interrupted',now)
            self.calls.clear()
            self.live=Turn(p['turn_id'],start,cut=self.cuts[-1][1] if self.cuts else 0)
            return
        t=self.live
        if not t or p.get('turn_id',t.key)!=t.key:
            return
        if kind=='turn_context':
            t.model=p.get('model') or ''
            t.effort=p.get('effort') or ''
        elif typ=='item_completed':
            item=p['item']
            if item['type']=='UserMessage':
                t.has_user=True
            if item['type']=='AgentMessage' and p.get('started_at_ms'):
                if t.first is None:
                    t.first=max(0,p['started_at_ms']/1000-t.start)
                if item.get('phase')=='final_answer' and p.get('completed_at_ms'):
                    t.final=(p['completed_at_ms']-p['started_at_ms'])/1000
        elif kind=='token_usage_record':
            u=p.get('turn_token_usage') or {}
            if not t.initial:t.initial=(p.get('usage') or {}).get('input_tokens',0)
            t.inp=u.get('input_tokens',0)
            t.cached=u.get('cached_input_tokens',0)
            if 'output_tokens' in u:
                total=u['output_tokens']
                if total>=t.out:
                    at=datetime.fromisoformat(stamp).timestamp()
                    t.samples.append((at,total-t.out))
                    while t.samples and t.samples[0][0]<=at-300:
                        t.samples.pop(0)
                    t.out=total
            t.model=p.get('model') or t.model
            if t.final>=1:
                last=p['usage']
                n=last['output_tokens']-last.get('reasoning_output_tokens',0)
                if n>=32:
                    t.tps=n/t.final
                t.final=0
        elif typ=='task_complete':
            ms=p.get('time_to_first_token_ms')
            if isinstance(ms,(int,float)) and math.isfinite(ms) and ms>=0:
                t.ttft=ms/1000
            self.finish(t,datetime.fromisoformat(stamp).timestamp(),
                        'compacted' if t.state=='compacted' else 'completed',now)
        elif typ=='turn_aborted':
            self.finish(t,datetime.fromisoformat(stamp).timestamp(),'aborted',now)

def stats(rows):
    v=sorted(r.ttft for r in rows if r.ttft is not None)
    if not v:
        return (None,None,0)
    return statistics.median(v),v[math.ceil(.9*len(v))-1],sum(x>=10 for x in v)

# A hint locates the latest root turn, never substitutes for a recorded event.
FAST_PER_FILE=8*1024*1024
FAST_TOTAL=24*1024*1024
FAST_TAIL=192*1024

def recent_offsets(ids):
    hints={}
    try:
        uri=(HOME/'thread_history_1.sqlite').as_uri()+'?mode=ro'
        with closing(sqlite3.connect(uri,uri=True,timeout=.05)) as c:
            c.execute('BEGIN')
            for sid in ids:
                row=c.execute("""SELECT turn_id,rollout_byte_offset,status FROM thread_turns
                    WHERE thread_id=? AND (root_turn_id IS NULL OR root_turn_id=turn_id)
                    ORDER BY started_at DESC,rollout_ordinal DESC LIMIT 1""",(sid,)).fetchone()
                if row and type(row[1]) is int and row[1]>=0:hints[sid]=row
    except (sqlite3.Error,OSError):
        pass  # The optional index can be absent, locked or on a different schema.
    return hints

def boundary(line):
    if (not line.endswith(b'\n') or not line.startswith(b'{"timestamp":"')
            or b'"event_msg"' not in line[:180]):return None
    if not any(x in line[:180] for x in (b'"task_started"',b'"task_complete"',b'"turn_aborted"')):return None
    v=json.loads(line)
    payload=v['payload']
    if (v['type']=='event_msg' and payload.get('turn_id')
            and payload.get('root_turn_id') in (None,payload['turn_id'])):
        return payload,v['timestamp']

def latest_turn(path,hint,now,budget):
    """Read a bounded suffix. Never keep this reader for the authoritative pass."""
    size=path.stat().st_size
    tail_size=min(size,FAST_TAIL,budget)
    if not tail_size:return None,0
    offset=max(0,size-tail_size)
    with path.open('rb') as f:
        f.seek(offset)
        tail=f.read(tail_size)
        last=None
        # Even when the database is late, a newer start in the file wins.
        for line in reversed(tail.splitlines(keepends=True)):
            if b'"event_msg"' not in line[:180]:continue
            event=boundary(line)
            if event:
                last=event
                break
        anchor=None
        if hint and hint[1]<size:
            f.seek(max(0,hint[1]-1))
            if hint[1]==0 or f.read(1)==b'\n':
                event=boundary(f.readline(8192))
                if event and event[0]['type']=='task_started' and event[0]['turn_id']==hint[0]:
                    anchor=event
    read_at=hint[1] if anchor else None
    if last and (not anchor or last[0]['turn_id']!=hint[0]):
        read_at=None
    if read_at is None:
        marker=tail.rfind(b'"type":"task_started"')
        while marker>=0:
            pos=tail.rfind(b'\n',0,marker)+1
            end=tail.find(b'\n',marker)
            if (not offset or pos) and end>=0:
                ev=boundary(tail[pos:end+1])
                if ev and ev[0]['type']=='task_started' and (not last or ev[0]['turn_id']==last[0]['turn_id']):
                    read_at=offset+pos
                    break
            marker=tail.rfind(b'"type":"task_started"',0,marker)
    r=Reader()
    cap=min(FAST_PER_FILE,budget-tail_size)
    if read_at is not None and 0<size-read_at<=cap:
        r.offset=read_at
        r.update(path,now,max_read=cap)
        if r.bad:return None,tail_size+size-read_at
        latest=r.live or next(reversed(r.rows.values()),None)
        return latest,tail_size+size-read_at
    if anchor and last and last[0]['turn_id']==anchor[0]['turn_id'] and last[0]['type'] in ('task_complete','turn_aborted'):
        # A very large completed turn can still expose its official TTFT.
        # No estimates for samples omitted between the two boundary records.
        for event,stamp in (anchor,last):r.feed('event_msg',event,stamp,now)
        return r.rows.get(hint[0]),tail_size
    if last and last[0]['type']=='task_complete':
        # A continued rollout can outgrow a stale index. Use the self-contained
        # terminal event only when start and duration agree to rounding precision.
        event,stamp=last
        end=datetime.fromisoformat(stamp).timestamp()
        began=event.get('started_at')
        ms=event.get('duration_ms')
        if (isinstance(began,(int,float)) and isinstance(ms,(int,float)) and ms>=0 and
                abs(end-ms/1000-began)<1.1):
            r.live=Turn(event['turn_id'],end-ms/1000)
            r.feed('event_msg',event,stamp,now)
            return r.rows.get(event['turn_id']),tail_size
    if anchor and hint[2]=='inProgress' and not last:
        # An oversized live turn needs both a real start and a matching recent
        # event. Do not treat a partial suffix as an entire turn for rates.
        for line in reversed(tail.splitlines(keepends=True)):
            if not line.endswith(b'\n') or b'"type":"token_usage_record"' not in line[:180]:continue
            if not line.startswith(b'{"timestamp":"'):continue
            usage=json.loads(line)
            if usage.get('type')!='token_usage_record' or usage['payload'].get('turn_id')!=hint[0]:break
            r.feed('event_msg',anchor[0],anchor[1],now)
            r.live.last=datetime.fromisoformat(usage['timestamp']).timestamp()
            return r.live,tail_size
    return None,tail_size

class Monitor:
    def __init__(self):
        self.files={}
        self.nodes={}
        self.dirty=False
        self.warning=''
        self.contexts={}
        if ROUTES.exists():
            try:
                self.nodes=json.loads(ROUTES.read_text(encoding='utf8'))
            except (OSError,ValueError):
                self.warning='线路记录无法读取'

    def preview(self,selected):
        now=time.time()
        entries=list(paths(now))
        hints=recent_offsets(sid for _,(sid,_) in entries)
        entries.sort(key=lambda x:(x[1][0]!=selected,hints.get(x[1][0],('','',''))[2]!='inProgress'))
        budget=FAST_TOTAL
        rows,active=[],[]
        for path,(sid,name) in entries:
            if budget<=0:break
            try:
                t,used=latest_turn(path,hints.get(sid),now,budget)
                budget-=used
                if t and max(t.end,t.last,t.start)>=now-7*DAY:
                    t.sid,t.name=sid,name
                    if t.key in self.nodes:t.node=self.nodes[t.key][0]
                    (rows if t.end else active).append(t)
            except (OSError,ValueError,KeyError,AttributeError,TypeError,OverflowError):
                # Full replay handles broken, rotated, or unusually large files.
                budget-=FAST_TAIL
        return sorted(rows,key=lambda t:-t.end),sorted(active,key=lambda t:-t.start)

    def scan(self,node,observed=None):
        now=time.time()
        if observed is None:
            observed=now
        errors=0
        found=dict(paths(now))
        for path in found:
            reader=self.files.setdefault(path,Reader())
            try:
                old_bad=reader.bad
                reader.update(path,now)
                reader.unreadable=False
                errors+=max(0,reader.bad-old_bad) or int(bool(reader.live and reader.live.stale))
            except OSError:
                reader.unreadable=True
                errors+=1
        for path in self.files.keys()-found.keys():
            del self.files[path]
        rows={}
        active=[]
        self.contexts={}
        for path,reader in self.files.items():
            sid,name=found[path]
            self.contexts[sid]=(reader.images,reader.cuts)
            rows.update({(sid,k):replace(v,sid=sid,name=name) for k,v in reader.rows.items() if v.end>=now-7*DAY})
            t=reader.live
            if t and now-max(t.last,t.start)<7*DAY:
                active.append(replace(t,sid=sid,name=name,stale=t.stale or reader.unreadable))
        for t in active+list(rows.values()):
            # Require an observation near the start. Never backfill past connections.
            if (node and not t.stale and 0<=observed-t.start<=12 and (not t.end or observed<=t.end)
                    and t.key not in self.nodes):
                self.nodes[t.key]=[node,int(observed)]
                self.dirty=True
            if t.key in self.nodes:
                t.node=self.nodes[t.key][0]
        expired=[k for k,v in self.nodes.items() if v[1]<now-8*DAY]
        for k in expired:
            del self.nodes[k]
            self.dirty=True
        if self.dirty and not self.warning:
            try:
                ROUTES.parent.mkdir(exist_ok=True)
                tmp=ROUTES.with_suffix('.tmp')
                tmp.write_text(json.dumps(self.nodes),encoding='utf8')
                tmp.replace(ROUTES)
                self.dirty=False
            except OSError:
                errors+=1
        return (sorted(rows.values(),key=lambda t:t.end,reverse=True),
                sorted(map(replace,active),key=lambda t:t.start,reverse=True),
                self.warning or (f'{errors} 处读取异常' if errors else ''))

    def diagnostics(self,http,active,now=None,traces=None):
        now=time.time() if now is None else now
        reports={}
        alerts=[]
        for sid,(images,cuts) in self.contexts.items():
            if cuts and cuts[-1][1]>=now-7*DAY:
                reports[sid]=compression_report(cuts,http.get(sid,{}).get('requests',[]))
        for t in active:
            images,cuts=self.contexts[t.sid]
            net=http.get(t.sid,{})
            trace=(traces or {}).get(t.sid,{})
            if trace.get('protocol')=='WebSocket' and not net.get('ws'):
                net=dict(net,ws=trace.get('sent',0))
            alert=assess(t,net,images,cuts[-1][1] if cuts else 0,now)
            if alert: alerts.append(alert)
        return dict(alerts=sorted(alerts,key=lambda x:-x['level']),reports=reports)
