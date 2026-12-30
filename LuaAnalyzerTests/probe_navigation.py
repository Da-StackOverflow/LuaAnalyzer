import pathlib,json,sys,time,subprocess
P=pathlib.Path
exe,w,f=sys.argv[1:4]; w=P(w); f=P(f);text=f.read_text(encoding='utf-8-sig');roots=[(w.parent/x['path']).resolve() for x in json.loads(w.read_bytes())['folders']]
def uri(path):
 s=path.as_uri();return 'file:///'+s[8].lower()+'%3A'+s[10:] if s[9:11]==':/' else s
p=subprocess.Popen([exe],stdin=subprocess.PIPE,stdout=subprocess.PIPE);start=time.monotonic();td=dict(uri=uri(f));begins=0
def send(**msg):
 b=json.dumps(dict(jsonrpc='2.0',**msg)).encode();p.stdin.write(b'Content-Length: %d\r\n\r\n'%len(b)+b);p.stdin.flush()
def wait(id):
 global begins
 while True:
  h=p.stdout.readline();assert h;size=int(h.split(b':')[1]);p.stdout.readline();r=json.loads(p.stdout.read(size));assert 'error' not in r,r
  if r.get('method')=='$/progress' and r['params']['value'].get('percentage') in (46,48,97,100): print(round(time.monotonic()-start,2),r['params']['value'].get('message'),flush=True)
  if r.get('id')==id:return r['result']
  if r.get('method')=='workspace/configuration':send(id=r['id'],result=[{} if x['section']=='emmylua' else {'encoding':'utf8','exclude':{'**/.git':True}} for x in r['params']['items']])
  elif 'method' in r and 'id' in r:send(id=r['id'],result=None)
  elif r.get('method')=='$/progress' and r['params']['value']['kind'] in ('begin','end'):
   print(round(time.monotonic()-start,2),r['params']['value']['kind'],flush=True);begins+=int(r['params']['value']['kind']=='begin')
try:
 send(id=1,method='initialize',params=dict(clientInfo=dict(name='Visual Studio Code'),capabilities=dict(window=dict(workDoneProgress=True),workspace=dict(configuration=True),textDocument=dict(definition=dict(linkSupport=True))),workspaceFolders=[dict(uri=uri(x),name=x.name) for x in roots]));wait(1);send(method='initialized',params={});send(method='textDocument/didOpen',params=dict(textDocument=dict(**td,text=text,languageId='lua',version=1)))
 for i,name in enumerate(x for x in sys.argv[4:] if x!='--lifecycle'):
  line=next(j for j,l in enumerate(text.splitlines()) if name in l);pos=dict(line=line,character=text.splitlines()[line].index(name)+1)
  for k,m in enumerate(['hover','definition']):
   t=time.monotonic();n=i*2+10+k;send(id=n,method='textDocument/'+m,params=dict(textDocument=td,position=pos));v=wait(n);print(name,m,round(time.monotonic()-t,3),str(v)[:210],flush=True)
 if '--lifecycle' in sys.argv[4:]:
  send(method='textDocument/didSave',params=dict(textDocument=td))
  send(method='textDocument/didClose',params=dict(textDocument=td))
  for _ in range(3):send(method='workspace/didChangeWatchedFiles',params=dict(changes=[dict(**td,type=2)]))
  send(method='textDocument/didOpen',params=dict(textDocument=dict(**td,text=text,languageId='lua',version=2)))
  t=time.monotonic();send(id=98,method='textDocument/definition',params=dict(textDocument=td,position=pos));result=wait(98);assert result==v and result,result;print('reopen + repeated events',round(time.monotonic()-t,3),'loads',begins)
 send(id=99,method='shutdown',params={});wait(99);send(method='exit',params={});assert p.wait(timeout=10)==0 and begins==1
finally:
 if p.poll() is None:p.kill();p.wait()
