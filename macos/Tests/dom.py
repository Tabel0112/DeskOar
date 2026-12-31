"""Open an isolated Chrome process through the actual server. No personal profiles."""
import argparse
import tempfile
import os
import http.server
import sys
import threading
from smoke import Client, ROOT
sys.path.insert(0,str(ROOT.parent/'benchmarks'))
from dom_flow import DEMO, exercise
from workflow import PAGES, advanced, benchmark


class Page(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        path=self.path.split('?',1)[0]
        if path in PAGES:
            self.send_response(200)
            self.send_header('Content-Type','text/html;charset=utf-8')
            self.end_headers()
            self.wfile.write(('<!doctype html><meta charset=utf-8>'+PAGES[path]).encode())
            return
        if self.path=='/catalog':
            body=(ROOT.parent/'benchmarks/catalog.html').read_bytes()
        elif path in ('/controls','/history'):
            body=DEMO.encode()
        else:
            return self.send_error(404)
        self.send_response(200)
        self.send_header('Content-Type','text/html;charset=utf-8')
        self.end_headers()
        self.wfile.write(body)

    def log_message(self,*args):
        pass


if __name__=='__main__':
    parser=argparse.ArgumentParser()
    parser.add_argument('--codex',action='store_true')
    parser.add_argument('--only',choices=['benchmark','advanced','existing'])
    args=parser.parse_args()
    # The persistent-profile test must not reach the user's DeskOar profile.
    home=tempfile.TemporaryDirectory(dir=ROOT/'bin')
    os.environ['CFFIXED_USER_HOME']=os.path.realpath(home.name)
    c=Client(args.codex)
    def reject(code,**kwargs):
        state=c.call('desk_dom',reject=True,**kwargs).state
        assert state['code']==code,state
    with http.server.ThreadingHTTPServer(('127.0.0.1',0),Page) as http:
        threading.Thread(target=http.serve_forever,daemon=True).start()
        try:
            c.connect()
            origin='http://127.0.0.1:%d'%http.server_port
            if args.only in (None,'advanced'):
                advanced(c,origin,reject,persistent=not args.codex)
                state=c.call('desk_route',task='search',url=origin+'/directory',query='missing',reject=True).state
                assert state['code']=='ACTION_UNAVAILABLE' and state['opened'] and state['outcome']=='partial'
                assert c.call('desk_dom',op='tabs')['tabs'][0]['tab']==state['tab']
                c.call('desk_dom',op='close')
            if args.only in (None,'benchmark'): benchmark(c,origin)
            if args.only in (None,'existing'): exercise(c,origin,reject,sample=False)
        finally:
            c.close()
            http.shutdown()
            home.cleanup()
