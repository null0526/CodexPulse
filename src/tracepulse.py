"""Read model transport signals once. Only timing, scope and metric fields survive parsing."""
from collections import defaultdict, deque
from contextlib import closing
from dataclasses import dataclass
from statistics import median
import json, re, sqlite3, time
from pulse import HOME, DAY, ROUTES, FRESH, current_http
SWITCHES=ROUTES.with_name('protocol-switches.json')

TARGETS=('feedback_tags','codex_core::stream_events_utils','codex_core::session::turn',
         'codex_core::responses_retry','codex_http_client::request','codex_http_client::client',
         'codex_core::client','codex_core::tools::parallel','codex_api::endpoint::responses_websocket')
TURN=re.compile(r'\bturn[._]id=["\']?([\w-]{1,80})')
WARMUP=re.compile(r'(?:^|[\s{])(?:websocket\.warmup="?true|phase="?warmup)\b')
REASONS={
    'connection_closed':'连接已关闭','no_previous_request':'首次请求',
    'no_previous_response':'无上次响应','no_previous_response_id':'无上次响应标识',
    'restored_history':'恢复历史','input_mismatch':'输入有变化','input_shortened':'输入已缩短',
    'guardian_replay':'重新检查输入','model_changed':'模型有变化','tools_changed':'工具有变化',
}
@dataclass(frozen=True,slots=True)
class Signal:
    ts:float
    id:int
    proc:str
    turn:str
    kind:str
    value:int=0
    limit:int=0
    reason:str=''

def parse(ts,target,s,proc='',row=0):
    source=target
    target=target.rsplit('::',1)[-1]
    def signal(kind,value=0,limit=0,reason=''):
        turns=set(TURN.findall(s))
        tid=next(iter(turns)) if len(turns)==1 else ('?' if turns else '')
        return Signal(ts,row,proc or '',tid,kind,value,limit,reason)
    if target=='responses_websocket' and 'successfully connected to Responses WebSocket' in s:
        return signal('handshake')
    if source=='codex_core::client' and ('non-incremental request' in s or 'codex.websocket.continuation' in s):
        # Never infer incremental mode from a successful connection, cache reuse,
        # or the absence of the negative marker. Keep only known reason labels.
        if WARMUP.search(s):return signal('warmup')
        if 'transport=' in s and not re.search(r'\btransport="?responses_websocket\b',s):return None
        reason=re.search(r'(?:^|\s)reason="?([a-z_]+)\b',s)
        label=REASONS.get(reason[1] if reason else '', '未说明原因')
        if ('non-incremental request' in s and re.search(r'\btransport="?responses_websocket\b',s)
                and re.search(r'\bwebsocket\.warmup="?false\b',s)):
            return signal('full',reason=label)
        if re.search(r'\bcodex\.websocket\.continuation\b',s) and re.search(r'(?:^|\s)phase="?generation\b',s):
            mode=re.search(r'(?:^|\s)mode="?(incremental|full)\b',s)
            if mode:
                return signal(mode[1],reason='复用上次响应' if mode[1]=='incremental' else label)
        return None
    if target=='feedback_tags' and 'model_client.stream_responses_websocket' in s:
        return signal('warmup' if WARMUP.search(s) else 'attempt')
    elif target=='stream_events_utils':
        return signal('stream')
    elif target=='responses_retry':
        return signal('retry')
    elif target=='parallel':
        match=re.search(r'\btotal_duration_ms=(\d+)',s)
        if match:return signal('tool',int(match[1]))
    elif target=='turn':
        found=re.search(r'\bauto_compact_scope_tokens=(\d+).*?auto_compact_scope_limit=Some\((\d+)\)',s)
        if found:return signal('context',int(found[1]),int(found[2]))
    elif 'reason="websocket_message_too_large"' in s:
        return signal('large')
    elif re.search(r'\btransport="?responses_http\b',s) and re.search(r'\bmethod="?POST\b',s):
        if target=='request':
            size=re.search(r'\bpost_compression_bytes=(\d+)',s)
            if size:return signal('send',int(size[1]))
        elif target=='client':
            status=re.search(r'\bstatus=(?:Some\()?"?([1-5]\d{2})\b',s)
            if status:return signal('reply',int(status[1]))
            if 'Request failed' in s:return signal('reply',0)

