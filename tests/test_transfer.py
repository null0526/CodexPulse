"""WebSocket transfer evidence and plain-language activity."""
import unittest
from test_pulse import Isolated,WS,STREAM,RETRY,ERR,ATTEMPT,BIG,turn
import tracepulse as tp
from dataclasses import replace

HANDSHAKE='codex_api::endpoint::responses_websocket'
CONNECTED='successfully connected to Responses WebSocket status=101'
META='transport="responses_websocket" websocket.warmup=false '
FULL=META+'non-incremental request reason="connection_closed"'
DELTA=META+'codex.websocket.continuation mode="incremental" phase="generation" reason="incremental"'

class WebSocket(Isolated):
    def cycle(self,base,marker='',**kwargs):
        if marker:self.event(base,ERR,marker,**kwargs)
        self.event(base+1,WS,ATTEMPT,**kwargs)
        self.event(base+2,STREAM,'Output item',**kwargs)
    def state(self):
        return self.scan()[1]
    def test_actual_handshake_full_then_unknown(self):
        self.event(103,HANDSHAKE,CONNECTED)
        self.event(103.005,WS,ATTEMPT)
        self.event(103.006,ERR,FULL)
        self.event(105,WS,ATTEMPT)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(108,STREAM)
        d=self.state()
        self.assertEqual((d['protocol'],d['transfer'],d['transferReason'],d['fullCount']),
                         ('WebSocket','full','连接已关闭',1))
        self.assertEqual(d['lastFullAt'],103.006)
        self.assertFalse(self.alerts())
        self.cycle(110)
        d=self.state()
        self.assertEqual((d['transfer'],d['transferAt'],d['lastFullReason'],d['fullCount']),
                         ('unknown',0,'连接已关闭',1))
        self.assertFalse(self.alerts())
    def test_confirmed_incremental(self):
        self.cycle(103,DELTA,tid='turn')
        d=self.state()
        self.assertEqual((d['transfer'],d['transferAt'],d['fullCount']),('incremental',103,0))
        self.event(108,WS,ATTEMPT)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(111,STREAM)
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_mode_after_attempt(self):
        self.event(103,WS,ATTEMPT)
        self.event(104,ERR,DELTA)
        self.event(106,STREAM)
        self.assertEqual(self.state()['transfer'],'incremental')
    def test_explicit_full_counter(self):
        self.cycle(111,DELTA.replace('incremental','full').replace('reason="full"','reason="input_mismatch"'))
        d=self.state()
        self.assertEqual((d['transfer'],d['transferReason']),('full','输入有变化'))
    def test_warmup_handshake_cannot_assert_transfer(self):
        self.event(102,HANDSHAKE,CONNECTED)
        self.event(103,WS,ATTEMPT.replace('false','true'))
        self.event(104,ERR,DELTA.replace('false','true'))
        self.event(105,STREAM)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.cycle(116,DELTA.replace('generation','warmup'))
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_wrong_turn_process_and_spoofed_signals(self):
        self.event(100.5,ERR,FULL,tid='not-turn')
        self.cycle(101)
        self.assertEqual(self.state()['fullCount'],0)
        self.event(105,ERR,DELTA,proc='other')
        self.cycle(107)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(112,STREAM,DELTA)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.cycle(116,'transport="responses_websocket" websocket.warmup=false previous_response_id=abc')
        self.assertEqual(self.state()['transfer'],'unknown')
        self.cycle(121,DELTA.replace('mode="incremental"','auth_mode="incremental"'))
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_conflicting_markers(self):
        self.event(103,ERR,DELTA)
        self.cycle(104,FULL)
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_full_reasons_do_not_create_alert(self):
        for i,reason in enumerate(('no_previous_request','restored_history','untrusted_value','input_shortened')):
            self.cycle(103+i*5,FULL.replace('connection_closed',reason))
            d=self.state()
            self.assertEqual(d['transfer'],'full')
            self.assertEqual(d['fullCount'],i+1)
            self.assertNotIn('untrusted_value',str(d))
            self.assertFalse(self.alerts())
    def test_retry_http_and_compaction_reset(self):
        self.cycle(102,FULL)
        self.event(109,RETRY)
        d=self.state()
        self.assertEqual((d['activity'],d['transfer']),('retry','unknown'))
        self.send(110,1);self.reply(117,200)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.cycle(120,DELTA)
        self.assertEqual(self.state()['transfer'],'incremental')
        self.t.cut=125
        self.assertEqual((self.state()['transfer'],self.state()['fullCount']),('unknown',0))
        self.cycle(127,DELTA)
        self.assertEqual(self.state()['transfer'],'incremental')
        self.t=turn(start=132,last=140,key='new')
        self.assertEqual((self.state()['transfer'],self.state()['fullCount']),('unknown',0))
    def test_orphan_marker_barriers(self):
        self.event(103,ERR,FULL);self.event(105,RETRY);self.cycle(109)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(120,ERR,FULL);self.send(121,1);self.reply(122,200);self.cycle(129)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(140,ERR,DELTA);self.event(142,ERR,BIG);self.cycle(145)
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_orphan_stream_cannot_move_marker_to_next_request(self):
        for base,body in ((103,DELTA),(123,FULL)):
            self.event(base,ERR,body)
            self.event(base+1,STREAM)
            self.cycle(base+4)
            self.assertEqual(self.state()['transfer'],'unknown')
    def test_quoted_warmup_or_wrong_origin(self):
        self.event(100.5,ERR,FULL)
        self.event(101,WS,ATTEMPT.replace('false','"true"'))
        self.event(102,STREAM)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(120,'codex_http_client::client',DELTA)
        self.cycle(123)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.cycle(150,DELTA.replace('responses_websocket','responses_http'))
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_first_socket_after_old_command_is_not_a_mode(self):
        self.event(102,ERR,DELTA)
        self.event(104,WS,ATTEMPT.replace('false','true'))
        self.cycle(108)
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_unknown_by_default_never_use_weak_evidence(self):
        self.cycle(103)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(107,ERR,META+'codex.websocket.continuation mode="incremental"')
        self.cycle(108)
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_activation_is_recomputed_while_idle(self):
        self.now=106
        self.cycle(103,DELTA)
        self.assertEqual(self.state()['activity'],'work')
        self.t.tool=106
        self.assertEqual(self.state()['activity'],'tool')
        self.t.tool=0;self.now=250
        self.assertNotEqual(self.state()['activity'],'work')
        self.now=1200
        self.assertEqual(self.state()['activity'],'unknown')
    def test_aborted_done_request_error(self):
        self.send(108,1)
        self.assertEqual(self.state()['activity'],'wait')
        self.reply(129,429)
        self.assertEqual(self.state()['activity'],'check')
        self.t.end=130
        self.t.state='aborted'
        self.assertEqual(self.scan([], [self.t])[1]['activity'],'done')
    def test_late_arrival_no_cross_turn(self):
        self.cycle(106)
        self.assertEqual(self.state()['transfer'],'unknown')
        self.event(105,ERR,FULL)
        self.assertEqual(self.state()['transfer'],'full')
        self.t=turn(start=109,last=109,key='other')
        self.assertEqual(self.state()['transfer'],'unknown')
        self.cycle(112,DELTA,tid='turn')
        self.assertEqual(self.state()['transfer'],'unknown')
    def test_explicit_end_boundary(self):
        self.t=replace(self.t,end=108,state='completed')
        self.cycle(110,FULL)
        d=self.scan([], [self.t])[1]
        self.assertEqual((d['transfer'],d['fullCount']),('unknown',0))

if __name__=='__main__':unittest.main(verbosity=2)
