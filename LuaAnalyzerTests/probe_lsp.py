import pathlib,tempfile,json,subprocess,concurrent.futures,sys,collections
base=pathlib.Path(__file__).parent
rows=json.loads((base/'LspSequences.json').read_bytes());dll=base.parent/'LuaAnalyzer/bin/Release/net11.0/LuaAnalyzer.dll'
def probe(i):
 row=rows[i];responses={};buf=bytearray();checks={}
 def send(method,p,id=None):
  q=dict(jsonrpc='2.0',method=method,params=p)
  if id!=None:q['id']=id
  b=json.dumps(q).encode();buf.extend(b'Content-Length: %d\r\n\r\n'%len(b)+b)
 with tempfile.TemporaryDirectory() as tmp:
  root=pathlib.Path(tmp).as_uri();send('initialize',dict(rootUri=root,clientInfo=dict(name='Visual Studio Code'),capabilities=dict(textDocument=dict(completion=dict(completionItem=dict(snippetSupport=True,labelDetailsSupport=True))))),1);send('initialized',{})
  if row.get('settings'):send('workspace/didChangeConfiguration',dict(settings=row['settings']))
  opened=set()
  for j,a in enumerate(row['actions'],2):
   if a.get('reset'):
    for previous in opened:send('textDocument/didClose',dict(textDocument=dict(uri=previous)))
    opened.clear()
   opened.add(root+'/'+a['file'])
   uri=root+'/'+a['file'];td=dict(uri=uri);src=a['src'];prefix=src.partition('<??>')[0];text=src.replace('<??>','');pos=dict(line=prefix.count('\n'),character=len(prefix.split('\n')[-1].encode('utf-16-le'))//2)
   send('textDocument/didOpen',dict(textDocument=dict(td,languageId='lua',version=j,text=text)))
   if a['op']=='open':continue
   p=dict(textDocument=td,position=pos,context=dict(includeDeclaration=a.get('include',True),triggerKind=a.get('trigger',1)),newName=a.get('name'),range=dict(start=dict(line=0,character=0),end=dict(line=text.count('\n'),character=len(text.split('\n')[-1]))))
   send('textDocument/'+{'resolve':'completion','codeAction':'diagnostic','completionCheck':'completion','hoverCheck':'hover','referenceCheck':'references'}.get(a['op'],a['op']),p,j);checks[j]=a
  def run():
   size=len(buf);send('shutdown',None,1000);send('exit',None)
   r=subprocess.run(['dotnet',str(dll),'--lsp','--load-stdlib',str(row['std']).lower()],input=buf,capture_output=True,timeout=60);out=r.stdout;del buf[size:];r.check_returncode()
   while out:
    h,out=out.split(b'\r\n\r\n',1);n=int(h.split(b':')[1].splitlines()[0]);msg=json.loads(out[:n]);out=out[n:];responses[msg.get('id')]=msg.get('result',msg.get('error'))
   return r
  r=run()
  for j,a in checks.items():
   if a['op'] not in ('resolve','codeAction'):continue
   items=responses[j]['items']
   if a['op']=='resolve':
    if not items:responses[j]={};continue
    send('completionItem/resolve',items[0],j+500)
   else:send('textDocument/codeAction',dict(p,context=dict(diagnostics=items)),j+500)
   r=run();responses[j]=responses[j+500]
  for j in checks:
   if j not in responses or isinstance(responses[j],dict) and 'code' in responses[j]:raise RuntimeError((i,j,responses.get(j),r.stderr))
  return [(i,j,a,responses[j]) for j,a in checks.items()]
def check(a,v):
 op=a['op'];e=a['expected'];x=v
 if op=='completionCheck':
  x=[t for t in v['items'] if t['label']==e['label']]
  if e['absent']:return not x,x
  if e['details']:return sorted(t['labelDetails']['detail'] for t in x)==e['details'],x
  if 'edit' in e:return bool(x) and x[0]['kind']==15 and (x[0].get('textEdit') or {}).get('newText',x[0].get('insertText'))==e['edit'],x
  return bool(x) and x[0]['kind']==3,x
 if op=='hoverCheck':
  x=((v or {}).get('contents') or {}).get('value');return x!=None and all((s in x)==b for s,b in e),x
 if op=='referenceCheck':
  x=sorted(t['range']['start']['line'] for t in v or []);return (set(e)<=set(x) if a['include'] else e==x),x
 if op=='semanticTokens/full':
  l=c=0;tokens=[]
  for dl,dc,n,t,m in zip(*[iter(v['data'])]*5):
   l+=dl;c=(0 if dl else c)+dc;tokens.append([l,c,n,'Namespace Class Enum Interface Type Parameter Variable Property Function Keyword Comment String Number Operator Macro Method'.split()[t],m])
  return bool(tokens) and all((q[:-1] in tokens)==q[-1] for q in e),tokens[:40]
 if op=='hover':x=((v or {}).get('contents') or {}).get('value')
 if op=='inlayHint' and isinstance(v,list):
  x=[]
  for t in v:
   parts=t['label'];label=parts if isinstance(parts,str) else ''.join(b['value'] for b in parts);uri=None if isinstance(parts,str) else (parts[0].get('location') or {}).get('uri');name=uri.split('/')[-1] if uri else None
   x.append([label,t['position']['line'],t['position']['character'],'' if name and name.startswith('virtual_') else name])
 if op=='resolve':x=[v.get('detail'),(v.get('documentation') or {}).get('value')]
 if op=='codeAction':x=[t['title'] for t in v]
 if op=='completion':
  kinds='NONE TEXT METHOD FUNCTION CONSTRUCTOR FIELD VARIABLE CLASS INTERFACE MODULE PROPERTY UNIT VALUE ENUM KEYWORD SNIPPET COLOR FILE REFERENCE FOLDER ENUM_MEMBER CONSTANT STRUCT EVENT OPERATOR TYPE_PARAMETER'.split();x=sorted([[t['label'],kinds[t.get('kind') or 0],(t.get('labelDetails') or {}).get('detail')] for t in (v or {}).get('items',[])],key=lambda row:row[0]);e=sorted(e,key=lambda row:row[0])
 if op in ['references','definition','implementation']:
  x=[[t['uri'].split('/')[-1],t['range']['start']['line']] for t in ([v] if isinstance(v,dict) else v or [])];x.sort(key=lambda t:t[1]);e=sorted(e,key=lambda t:t[1]);return len(x)==len(e) and all(b==d and (a.endswith(c) if c else a.startswith('virtual_')) for (a,b),(c,d) in zip(x,e)),x
 if op=='signatureHelp' and v:x=[v['signatures'][e[1]]['label'],v.get('activeSignature'),v.get('activeParameter')]
 if op=='rename':x=[[u.split('/')[-1],*[t['range'][k][l] for k in ['start','end'] for l in ['line','character']],t['newText']] for u,ts in (v or {}).get('changes',{}).items() for t in ts];x.sort(key=str);e=sorted(e,key=str)
 return e==x,x
if __name__=='__main__':
 ids=list(map(int,sys.argv[1:])) or range(len(rows));c=collections.Counter();bad=[]
 with concurrent.futures.ThreadPoolExecutor(5) as pool:
  for group in pool.map(probe,ids):
   for i,j,a,v in group:
    ok,x=check(a,v);c[(a['op'],ok)]+=1
    if not ok:bad.append([i,j,a['expected'],x])
 print(c);print([b[0] for b in bad]);(base/'obj/lsp-diff.json').write_text(json.dumps(bad,ensure_ascii=False),encoding='utf8')
