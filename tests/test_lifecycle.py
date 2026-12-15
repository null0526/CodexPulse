from workspace import BUILD, lifecycle as l
from tracepulse import Trace, parse
from pulse import Turn
from unittest.mock import patch
from pathlib import Path
import tempfile
b=l.Budget()
for j in range(3):
    for i in range(4):assert b.take(610*j+i)
    assert not b.take(610*j+5)
assert not b.take(4000)
assert b.take(86500)
with tempfile.TemporaryDirectory(dir=BUILD) as d:
    paused=Path(d)/'paused'
    seen=[]
    def fake(*args):
        seen.append(str(args[0].name))
        if len(seen)==2:paused.write_text('app1')
    sequence=iter(['','app1','app1','app1','','app2'])
    with patch.object(l,'auto',side_effect=[True]*6+[False]),patch.object(l,'acquire',return_value=1),patch.object(l,'PAUSE',paused),patch.object(l,'codex',side_effect=sequence),patch.object(l,'running',return_value=False),patch.object(l,'spawn',side_effect=fake),patch.object(l.time,'sleep'),patch.object(l,'log'):
        l.watch()
        assert seen==['CodexPulse.pyw']*3,seen
t=Trace()
item=Turn('key',1)
def check(state,net=None):
    x=t.describe(item,{'conflict':0,**(net or {})},100)
    assert x['phase']==state,x
def event(ts,target,body):
    t.apply(parse(ts,target,body,'p',ts))
event(2,'feedback_tags','model_client.stream_responses_websocket websocket.warmup=false')
check('等待 WebSocket')
event(3,'stream_events_utils','')
assert t.protocol=='WebSocket'
event(4,'request','transport="responses_http" method="POST" post_compression_bytes=100')
assert t.protocol=='HTTP' and t.previous=='WebSocket'
check('等待 HTTP 响应',dict(pending=[dict(start=4,turn='key')]))
check('等待响应流',dict(requests=[dict(start=4,end=5,status=200,turn='key')]))
event(6,'responses_retry','')
check('连接重试')
event(7,'feedback_tags','model_client.stream_responses_websocket')
assert t.protocol=='HTTP'
event(8,'stream_events_utils','')
assert t.protocol=='WebSocket' and t.previous=='HTTP'
item.tool=9
check('等待工具返回')
for i in range(6):
    event(15+i,'turn',f'auto_compact_scope_tokens={100+i*10} auto_compact_scope_limit=Some(200)')
assert t.describe(item,{'conflict':0},22)['estimate']==5
print('lifecycle + protocol checks passed')
