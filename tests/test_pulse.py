"""Regression suite using only synthetic local sessions. No real logs or UI."""
from dataclasses import replace
import json
from pathlib import Path
import sqlite3
import tempfile
import unittest
from datetime import datetime, timezone
from unittest.mock import patch
from workspace import BUILD as base, pulse as p, tracepulse as tp, load_launcher
ui=load_launcher()

WS='feedback_tags'
STREAM='codex_core::stream_events_utils'
RETRY='codex_core::responses_retry'
REQ='codex_http_client::request'
RESP='codex_http_client::client'
ERR='codex_core::client'
POST='transport="responses_http" method="POST" '
ATTEMPT='model_client.stream_responses_websocket websocket.warmup=false'
BIG='reason="websocket_message_too_large"'
def stamp(ts):
    return datetime.fromtimestamp(ts,timezone.utc).isoformat()
def turn(start=100,last=103,key="turn",sid="alpha",**more):
    return p.Turn(key,start,last=last,sid=sid,name="synthetic",**more)
def req(start=101,end=139,mb=55,status=200,tid="turn"):
    return dict(start=start,end=end,mb=mb,status=status,key=str(start),turn=tid)

class Isolated(unittest.TestCase):
    def setUp(self):
        temp=tempfile.TemporaryDirectory(dir=base)
        self.addCleanup(temp.cleanup)
        self.root=Path(temp.name)
        self.now=180
        for obj,prop,value in [(p,'HOME',self.root),(tp,'HOME',self.root),
                 (p,'REPORTS',self.root/'reports.json'),(p,'ROUTES',self.root/'routes.json'),
                 (tp,'SWITCHES',self.root/'switch.json')]:
            self.enterContext(patch.object(obj,prop,value))
        self.enterContext(patch.object(p.time,'time',side_effect=lambda:self.now))
        self.db=sqlite3.connect(self.root/'logs_2.sqlite')
        self.addCleanup(self.db.close)
        self.db.execute('create table logs(id integer primary key,ts integer,ts_nanos integer,thread_id text,process_uuid text,target text,feedback_log_body text)')
        self.tr=tp.Traces()
        self.t=turn()
        self.m=p.Monitor()
        self.m.contexts={'alpha':(0,[])}
    def event(self,ts,target,body='',sid='alpha',proc='one',tid=''):
        prefix=f'turn.id={tid} ' if tid else ''
        self.db.execute('insert into logs(ts,ts_nanos,thread_id,process_uuid,target,feedback_log_body) values (?,?,?,?,?,?)',
            (int(ts),round((ts%1)*1e9),sid,proc,target,prefix+body))
        self.db.commit()
    def send(self,ts,mb,**kw):
        self.event(ts,REQ,POST+'post_compression_bytes='+str(int(mb*1e6)),**kw)
    def reply(self,ts,status,**kw):
        self.event(ts,RESP,POST+'status='+str(status),**kw)
    def scan(self,active=None,rows=None):
        active=[self.t] if active is None else active
        rows=[] if rows is None else rows
        diag=self.tr.scan(rows,active)
        http=self.tr.http
        return http.get('alpha',{}),diag.get('alpha',{})
    def alerts(self):
        h,d=self.scan()
        return self.m.diagnostics({'alpha':h},[self.t],self.now,{'alpha':d})['alerts']

