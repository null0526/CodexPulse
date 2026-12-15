from pathlib import Path
import tempfile,sqlite3,json
from workspace import BUILD, load_launcher
l=load_launcher()
with tempfile.TemporaryDirectory(dir=BUILD) as tmp:
    p=Path(tmp).resolve()/'focus.sqlite'
    c=sqlite3.connect(p)
    c.execute('create table settings(key text,value text)')
    assert l.focused(p)=='-'
    def check(data,expected):
        c.execute('delete from settings')
        c.execute("insert into settings values ('desktop-last-route-v1',?)",(json.dumps(data),))
        c.commit()
        assert l.focused(p)==expected
    for i in ('11111111-1111-1111-1111-111111111111','22222222-2222-2222-2222-222222222222'):
        check({'route':'/local/'+i},i)
        check('/local/'+i+'?x=1',i)
    check({'route':'/settings'},'-')
    check({'route':'/remote/'+i},'-')
    check({'route':'/local/not-an-id'},'-')
    c.close()
print('Route switch, draft, remote, non-session and absent settings tests passed.')
