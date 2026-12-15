"""Measured fast path vs complete replay; every database is a local fixture."""
import json, sqlite3, unittest, subprocess, sys
from unittest.mock import patch,Mock
from contextlib import closing
from test_pulse import Isolated,p,stamp,ui

def record(ts,kind='event_msg',**fields):
    return json.dumps(dict(timestamp=stamp(ts),type=kind,payload=fields),separators=(',',':')).encode()+b'\n'
def start(ts=100,tid='a'):
    return record(ts,type='task_started',turn_id=tid)
def stop(ts=130,tid='a',ms=1200):
    return record(ts,type='task_complete',turn_id=tid,time_to_first_token_ms=ms)
def blob(ts=110,n=500000):
    return record(ts,'response_item',type='message',content='z'*n)

class Startup(Isolated):
    def test_closed_real_windows_pipe(self):
        child=subprocess.Popen([sys.executable,'-B','-I','-c','pass'],stdin=subprocess.PIPE,
            stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL,creationflags=subprocess.CREATE_NO_WINDOW)
        self.assertEqual(child.wait(timeout=5),0)
        self.assertFalse(ui.publish(child,b'x'*131072+b'\n'))
        ui.close_pipe(child)
        self.assertTrue(child.stdin.closed)
    def test_closed_window_after_write_does_not_leave_modal_dialog(self):
        child=Mock()
        child.poll.side_effect=[None,0,0]
        child.stdin.flush.side_effect=OSError(22,'Invalid argument')
        child.stdin.close.side_effect=OSError(22,'Invalid argument')
        self.assertFalse(ui.publish(child,b"sample\n"))
        child.wait.assert_called_once()
        ui.close_pipe(child)
    def test_real_writer_error_is_not_hidden(self):
        child=Mock()
        child.poll.return_value=None
        child.wait.side_effect=ui.subprocess.TimeoutExpired('test',.5)
        child.stdin.write.side_effect=OSError(22,'Invalid argument')
        with self.assertRaises(OSError):ui.publish(child,b"sample\n")
    def setUp(self):
        super().setUp()
        self.path=self.root/'rollout-a.jsonl'
        self.index=self.root/'thread_history_1.sqlite'
        self.files=[(self.path,('alpha','a name'))]
        self.enterContext(patch.object(p,'paths',return_value=self.files))
        self.c=ui.Collector(self.m,self.tr)
    def hint(self,offset=0,tid='a',status='inProgress',sid='alpha'):
        with closing(sqlite3.connect(self.index)) as c:
            c.execute('create table if not exists thread_turns(thread_id text,turn_id text,started_at int,rollout_ordinal int,root_turn_id text,status text,rollout_byte_offset int)')
            c.execute('insert into thread_turns values (?,?,100,1,null,?,?)',(sid,tid,status,offset))
            c.commit()
    def early(self):
        data=self.c.preview('alpha')
        self.assertTrue(data['loadingHistory'])
        self.assertFalse(data['alerts'])
        self.assertFalse(data['reports'])
        return data
    def test_missing_index_last_turn_no_ghost(self):
        self.path.write_bytes(start()+stop()+start(140,'b'))
        quick=self.early()
        self.assertEqual(quick['openTurns'][0]['key'],'b')
        self.assertFalse(self.index.exists())
        self.assertFalse(p.REPORTS.exists())
        self.assertFalse(p.ROUTES.exists())
        self.assertFalse(self.m.files)
        final=self.c.collect('',0)
        self.assertFalse(final['loadingHistory'])
        self.assertEqual(final['rows'][0]['ttft'],1.2)
        self.assertEqual(final['openTurns'][0]['key'],'b')
    def test_ignore_invalid_index_offset_and_wrong_key(self):
        self.path.write_bytes(start()+stop()+start(140,'b')+stop(145,'b',None))
        self.hint(17,'not_a_real_id')
        data=self.early()
        self.assertEqual(data['rows'][0]['key'],'b')
        self.assertIsNone(data['rows'][0]['ttft'])
    def test_stale_index_recent_unindexed_turn(self):
        self.path.write_bytes(start()+stop()+start(140,'b')+blob(146,300000))
        self.hint(0,'a','completed')
        data=self.early()
        self.assertNotIn('a',[row['key'] for row in data['rows']+data['openTurns']])
        self.assertEqual(self.c.collect('',0)['openTurns'][0]['key'],'b')
    def test_short_live_turn_same_as_full(self):
        old=start(40,'prior')+stop(70,'prior')
        self.path.write_bytes(old+start()+record(109,'token_usage_record',turn_id='a',
            usage=dict(input_tokens=20),turn_token_usage=dict(input_tokens=20,cached_input_tokens=18,output_tokens=15)))
        self.hint(len(old))
        quick=self.early()['openTurns'][0]
        final=self.c.collect('',0)['openTurns'][0]
        for k in ('key','sid','start','last','ttft','first','cache','output','samples'):
            self.assertEqual(quick[k],final[k],k)
    def test_indexed_large_completed_and_running(self):
        self.path.write_bytes(start()+blob(n=1200000)+stop())
        self.hint(0,'a','completed')
        with patch.object(p,'FAST_PER_FILE',90000):
            quick=self.early()
            self.assertEqual(quick['rows'][0]['ttft'],1.2)
            self.assertIsNone(quick['rows'][0]['output'])
        self.path.write_bytes(start()+blob(n=1200000)+stop()+start(145,'b'))
        self.assertEqual(self.early()['openTurns'][0]['key'],'b')
    def test_no_index_oversized_turn_does_not_hide_complete_history(self):
        self.path.write_bytes(start()+blob(n=1200000)+stop())
        with patch.object(p,'FAST_PER_FILE',80000):
            self.assertFalse(self.early()['openTurns'])
        self.assertEqual(len(self.c.collect('',0)['rows']),1)
    def test_rollout_continues_beyond_invalid_history_pointer(self):
        self.path.write_bytes(start(60,'old')+stop(75,'old')+start(100,'b')+blob(n=1500000)+
             record(140,type='task_complete',turn_id='b',started_at=100,completed_at=140,
                    duration_ms=40000,time_to_first_token_ms=6721))
        self.hint(4,'old','interrupted')
        with patch.object(p,'FAST_PER_FILE',80000):
            q=self.early()['rows'][0]
            self.assertEqual((q['key'],q['ttft'],q['start'],q['end']),('b',6.721,100,140))
            self.assertIsNone(q['cache'])
            self.assertIsNone(q['output'])
    def test_large_active_read_only_known_live_id(self):
        self.path.write_bytes(start()+blob(n=1200000)+record(149,'token_usage_record',turn_id='a',
            usage={'input_tokens':123},turn_token_usage={'output_tokens':130}))
        self.hint()
        with patch.object(p,'FAST_PER_FILE',80000):
            q=self.early()['openTurns'][0]
            self.assertEqual(q['key'],'a')
            self.assertIsNone(q['first'])
            self.assertIsNone(q['output'])
    def test_missing_trace_does_not_revive_old_clock(self):
        self.path.write_bytes(start())
        self.now=1900
        with patch.object(self.tr,'scan',side_effect=sqlite3.OperationalError),patch.object(ui.life,'log'):
            self.assertTrue(self.early()['openTurns'][0]['stale'])
    def test_unavailable_db_recovers_no_writes(self):
        self.index.write_bytes(b'not a sqlite file')
        self.path.write_bytes(start()+stop())
        self.assertEqual(self.early()['rows'][0]['key'],'a')
        self.assertEqual(self.index.read_bytes(),b'not a sqlite file')
        self.assertEqual(self.c.collect('',0)['health'],'ok')
    def test_new_completion_and_partial_append_while_loading(self):
        self.path.write_bytes(start()+stop()[:-4])
        self.assertFalse(self.early()['rows'])
        with self.path.open('ab') as f:f.write(stop()[-4:])
        self.assertEqual(self.c.collect('',0)['rows'][0]['ttft'],1.2)
    def test_late_arriving_file_during_loading(self):
        self.files.append((self.root/'gone',('beta','missing')))
        self.path.write_bytes(start())
        self.assertEqual(self.early()['openTurns'][0]['key'],'a')
        data=self.c.collect('',0)
        self.assertEqual(data['health'],'partial')
        self.assertFalse(data['openTurns'][0]['stale'])
    def test_early_history_is_not_alert_evidence(self):
        self.path.write_bytes(start())
        self.send(108,60)
        quick=self.early()
        self.assertEqual(quick['traces']['alpha']['activity'],'wait')
        final=self.c.collect('',0)
        self.assertEqual(final['alerts'][0]['reason'],'请求偏大')
    def test_focus_can_move_and_two_sessions_are_distinct(self):
        second=self.root/'rollout-b.jsonl'
        self.files.append((second,('beta','same')))
        self.path.write_bytes(start()+stop())
        second.write_bytes(start(124,'b'))
        for choice in ['beta','alpha','-']:
            data=self.c.preview(choice)
            self.assertEqual(data['openTurns'][0]['sid'],'beta')
            self.assertEqual(data['rows'][0]['sid'],'alpha')
    def test_reader_does_not_discard_large_partial_line(self):
        large=blob(n=2400000)
        self.path.write_bytes(start()+large[:-11])
        r=p.Reader();r.update(self.path,180)
        self.assertEqual(r.offset,len(start()))
        with self.path.open('ab') as f:f.write(large[-11:]+stop())
        r.update(self.path,180)
        self.assertEqual(r.rows['a'].ttft,1.2)
        self.assertEqual(r.offset,self.path.stat().st_size)
if __name__=='__main__':unittest.main(verbosity=2)