class Pairing(Isolated):
    def test_late_status_after_retry_does_not_complete_new_request(self):
        self.send(101,1);self.event(105,RETRY)
        self.send(106,80);self.reply(162,200)
        self.assertFalse(self.alerts())
        self.assertFalse(self.scan()[0]['requests'])
        self.reply(165,500)
        self.assertEqual(self.scan()[0]['ambiguous'],2)
        self.send(170,1);self.reply(175,202)
        self.assertEqual([q['status'] for q in self.scan()[0]['requests']],[202])
    def test_explicit_previous_or_other_process_events_do_not_stop_wait(self):
        self.send(101,60,tid='turn')
        for i,k in enumerate([STREAM,RETRY]):
            self.event(105+i,k,tid='older')
            self.event(108+i,k,proc='other',tid='turn')
        self.assertEqual(self.scan()[1]['phase'],'等待 HTTP 响应')
        self.assertEqual(self.alerts()[0]['reason'],'请求偏大')
    def test_disjoint_turn_ids_can_recover_orphan(self):
        self.send(90,80,tid='old')
        self.send(101,2,tid='turn')
        self.reply(110,200,tid='turn')
        self.reply(115,500,tid='old')
        self.assertEqual(self.scan()[1]['current']['mb'],2)
    def test_overlap_must_not_pair_B_to_A(self):
        self.send(101,80);self.send(106,1)
        self.reply(162,200);self.reply(165,500)
        h,d=self.scan()
        self.assertFalse(h.get('requests'))
        self.assertFalse(h.get('pending'))
        self.assertEqual(h['ambiguous'],2)
        self.assertFalse(self.alerts())
        self.assertIsNone(d['current'])
        self.assertEqual(p.compression_report([(166,167)],h['requests'])['before']['count'],0)
        self.send(168,2);self.reply(171,201)
        h,d=self.scan()
        self.assertEqual([(q['mb'],q['status']) for q in h['requests']],[(2,201)])
    def test_overlap_still_open(self):
        self.send(101,80);self.send(105,85)
        self.assertFalse(self.alerts())
        self.reply(136,200)
        self.assertFalse(self.alerts())
        self.assertFalse(self.scan()[0]['pending'])
    def test_independent_process_and_thread(self):
        self.send(101,80);self.send(105,1,proc='two');self.send(108,11,sid='beta')
        self.reply(109,202,sid='beta');self.reply(125,500,proc='two');self.reply(162,200)
        h,_=self.scan([self.t,turn(sid='beta')])
        self.assertCountEqual([(q['status'],q['mb']) for q in h['requests']],[(500,1),(200,80)])
        self.assertEqual(len({q['key'] for q in h['requests']}),2)
        self.assertTrue(all(q['turn']==self.t.key for q in h['requests']))
    def test_parallelprocess_pending_unknown(self):
        self.send(102,60,proc='a');self.send(103,70,proc='b')
        self.assertFalse(self.alerts())
        self.assertIsNone(self.scan()[1]['current'])
    def test_unmatched_response_and_conflicting_ids(self):
        self.reply(100,503);self.send(110,70,tid="turn");self.reply(150,200,tid="different")
        h,_=self.scan()
        self.assertFalse(h.get('requests'))
        self.assertFalse(self.alerts())
    def test_late_log_retracts_pair(self):
        self.send(101,80);self.reply(162,200)
        self.assertEqual(len(self.scan()[0]['requests']),1)
        self.send(105,1);self.reply(163,500)
        self.assertFalse(self.scan()[0]['requests'])
    def test_log_before_session_index(self):
        self.send(101,1);self.reply(102,200)
        self.scan([])
        h,d=self.scan()
        self.assertEqual(d['protocol'],'HTTP')
        self.assertEqual(d['current']['key'],h['requests'][0]['key'])
    def test_log_replaced_same_id(self):
        self.send(101,55);self.reply(135,200)
        self.scan()
        self.db.execute('delete from logs')
        self.event(145,WS,ATTEMPT);self.event(147,STREAM)
        h,d=self.scan()
        self.assertEqual(d['protocol'],'WebSocket')
        self.assertFalse(h.get('requests'))
    def test_out_of_order_switches(self):
        self.event(155,STREAM);self.event(154,WS,ATTEMPT);self.send(135,70)
        self.event(104,STREAM);self.event(102,WS,ATTEMPT)
        h,d=self.scan()
        self.assertEqual((d['protocol'],d['previous'],d['switched']),('WebSocket','HTTP',154))
        self.assertFalse(d['current'])
        self.assertFalse(self.alerts())