def pair(events,turns):
    """A turn ID is not a request ID. Drain overlapping intervals without guessing FIFO."""
    opened={}
    draining={}
    paired=[]
    ambiguity=0
    conflict=0
    large=0
    large_turn=''
    # Use turn scopes only where both start and end carry one consistently.
    # A retry/reconnect supersedes the displayed wait but cannot prove the
    # previous HTTP reply will never arrive.
    unsplit={e.proc for e in events if e.kind in ('send','reply') and e.turn in ('','?')}
    def owner(e,end=None):
        # Prefer the ID if present. Infer only for a unique matching time interval.
        hits=[t.key for t in turns if t.start<=e.ts and (not t.end or (end or e.ts)<=t.end)
              and (not e.turn or e.turn==t.key)]
        return hits[0] if len(hits)==1 else ''
    def request(e,end=None):
        return dict(key=f'{e.id}-{int(e.ts*1000000)}',turn=owner(e,end),start=e.ts,mb=e.value/1e6)
    for e in events:
        if e.kind=='large':
            large,large_turn=e.ts,owner(e)
            continue
        if e.kind not in ('send','reply'):continue
        proc=(e.proc,'' if e.proc in unsplit else e.turn)
        if e.kind=='send':
            if proc in draining:
                draining[proc]+=1
                ambiguity+=1
                conflict=e.ts
            elif proc in opened:
                opened.pop(proc)
                draining[proc]=2
                ambiguity+=2
                conflict=e.ts
            else:
                opened[proc]=e
        elif proc in draining:
            conflict=e.ts
            draining[proc]-=1
            if not draining[proc]:del draining[proc]
        elif proc in opened:
            start=opened.pop(proc)
            if (not e.proc or '?' in (start.turn,e.turn)
                or (start.turn and e.turn and start.turn!=e.turn)):
                conflict=e.ts
                ambiguity+=1
                continue
            q=request(start,e.ts)
            if e.turn and not start.turn and e.turn!=q['turn']:
                ambiguity+=1
                conflict=e.ts
                continue
            # A failed attempt without headers has no status latency to report.
            if e.value:paired.append(dict(q,end=e.ts,status=e.value))
        else:
            # An orphan response is a boundary, not evidence that an older request is still pending.
            if not e.turn or e.turn==turns[0].key:conflict=e.ts
    pending=[]
    for e in opened.values():
        if not e.proc or e.turn=='?':
            conflict=max(conflict,e.ts)
            ambiguity+=1
        else:pending.append(request(e))
    return dict(requests=paired[::-1],pending=pending,large=large,largeTurn=large_turn,
                ambiguous=ambiguity,conflict=conflict)

