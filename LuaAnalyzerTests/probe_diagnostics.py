from probe_core_sequences import *
cases=json.loads((base/'DiagnosticSequences.json').read_text(encoding='utf8'))
if '--original' in sys.argv:
 grouped={}
 for id,code,src,want in json.loads((base/'DiagnosticCases.json').read_text(encoding='utf8')):
  key=id.rsplit(':',1)[0];grouped.setdefault(key,dict(id=key,std=True,actions=[]))['actions'].append(['diagnostic',src,code,want])
 cases=list(grouped.values());sys.argv.remove('--original')
for row in cases:
 for a in row['actions']:
  if a[0]=='property':continue
  if a[0]=='initializer':a[0]='diagnostic';a.append(True);print('index fallback requires xUnit:',row['id'])
if '--isolated' in sys.argv:
 import re
 names=re.findall(r'\b[A-Z][a-zA-Z]+\b',(base.parent/'LuaAnalyzer/Analysis/DiagnosticCode.cs').read_text(encoding='utf8').split('public enum DiagnosticCode')[1].split('}')[0])
 for row in cases:
  enabled={a[2] for a in row['actions'] if a[0]=='diagnostic'}
  row.setdefault('config',{})['diagnostics']={'disable':sorted({re.sub(r'(?<!^)([A-Z])',r'-\1',s).lower() for s in names}-enabled)}
 sys.argv.remove('--isolated')
if __name__=='__main__':
 for result in concurrent.futures.ThreadPoolExecutor(4).map(probe,[(i,r) for i,r in enumerate(cases) if len(sys.argv)==1 or str(i) in sys.argv]):
  for x in result:print(x[0],x[1],str(x[6:] or x[2:])[:280], ' '.join(cases[x[0]]['actions'][x[1]][1].split())[:350])