class Advice(Isolated):
    def test_http_failure_without_status_releases_pending(self):
        self.send(101,80)
        self.event(121,RESP,POST+'Request failed is_timeout=true')
        h,d=self.scan()
        self.assertIsNone(d['current'])
        self.assertEqual(d['phase'],'HTTP 请求失败')
        self.assertEqual(d['since'],0)
        self.assertFalse(h['pending'])
        self.assertFalse(h['requests'])
        self.assertNotIn('压缩',self.alerts()[0]['reason'])
        self.send(130,1);self.reply(135,200)
        self.assertEqual(self.scan()[1]['current']['mb'],1)
        self.assertFalse(self.alerts())
    def test_failed_status_and_method_spelling(self):
        self.event(101,REQ,'transport="responses_http" method=POST post_compression_bytes=80000000')
        self.event(141,RESP,'transport="responses_http" method=POST Request failed status=Some(503)')
        self.assertEqual(self.alerts()[0]['reason'],'HTTP 503')
        self.event(152,WS,ATTEMPT)
        self.event(154,STREAM)
        self.assertFalse(self.alerts())
    def test_old_failed_attempt_does_not_mask_new(self):
        self.send(101,60,tid='turn')
        self.event(105,RESP,POST+'Request failed',tid='older')
        self.assertEqual(self.scan()[1]['phase'],'等待 HTTP 响应')
    def test_error_classification(self):
        for status in [429,500,502,401,408,503]:
            with self.subTest(status=status):
                a=p.assess(self.t,dict(requests=[req(status=status)]),0,0,180)
                self.assertIsNotNone(a)
                self.assertNotIn('压缩',a['reason']+a['detail'])
                self.assertIn(str(status),a['reason']+a['detail'])
    def test_oversize_with_evidence(self):
        for status in [200,413]:
            with self.subTest(status=status):
                a=p.assess(self.t,dict(requests=[req(status=status)]),0,0,180)
                self.assertEqual(a['level'],2)
    def test_pending_is_risk_only_and_unrelated_activity(self):
        self.send(101,60)
        h,d=self.scan()
        self.assertEqual(d['phase'],'等待 HTTP 响应')
        self.assertEqual(d['since'],101)
        self.assertEqual(self.alerts()[0]['level'],1)
        self.reply(150,500)
        self.assertIn('500',self.scan()[1]['phase'])
        self.assertNotIn('压缩',self.alerts()[0]['reason'])
    def test_retry_ends_stale_wait(self):
        self.send(101,60);self.event(110,RETRY)
        self.assertFalse(self.alerts())
        self.assertIsNone(self.scan()[1]['current'])
    def test_websocket_recovery(self):
        self.event(101,ERR,BIG);self.send(105,70)
        self.assertEqual(self.alerts()[0]['level'],2)
        self.reply(115,200)
        self.event(116,WS,ATTEMPT)
        self.assertEqual(self.scan()[1]['protocol'],'HTTP')
        self.event(118,STREAM)
        self.assertEqual(self.scan()[1]['protocol'],'WebSocket')
        self.assertFalse(self.alerts())
        self.assertFalse(self.scan()[1]['current'])
        self.send(120,55);self.reply(158,200)
        self.assertEqual(self.scan()[1]['protocol'],'HTTP')
        self.assertEqual(self.alerts()[0]['level'],2)
    def test_recovery_without_status_does_not_assume_next_reply(self):
        self.send(101,60);self.event(107,WS,ATTEMPT);self.event(109,STREAM)
        self.assertIsNone(self.scan()[1]['current'])
        self.send(115,70);self.reply(158,200)
        self.assertFalse(self.alerts())
        self.assertFalse(self.scan()[0]['requests'])
    def test_context_after_cut_must_wait_for_new_samples(self):
        self.t.cut=120
        for ts in range(101,108):
            self.event(ts,'codex_core::session::turn',f'auto_compact_scope_tokens={ts} auto_compact_scope_limit=Some(200)')
        self.assertEqual(self.scan()[1]['used'],0)
        self.event(125,'codex_core::session::turn','auto_compact_scope_tokens=99 auto_compact_scope_limit=Some(200)')
        d=self.scan()[1]
        self.assertEqual((d['samples'],d['used'],d['estimate']),(1,99,0))
    def test_warmup_and_wrong_process_stream_do_not_confirm(self):
        self.send(101,55);self.reply(140,200)
        self.event(141,WS,ATTEMPT.replace('false','true'));self.event(142,STREAM)
        self.event(145,WS,ATTEMPT);self.event(146,STREAM,proc='other')
        self.assertEqual(self.scan()[1]['protocol'],'HTTP')
    def test_stale_data(self):
        self.send(101,60);self.now=1100
        h,d=self.scan()
        self.assertFalse(self.alerts())
        self.assertIsNone(d['current'])
        self.assertEqual(d['since'],0)
        self.assertTrue(self.t.stale)
    def test_across_turns_require_current_success(self):
        older=[req(75,94,1,tid='previous'),req(50,72,1,tid='previous')]
        data=dict(requests=older)
        self.assertFalse(p.assess(self.t,data,0,0,180))
        data['requests']=[req(102,118,1)]+older
        self.assertEqual(p.assess(self.t,data,0,0,180)['reason'],'连续慢请求')
        self.assertFalse(p.assess(self.t,data,0,90,180))
        data['requests'][1]['status']=500
        self.assertFalse(p.assess(self.t,data,0,0,180))
    def test_cut_suppresses_old_alerts(self):
        self.event(104,ERR,BIG);self.send(108,60)
        self.m.contexts['alpha']=(0,[(110,120)])
        self.assertFalse(self.alerts())
    def test_completed_no_active_alert(self):
        self.assertFalse(self.m.diagnostics({'alpha':{'large':105}},[],180)['alerts'])