class Transfer:
    """Evidence for one turn since its last compaction, never across attempts."""
    def __init__(self):
        self.marker=None
        self.attempt=None
        self.confirmed=None
        self.count=0
        self.last_full=None
        self.conflict=False

    def clear(self):
        self.marker=self.attempt=self.confirmed=None
        self.conflict=False

    @staticmethod
    def same(a,b):
        return bool(a and b and a.proc and a.proc==b.proc and
                    a.turn!='?' and b.turn!='?' and (not a.turn or not b.turn or a.turn==b.turn))

    def observe(self,e,confirmed_ws):
        if e.kind in ('retry','send','large','handshake'):
            self.clear()
        elif e.kind=='warmup':
            if self.marker or self.attempt:self.clear()
        elif e.kind in ('full','incremental'):
            self.confirmed=None
            if self.marker and self.marker.kind!=e.kind:self.conflict=True
            self.marker=e
        elif e.kind=='attempt':
            # A successful handshake can emit feedback_tags too. The actual
            # generation marker precedes a second feedback record on this build.
            if self.attempt and (not self.marker or self.marker.ts<self.attempt.ts):
                self.clear()
            if self.marker and not self.same(e,self.marker):self.clear()
            self.attempt=e
            self.confirmed=None
        elif e.kind=='stream' and not self.attempt and self.same(e,self.marker):
            self.clear()
        elif e.kind=='stream' and self.attempt and self.same(e,self.attempt):
            if (confirmed_ws and not self.conflict and self.same(e,self.marker)
                    and self.same(self.attempt,self.marker)):
                self.confirmed=self.marker
                if self.confirmed.kind=='full':
                    self.last_full=self.confirmed
                    self.count+=1
            self.marker=self.attempt=None
            self.conflict=False

    def fields(self,protocol):
        visible=self.confirmed if protocol=='WebSocket' else None
        return dict(transfer=visible.kind if visible else 'unknown',
                    transferReason=visible.reason if visible else '缺少发送记录',
                    transferAt=visible.ts if visible else 0,
                    fullCount=self.count,lastFullAt=self.last_full.ts if self.last_full else 0,
                    lastFullReason=self.last_full.reason if self.last_full else '')

