import pathlib,json,subprocess,tempfile,re
p=pathlib.Path(__file__).parent;dll=p.parent/'LuaAnalyzer/bin/Release/net11.0/publish/LuaAnalyzer.dll'
with tempfile.TemporaryDirectory() as root:
 f=pathlib.Path(root)/'a.lua'
 for s,features,expected in json.loads((p/'LexerSnapshots.json').read_bytes()):
  f.write_bytes(s.encode());args=['dotnet',str(dll),'--dump-tokens','--lua55']
  if features:args+=['--features',','.join(features)]
  r=subprocess.run(args+[str(f)],capture_output=True,timeout=15);assert r.returncode in (0,1),r.stderr
  def pos(o):return len(s.encode('utf-16-le')[:2*int(o)].decode('utf-16-le').encode())
  actual=[[k,pos(a),pos(b)-pos(a)]for k,a,b in re.findall(r'^(\w+)\s+\[(\d+), (\d+)\)',r.stdout.decode(),re.M)]
  print(len(expected),len(actual),[(i,a,b)for i,(a,b) in enumerate(zip(expected,actual)) if a!=b][:3]);assert expected==actual