class Rounds(Isolated):
    def test_malformed_end_invalidates_only_this_turn(self):
        path=self.root/'events.jsonl'
        def event(ts,kind,key):
            return json.dumps(dict(timestamp=stamp(ts),type='event_msg',payload=dict(type=kind,turn_id=key)),
                              separators=(',',':')).encode()+b'\n'
        path.write_bytes(event(101,'task_started','old')+event(115,'task_complete','old')[:-5]+b'\n')
        with patch.object(p,'paths',return_value=[(path,('alpha','synthetic'))]):
            _,active,warning=self.m.scan('')
            self.assertTrue(warning)
            self.assertTrue(active[0].stale)
            with path.open('ab') as f:f.write(event(125,'task_started','new'))
            rows,active,warning=self.m.scan('')
            self.assertFalse(warning)
            self.assertFalse(active[0].stale)
            self.assertEqual(rows[0].state,'interrupted')
    def test_completed_turn_has_recent_rate_inputs(self):
        t=turn(start=100,end=600,samples=[(550,55)],out=130)
        self.assertEqual(ui.view(t)['samples'],[(550,55)])
    def test_no_ttft_completed_and_cancelled(self):
        r=p.Reader()
        for i,status in enumerate(['task_complete','turn_aborted']):
            key=str(i)
            r.feed('event_msg',dict(type='task_started',turn_id=key),stamp(100+i*5),180)
            r.feed('event_msg',dict(type=status,turn_id=key),stamp(103+i*5),180)
        self.assertEqual(len(r.rows),2)
        self.assertEqual(ui.view(r.rows['1'])['state'],'aborted')
        self.assertEqual(p.stats(r.rows.values()),(None,None,0))
    def test_compaction_and_split_writes(self):
        path=self.root/'session.jsonl'
        def event(ts,kind,**payload):
            return json.dumps(dict(timestamp=stamp(ts),type=kind,payload=payload),separators=(',',':')).encode()+b'\n'
        first=event(100,'event_msg',type='task_started',turn_id='t')
        end=event(120,'event_msg',type='task_complete',turn_id='t')
        path.write_bytes(first+event(118,'compacted')+end[:-2])
        r=p.Reader();r.update(path,180)
        self.assertEqual(r.live.key,'t')
        with path.open('ab') as f:f.write(end[-2:])
        r.update(path,180)
        self.assertEqual(ui.view(r.rows['t'])['state'],'compacted')
        self.assertEqual(r.cuts,[(100,118)])
    def test_turn_identity_and_no_sample_row(self):
        previous=turn(10,85,key='old',ttft=46.231,end=85)
        compact=turn(86,94,key='cut',end=94)
        self.t.first=3.142
        self.m.scan=lambda *args:([compact,previous],[self.t],'')
        f=ui.Collector(self.m,self.tr).collect('',0)
        self.assertEqual([row['key'] for row in f['rows']],['cut','old'])
        self.assertIsNone(f['rows'][0]['ttft'])
        self.assertEqual(f['openTurns'][0]['first'],3.142)
        self.assertEqual(f['traces']['alpha']['turn'],self.t.key)
        self.assertIsNone(f['openTurns'][0]['ttft'])
        self.assertEqual(p.stats([previous,compact]),(46.231,46.231,1))