class Trace:
    def __init__(self):
        self.protocol=''
        self.sent=self.ws=self.http=self.stream=self.retry=self.tool_end=self.tool_ms=self.switch=0
        self.window=deque(maxlen=10)
        self.limit=self.ctx_ts=0
        self.previous=''
        self.attempt=0
        self.candidate=None
        self.activity=0
        self.proc=''
        self.failed=0
        self.transfer=Transfer()

    def apply(self,e,in_scope=True):
        ts=e.ts
        if (self.proc and e.proc!=self.proc and e.kind in ('stream','retry')
                and not (self.candidate and self.candidate.proc==e.proc)):
            return
        if e.kind not in ('handshake','full','incremental','warmup'):
            self.activity=max(ts,self.activity)
        confirmed_ws=False
        if e.kind in ('handshake','warmup'):
            self.candidate=None
        elif e.kind=='attempt':
            self.attempt=ts
            self.candidate=e
        elif e.kind=='send':
            self.candidate=None
            self.proc=e.proc
            self.http=ts
            self.transport(ts,'HTTP')
        elif e.kind=='stream':
            self.stream=ts
            a=self.candidate
            if (a and a.ts>self.sent and ts>=a.ts and a.proc==e.proc
                    and a.turn!='?' and e.turn!='?' and (not a.turn or not e.turn or a.turn==e.turn)):
                self.ws=a.ts
                self.proc=e.proc
                self.transport(a.ts,'WebSocket')
                self.candidate=None
                confirmed_ws=True
        elif e.kind=='retry':
            self.candidate=None
            self.retry=ts
        elif e.kind=='reply' and not e.value and (not self.proc or self.proc==e.proc):
            self.failed=ts
        elif e.kind=='large':
            self.candidate=None
        elif e.kind=='tool':
            self.tool_end,self.tool_ms=ts,e.value
        elif e.kind=='context':
            used,self.limit=e.value,e.limit
            if self.window and (used<self.window[-1]*.7 or ts-self.ctx_ts>3600):
                self.window.clear()
            self.ctx_ts=ts
            self.window.append(used)
        if in_scope:self.transfer.observe(e,confirmed_ws)

    def transport(self,stamp,mode):
        if self.protocol and mode!=self.protocol:
            self.switch,self.previous=stamp,self.protocol
        self.protocol,self.sent=mode,stamp

    def describe(self,t,h,now):
        live=not t.end
        start=max(t.start,t.cut)
        latest=current_http(t,h,t.cut,now)
        phase={'aborted':'本轮已取消','compacted':'上下文已压缩','interrupted':'轮次未完整结束'}.get(t.state,'本轮已结束')
        why='显示最近一次可识别的请求记录。'
        since=0
        if live:
            last=(latest.get('end') or latest['start']) if latest else 0
            mark=max(start,self.sent,self.attempt,self.stream,self.tool_end,last,h['conflict'],self.failed)
            if t.stale:
                phase,why='状态待确认','缺少近期活动记录，已暂停实时计时。'
            elif self.retry>=mark:
                phase,why,since='连接重试','客户端报告请求重试，尚未见到新的响应事件。',self.retry
            elif self.failed and self.failed>=mark:
                phase,why='HTTP 请求失败','已记录请求失败，没有可用状态码。等待下一次请求。'
            elif t.tool>=mark and t.tool>0:
                phase,why,since='等待工具返回','已记录工具调用，尚未见到对应结果。可能包含子任务或排队。',t.tool
            elif latest and not latest.get('end'):
                phase,why,since='等待 HTTP 响应','已完成本地压缩。上传、网络往返与服务端等待无法单独计时。',latest['start']
            elif self.candidate and self.attempt>max(self.sent,self.stream,start):
                phase,why,since='等待 WebSocket','已记录 WebSocket 请求，尚未观测到后续流事件。',self.attempt
            elif latest and last>=mark:
                status=latest['status']
                if 200<=status<300:
                    phase,why,since='等待响应流',f'已收到 HTTP {status}，尚未观察到后续流事件。',last
                else:
                    phase,why=f'HTTP {status}','请求返回异常状态，暂未看到新的有效请求。'
            elif h['conflict']>=mark or (self.http>=start and not latest and self.stream<self.http and self.sent==self.http):
                phase,why='请求待确认','日志不足以唯一匹配请求和响应，已停止推算等待时间。'
            elif t.tool:
                phase,why,since='等待工具返回','工具调用尚未匹配到结果。',t.tool
            elif self.stream>=start and self.stream>=max(self.tool_end,self.sent):
                phase,why,since='最近流事件','计时从最近的流事件开始。没有新日志并不证明模型卡住。',self.stream
            else:
                phase,why,since='最近活动','没有足够证据定位等待阶段，计时从最后一次活动开始。',max(mark,t.last)
        used=self.window[-1] if self.window else 0
        estimate=0
        if len(self.window)>=6 and used<self.limit:
            steps=[b-a for a,b in zip(self.window,list(self.window)[1:])]
            rate=median(steps)
            if rate>0 and sum(x>0 for x in steps)>=len(steps)*.7:
                estimate=max(1,round((self.limit-used)/rate))
        if not live:activity='done'
        elif t.stale or phase in ('请求待确认','状态待确认'):activity='unknown'
        elif phase=='连接重试':activity='retry'
        elif phase=='等待工具返回':activity='tool'
        elif phase.startswith('HTTP '):activity='check'
        elif phase.startswith('等待'):activity='wait'
        elif since and now-since>30:activity='idle'
        else:activity='work'
        return dict(protocol=self.protocol or '待确认',phase=phase,why=why,since=since,activity=activity,
                    **self.transfer.fields(self.protocol),
                    turn=t.key,current=latest,sent=self.sent,switched=self.switch,previous=self.previous,
                    retry=self.retry,toolMs=self.tool_ms,toolEnd=self.tool_end,
                    used=used,limit=self.limit,estimate=estimate,contextTime=self.ctx_ts,
                    samples=len(self.window))

