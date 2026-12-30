"""Open an isolated Chrome process through the actual server. No personal profiles."""
import argparse
import http.server
import sys
import threading
from smoke import Client, ROOT
sys.path.insert(0,str(ROOT.parent/'benchmarks'))
from dom_flow import DEMO, exercise


class Page(http.server.BaseHTTPRequestHandler):
    def do_GET(self):
        if self.path=='/catalog':
            body=(ROOT.parent/'benchmarks/catalog.html').read_bytes()
        elif self.path.startswith('/controls?'):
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
    args=parser.parse_args()
    c=Client(args.codex)
    def reject(code,**kwargs):
        state=c.call('desk_dom',reject=True,**kwargs).state
        assert state['code']==code,state
    with http.server.ThreadingHTTPServer(('127.0.0.1',0),Page) as http:
        threading.Thread(target=http.serve_forever,daemon=True).start()
        try:
            c.connect()
            exercise(c,'http://127.0.0.1:%d'%http.server_port,reject)
        finally:
            c.close()
            http.shutdown()
