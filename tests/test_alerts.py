"""Synthetic large-request samples and real Python -> WPF preview, isolated from user state."""
import tempfile
import time
from pathlib import Path
from unittest.mock import patch
from test_pulse import p,req,turn,ui,base
import subprocess

def main():
    now=time.time()
    cut=now-500
    samples=[req(cut-500-i*400,cut-200-i*400,125,tid='old') for i in range(5)]
    samples+=[req(cut+10+i*20,cut+13+i*20,1.2,tid='later') for i in range(5)]
    samples+=[req(cut-20,cut-5,94,tid='compact'),req(cut+1,cut+2,55,status=500)]
    report=p.compression_report([(cut-50,cut)],samples)
    assert report['before']==dict(count=5,mb=125,seconds=300)
    assert report['after']==dict(count=5,mb=1.2,seconds=3)

    first=turn(now-250,now-1,first=3.142)
    second=turn(now-120,now-1,key='second',sid='beta')
    previous=turn(now-700,now-510,key='old',end=now-510,ttft=46.231,state='completed')
    net={'alpha':dict(large=now-8,requests=[],pending=[
        dict(key="request-1",turn=first.key,start=now-7,mb=125.5)])}
    with tempfile.TemporaryDirectory(dir=base) as d,patch.object(p,'ROUTES',Path(d)/'routes.json'):
        m=p.Monitor()
        m.contexts={'alpha':(0,[]),'beta':(28,[])}
        info=m.diagnostics(net,[second,first],now)
        assert [(a['sid'],a['level']) for a in info['alerts']]==[('alpha',2),('beta',1)]
        assert not m.diagnostics(net,[first],now,traces={'alpha':dict(protocol='WebSocket',sent=now-1)})['alerts']
        data=dict(rows=[ui.view(previous)],openTurns=list(map(ui.view,[first,second])),
                  warning='',node='本机采样',health='ok',lastOk=now,http=net,**info)
        subprocess.run([str(base/'PulseUI.exe'),'--preview','alerts'],cwd=d,input=ui.frame(data,None,True),
                       timeout=10,check=True)
        for name in ('dark-danger','danger','caution','flags'):
            assert (Path(d)/(name+'.png')).stat().st_size>1000
    print('Alert priority, compression windows, recovery and rendered notices passed.')

if __name__=='__main__':main()
