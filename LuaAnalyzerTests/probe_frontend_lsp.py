import pathlib,tempfile,json,subprocess
base=pathlib.Path(__file__).parent.parent/'LuaAnalyzer/bin/Release/net11.0/publish/LuaAnalyzer.dll'
with tempfile.TemporaryDirectory() as d:
 root=pathlib.Path(d);buf=bytearray();checks={}
 def send(method,params,id=None):
  q=dict(jsonrpc='2.0',method=method,params=params)
  if id!=None:q['id']=id
  b=json.dumps(q).encode();buf.extend(b'Content-Length: %d\r\n\r\n'%len(b)+b)
 def pos(s,i):return dict(line=s[:i].count('\n'),character=len(s[:i].rsplit('\n',1)[-1]))
 def span(s,a,b):return dict(start=pos(s,a),end=pos(s,b))
 def op(s,part,expected,fmt=False):
  i=len(checks)+2;td=dict(uri=(root/f'x{i}.lua').as_uri());a=s.rindex(part);b=s.index(expected);checks[i]=(fmt,span(s,b,b+len(expected)))
  send('textDocument/didOpen',dict(textDocument=dict(**td,text=s,version=1,languageId='lua')))
  if fmt:send('textDocument/rangeFormatting',dict(textDocument=td,range=span(s,a,a+len(part)),options=dict(tabSize=4,insertSpaces=True)),i)
  else:send('textDocument/definition',dict(textDocument=td,position=pos(s,a+1)),i)
  send('textDocument/didClose',dict(textDocument=td))
 (root/'.emmyrc.json').write_text('{"runtime":{"version":"LuaJIT"}}')
 send('initialize',dict(rootUri=root.as_uri(),capabilities={}),1);send('initialized',{})
 op('local a={ {x=1,y=2} }\nlocal b=1\n','x=1','{x=1,y=2}',True);op('local v=foo(x,y)\n','y','(x,y)',True);op('local function foo(x,y)\nend\n','y','(x,y)',True)
 for m in ['{@link Widget.value}',':lua:obj:`Widget.value`','{lua:obj}`Widget.value`']:op('---@class Widget\n---@field value number\nlocal w={}\n--- '+m+'\nlocal b','value','value')
 for literal,raw in [('[[\nint answer(void);]]','answer'),("'int ans\\x77er(void);'",'ans\\x77er'),("'int ans\\u{77}er(void);'",'ans\\u{77}er')]:op("local f=require('ffi')\nf.cdef("+literal+")\nlocal r=f.C.answer()",'answer',raw)
 prefix=json.loads((pathlib.Path(__file__).parent/'FfiNavigationTests.cs').read_text(encoding='utf-8-sig').split('private const string Prefix = ')[1].split(';\n')[0])
 op(prefix+'local r=f.C.HIGH','HIGH','HIGH')
 op("local f=require('ffi')\nf.cdef[[enum Mode { LOW, HIGH };]]\nlocal r=f.C.HIGH",'HIGH','HIGH')
 for expr,name in [('f.C.level()','level'),('f.C.aa','aa'),("f.C['aa']",'aa')]:op("local f=require('ffi')\nf.cdef[[int level(void); enum E { aa };]]\nlocal r="+expr,name,name)
 send('shutdown',{},50);send('exit',{});out=subprocess.check_output(['dotnet',str(base),'--lsp'],input=buf,timeout=40);replies=[json.loads(r.split(b'\r\n\r\n',1)[1]) for r in out.split(b'Content-Length:')[1:]];results={r['id']:r['result']for r in replies if 'result' in r};errors=[]
 for i,(fmt,want) in checks.items():
  v=results.get(i);v=v[0] if isinstance(v,list) and v else v;actual=(v or {}).get('range') or (v or {}).get('targetSelectionRange');print(i,actual,(v or {}).get('newText'))
  if actual!=want:errors.append((i,want,v))
 print('errors',errors);raise SystemExit(bool(errors))
