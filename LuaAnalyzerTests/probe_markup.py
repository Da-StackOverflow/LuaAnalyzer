import json,pathlib,subprocess,concurrent.futures,sys,difflib
base=pathlib.Path(__file__).parent;dll=base.parent/'LuaAnalyzer/bin/Release/net11.0/LuaAnalyzer.dll'
rows=json.loads((base/'MarkupExamples.json').read_bytes())
def run(row):
 n,c,e,offset,role,domain=row;args=['dotnet',str(dll),'--dump-description']
 if 'rst' in n:args+=['--rst']
 if 'myst' in n:args+=['--myst']
 if role:args+=['--default-lua-role']
 if domain:args+=['--primary-lua']
 if offset!=None:args+=['--cursor',str(offset)]
 v=subprocess.check_output(args,input=c.encode(),timeout=10).decode().strip().replace('\r\n','\n')
 if v!=e:return n,[l for l in difflib.ndiff(e.splitlines(),v.splitlines()) if l.startswith(('- ','+ '))]
with concurrent.futures.ThreadPoolExecutor(4) as pool:diff=list(filter(None,pool.map(run,rows)))
print(len(rows),len(diff));print('\n'.join(n+' '+str(len(d))+'\n'+'\n'.join(d[:20]) for n,d in diff)[:3200]);sys.exit(bool(diff))
