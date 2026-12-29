import pathlib,tempfile,json,subprocess,sys
base=pathlib.Path(__file__).parent.parent/'LuaAnalyzer/bin/Release/net11.0'
dll=base/('publish/LuaAnalyzer.dll' if '--publish' in sys.argv else 'LuaAnalyzer.dll')
with tempfile.TemporaryDirectory() as d:
 root=pathlib.Path(d); ext=root/'external';ext.mkdir(); project=root/'project';project.mkdir();uri=(project/'x.lua').as_uri(); td=dict(uri=uri);buf=bytearray()
 def send(method,params,id=None):
  q=dict(jsonrpc='2.0',method=method,params=params)
  if id is not None:q['id']=id
  b=json.dumps(q).encode();buf.extend(b'Content-Length: %d\r\n\r\n'%len(b)+b)
 send('initialize',dict(rootUri=project.as_uri(),capabilities=dict(workspace=dict(didChangeWatchedFiles=dict(dynamicRegistration=True)))),1);send('initialized',{})
 for i,t in enumerate(['local a=1\nlocal b=2\n','local function func1()\n    local a = { { a = 1, aa = 2, aaa = 3, aaaa = 4, aaaaa = 5, aaaaaa = 6, aaaaaaa = 7, aaaaaaaaa = 8, aaaaaaaaaa = 9, aaaaaaaaaaa = 10 } }\n    local b\nend\n']):
  send('textDocument/didOpen',dict(textDocument=dict(uri=uri,text=t,version=i+1,languageId='lua')));send('textDocument/rangeFormatting',dict(textDocument=td,options=dict(tabSize=4,insertSpaces=True),range=dict(start=dict(line=0,character=0),end=dict(line=3 if i else 0,character=3 if i else 9))),i+2);send('textDocument/didClose',dict(textDocument=td))
 path=ext/'main.lua';path.write_text('local disk=1');td=dict(uri=path.as_uri());cfg=dict(settings=dict(workspace=dict(workspaceRoots=[str(ext)])))
 send('workspace/didChangeConfiguration',cfg);send('textDocument/didOpen',dict(textDocument=dict(**td,text='local unsaved=2',version=1,languageId='lua')));send('workspace/didChangeConfiguration',cfg);send('workspace/didChangeWatchedFiles',dict(changes=[dict(**td,type=2)]))
 for i in range(4,20):send('textDocument/documentSymbol',dict(textDocument=td),i)
 send('shutdown',{},20);send('exit',{})
 out=subprocess.check_output(['dotnet',str(dll),'--lsp'],input=buf,timeout=30);reply=[json.loads(r.split(b'\r\n\r\n',1)[1]) for r in out.split(b'Content-Length:')[1:]];res={r['id']:r['result'] for r in reply if 'result' in r};print(res[2],res[3],res[4]);assert res[2][0]['newText']=='local a = 1\n';assert '            aaaaaaaaaaa = 10' in res[3][0]['newText'];assert all(res[i][0]['name']=='unsaved' for i in range(4,20));assert len([r for r in reply if r.get('method')=='textDocument/publishDiagnostics' and r['params']['uri']==td['uri']])==2