class Health(Isolated):
    def test_keep_legacy_only_when_not_disputed(self):
        cuts=[(120,130)]
        old=p.compression_report(cuts,[req(100,119,88),req(131,132,1)])
        p.REPORTS.write_text(json.dumps({'alpha':old}),encoding='utf8')
        data={'alpha':p.compression_report(cuts,[])}
        p.preserve_reports(data)
        self.assertTrue(data['alpha']['legacy'])
        self.assertEqual(data['alpha']['before']['mb'],88)
        fresh={'alpha':p.compression_report(cuts,[])}
        p.preserve_reports(fresh,{'alpha':{'ambiguous':2}})
        self.assertFalse(fresh['alpha']['legacy'])
        self.assertIsNone(fresh['alpha']['before']['mb'])
        self.assertEqual(json.loads(p.REPORTS.read_text())['alpha']['before']['count'],0)
    def test_real_time_cut_and_freshness_with_unchanged_log(self):
        self.send(101,60)
        self.assertIsNotNone(self.scan()[1]['current'])
        self.t.cut=115
        self.assertIsNone(self.scan()[1]['current'])
        self.now=1200
        self.assertEqual(self.scan()[1]['phase'],'状态待确认')
        self.t=turn(start=1180,last=1190,key='new')
        self.send(1185,1)
        self.assertFalse(self.t.stale)
        self.assertFalse(self.alerts())
    def test_wire_frames_and_no_success_yet(self):
        first=dict(health='failed',lastOk=0)
        packet=ui.frame(first,None,True)
        self.assertTrue(packet.endswith(b'\n'))
        self.assertEqual(json.loads(packet),first)
        self.assertEqual(ui.frame(first,first,True),b'@180\n')
        self.assertIsNone(ui.frame(first,first,False))
        newer=dict(health='ok',lastOk=180)
        self.assertFalse(ui.frame(newer,first,True).startswith(b'@'))
    def test_failure_snapshot_and_recovery(self):
        def good(*args):return [],[replace(self.t)],''
        self.m.scan=good
        self.send(101,60)
        c=ui.Collector(self.m,self.tr)
        old=c.collect('node',179)
        self.assertEqual(old['health'],'ok')
        self.assertTrue(old['alerts'])
        def failed(*args):raise OSError('sensitive path not to be printed')
        self.m.scan=failed
        self.now=190
        stale=c.collect('',0)
        self.assertEqual(stale['health'],'failed')
        self.assertNotIn('sensitive',str(stale))
        self.assertEqual(stale['lastOk'],180)
        self.assertFalse(stale['alerts'])
        self.assertTrue(stale['openTurns'][0]['stale'])
        self.assertFalse(old['openTurns'][0]['stale'])
        self.m.scan=good
        self.now=195
        self.reply(185,200)
        recovered=c.collect('',0)
        self.assertEqual(recovered['health'],'ok')
        self.assertEqual(recovered['lastOk'],195)
        self.assertEqual(recovered['traces']['alpha']['current']['end'],185)
    def test_signals_failure_no_false_image_alert(self):
        self.m.scan=lambda *args:([],[self.t],'')
        self.m.contexts['alpha']=(30,[])
        c=ui.Collector(self.m,self.tr)
        with patch.object(self.tr,'scan',side_effect=sqlite3.OperationalError):
            f=c.collect('',0)
        self.assertEqual(f['health'],'partial')
        self.assertFalse(f['alerts'])
        self.assertFalse(f['http'])
        self.assertTrue(f['warning'])

if __name__=='__main__':
    unittest.main(verbosity=2)
