import subprocess,json,sys,tempfile,time,pathlib
P=pathlib.Path
exe=P(__file__).resolve().parents[1]/'LuaAnalyzer/bin/Delivery/win-x64/LuaAnalyzer.exe'
def uri(path):
 s=path.as_uri()
 return 'file:///'+s[8].lower()+'%3A'+s[10:] if s[9:11]==':/' else s
with tempfile.TemporaryDirectory() as d:
 roots=[P(d)]; (roots[0]/'boot.lua').write_text('Boot = 1')
 if len(sys.argv)>1:
  w=P(sys.argv[1]);roots=[(w.parent/x['path']).resolve() for x in json.loads(w.read_bytes())['folders']]
 for mode in (['create'] if len(sys.argv)>1 else ['create','supplied','reject']):
  p=subprocess.Popen([exe],stdin=subprocess.PIPE,stdout=subprocess.PIPE); start=time.monotonic();events=[]
  def send(**msg):
   b=json.dumps(dict(jsonrpc='2.0',**msg)).encode();p.stdin.write(b'Content-Length: %d\r\n\r\n'%len(b)+b);p.stdin.flush()
  args=dict(clientInfo=dict(name='Visual Studio Code'),capabilities=dict(window=dict(workDoneProgress=True)),workspaceFolders=[dict(uri=uri(r),name=r.name) for r in roots]);ready=False
  if mode=='supplied':args['workDoneToken']=42
  send(id=1,method='initialize',params=args)
  try:
   while True:
    line=p.stdout.readline();assert line,line
    size=int(line.split(b':')[1]);assert p.stdout.readline()==b'\r\n';r=json.loads(p.stdout.read(size));method=r.get('method');i=r.get('id');assert 'error' not in r,r
    if i==1:send(method='initialized',params={})
    if method=='window/workDoneProgress/create':
     if mode=='reject':send(id=i,error=dict(code=-32603,message='unsupported'))
     else:send(id=i,result=None)
     if not ready:send(method='textDocument/documentSymbol',id=3,params=dict(textDocument=dict(uri=uri(roots[0]/'boot.lua'))));ready=True
    if method=='$/progress':
     v=r['params']['value'];events.append(v);n=v.get('percentage');
     if len(events)==1 or n in [10,48,97,100,None]:print(mode,round(time.monotonic()-start,2),v,flush=True)
    if i==3:send(method='shutdown',id=99,params={})
    if i==99:send(method='exit',params={});break
   assert p.wait(timeout=10)==0
   if mode=='reject':assert not events
   else:
    values=[v['percentage'] for v in events[:-1]];assert values==sorted(values) and values[0]==0 and values[-1]==100 and events[-1]['kind']=='end' and events[0]['kind']=='begin'
   print(mode,'PASS',len(events))
  finally:
   if p.poll() is None:p.kill();p.wait()