class Traces:
    def __init__(self):
        self.anchor=None
        self.history={}
        self.cache={}
        self.http={}
        self.saved={}
        self.warning=''
        if SWITCHES.exists():
            try:
                data=json.loads(SWITCHES.read_text('utf8'))
                self.saved={sid:v for sid,v in data.items() if isinstance(v,list) and len(v)==3 and
                             isinstance(v[0],(int,float)) and all(s in ('HTTP','WebSocket') for s in v[1:])}
            except (ValueError,AttributeError,OSError):
                self.warning='协议摘要无法读取'

    def read(self,ids,now):
        # Single SQLite snapshot for HTTP + protocol. Reread bounded history for late arrivals.
        with closing(sqlite3.connect((HOME/'logs_2.sqlite').as_uri()+'?mode=ro',uri=True,timeout=.4)) as c:
            c.execute('BEGIN')
            end=c.execute('SELECT id,ts,ts_nanos FROM logs ORDER BY id DESC LIMIT 1').fetchone()
            prev=self.anchor
            if prev and (not end or end[0]<prev[0] or not c.execute(
                    'SELECT 1 FROM logs WHERE id=? AND ts=? AND ts_nanos=?',prev).fetchone()):
                prev=None
            added=ids-self.history.keys() if prev else ids
            incoming=defaultdict(list)
            if end and ids and (end!=prev or added):
                args=[now-7*DAY,*TARGETS]
                cond='ts>=? AND target IN ('+','.join('?'*len(TARGETS))+') AND thread_id IS NOT NULL'
                if prev:
                    more='id>?'
                    args.append(prev[0])
                    if added:
                        more+=' OR thread_id IN ('+','.join('?'*len(added))+')'
                        args.extend(sorted(added))
                    cond+=' AND ('+more+')'
                # On incremental reads use the rowid range, not the entire timestamp index.
                source='logs NOT INDEXED' if prev and not added else 'logs'
                query='SELECT id,thread_id,ts+ts_nanos/1e9,process_uuid,target,feedback_log_body FROM '+source+' WHERE '+cond
                for i,sid,ts,proc,target,body in c.execute(query,args):
                    if sid in ids:
                        e=parse(ts,target,body or '',proc,i)
                        if e:incoming[sid].append(e)
        history={}
        for sid in ids:
            items=[] if sid in added else self.history[sid]
            if sid in incoming:
                items=sorted(items+incoming[sid],key=lambda e:(e.ts,e.id))
            if items and items[0].ts<now-7*DAY:
                items=[e for e in items if e.ts>=now-7*DAY]
            history[sid]=items
        self.history=history
        self.anchor=end

    def scan(self,rows,active,*,persist=True):
        turns=defaultdict(list)
        for t in active+rows:turns[t.sid].append(t)
        now=time.time()
        self.read(set(turns),now)
        kept={k:v for k,v in self.saved.items() if v[0]>now-7*DAY}
        result={}
        http={}
        cache={}
        for sid,group in turns.items():
            t=group[0]
            events=self.history[sid]
            intervals=tuple((v.key,v.start,v.end,v.cut) for v in group)
            prior=self.cache.get(sid)
            if prior and prior[0] is events and prior[1]==intervals:
                trace,h=prior[2:]
            else:
                trace=Trace()
                for e in events:
                    if e.ts>=t.start and e.turn and e.turn!=t.key:continue
                    if e.kind=='context' and e.ts<t.cut:continue
                    if t.end and e.ts>t.end:continue
                    trace.apply(e,e.ts>=max(t.start,t.cut))
                h=pair(events,group)
                h.update(ws=trace.ws,retry=trace.retry,http=trace.http,stream=trace.stream,
                         activity=trace.activity,failed=trace.failed)
            cache[sid]=(events,intervals,trace,h)
            if h['requests'] or h['pending'] or h['large'] or h['ambiguous'] or h['failed']:
                http[sid]=h
            if not t.end and now-max(t.last,t.start,trace.activity)>FRESH:t.stale=True
            data=trace.describe(t,h,now)
            if trace.switch>0 and trace.switch>kept.get(sid,[0])[0]:
                kept[sid]=[trace.switch,trace.previous,trace.protocol]
            if sid in kept and kept[sid][2]==trace.protocol and kept[sid][0]<=trace.sent:
                data['switched'],data['previous'],_=kept[sid]
            result[sid]=data
        if persist and kept!=self.saved:
            tmp=SWITCHES.with_suffix('.tmp')
            try:
                tmp.write_text(json.dumps(kept),encoding='utf8')
                tmp.replace(SWITCHES)
                self.saved=kept
                self.warning=''
            except OSError:
                self.warning='协议摘要未保存'
        self.http=http
        self.cache=cache
        return result
