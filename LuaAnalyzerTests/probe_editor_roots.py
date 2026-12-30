import sys,json,subprocess,pathlib,os,time
P=pathlib.Path
exe,workspace,source=sys.argv[1:4]
def uri(path):
 s=path.as_uri();return 'file:///'+s[8].lower()+'%3A'+s[10:] if s[9:11]==':/' else s
w=P(workspace); f=P(source); text=f.read_text(encoding='utf-8-sig'); td=dict(uri=uri(f)); roots=[(w.parent/i['path']).resolve() for i in json.loads(w.read_bytes())['folders']]; frames=[]
def send(method,params,id=None):
 obj=dict(method=method,params=params,jsonrpc='2.0')
 if id:obj['id']=id
 b=json.dumps(obj).encode();frames.append(b'Content-Length: %d\r\n\r\n'%len(b)+b)
send('initialize',dict(rootUri=uri(roots[0]),clientInfo=dict(name='Visual Studio Code'),capabilities=dict(window=dict(workDoneProgress=True)),workDoneToken=42,workspaceFolders=[dict(uri=uri(r),name=r.name) for r in roots]),1);send('initialized',{});send('textDocument/didOpen',dict(textDocument=dict(**td,text=text,languageId='lua',version=1)))
for i,s in enumerate(sys.argv[4:]):
 line=next(j for j,l in enumerate(text.splitlines()) if s in l);pos=dict(line=line,character=text.splitlines()[line].index(s)+1)
 for k,m in enumerate(['hover','definition']):send('textDocument/'+m,dict(textDocument=td,position=pos),10+i*2+k)
send('shutdown',{},99);send('exit',{});t=time.monotonic();p=subprocess.run([exe],input=b''.join(frames),capture_output=True,timeout=300,env=dict(os.environ,DOTNET_GCHeapHardLimit='180000000'));print('exit',p.returncode,round(time.monotonic()-t,2),p.stderr[:650]);
for b in p.stdout.split(b'Content-Length:')[1:]:
 r=json.loads(b.split(b'\r\n\r\n',1)[1]);
 if 'error' in r or r.get('id') not in (1,None):print(str(r)[:440])
 if r.get('method')=='textDocument/publishDiagnostics':print('diagnostics',str(r['params']['diagnostics'])[:260])
p.check_returncode()
assert b'"error":' not in p.stdout and b'"capabilities"' in p.stdout
