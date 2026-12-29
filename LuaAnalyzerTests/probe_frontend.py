import pathlib,json,re,tempfile,subprocess,concurrent.futures,sys
base=pathlib.Path(__file__).parent;dll=base.parent/'LuaAnalyzer/bin/Release/net11.0/LuaAnalyzer.dll'
rows=json.loads((base/'DialectSnapshots.json').read_bytes())+[[k,*v,'Lua55'] for k,v in json.loads((base/'ParserSnapshots.json').read_bytes()).items()]
def run(row):
 name,code,expected,level=row
 with tempfile.TemporaryDirectory() as d:
  path=pathlib.Path(d)/'input.lua';path.write_bytes(code.encode());proc=subprocess.run(['dotnet',str(dll),'--dump-tree','--'+level.lower(),str(path)],capture_output=True,timeout=15);out=proc.stdout.decode('utf8');
 def offset(i):return len(code.encode('utf-16-le')[:int(i)*2].decode('utf-16-le').encode())
 want=[(len(p),k.replace('TK','Tk').replace('TkLanguage','TkTagLanguage'),int(a),int(b)) for p,k,a,b in re.findall(r'^( *)(?:Syntax|Token)\((\w+)\)@(\d+)\.\.(\d+)',expected.strip(),re.M)]
 got=[(len(p),k,offset(a),offset(b)) for p,k,a,b in re.findall(r'^( *)(\w+) (?:".*?" )?\[(\d+), (\d+)\)\r?$',out,re.M)]
 if got!=want:return name,next(((x,y) for x,y in zip(want,got) if x!=y),(len(want),len(got))),out[:140]
with concurrent.futures.ThreadPoolExecutor(6) as pool:diff=list(filter(None,pool.map(run,rows)))
print(len(rows),len(diff));print([(x,y) for x,y,z in diff][:25]);print(diff[:1]);sys.exit(bool(diff))
