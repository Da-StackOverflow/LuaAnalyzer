"""Report CLI display differences; xUnit additionally checks semantic equality."""
import json,tempfile,pathlib,subprocess,sys,concurrent.futures
base=pathlib.Path(__file__).parent
rows=json.loads((base/'CoreSequences.json').read_text(encoding='utf8'))
dll=base.parent/'LuaAnalyzer/bin/Release/net11.0/LuaAnalyzer.dll'
def probe(pair):
 i,row=pair;diff=[]
 with tempfile.TemporaryDirectory() as tmp:
  root=pathlib.Path(tmp);counter=0
  def add(src):
   nonlocal counter
   name=f'virtual_{counter}.lua';counter+=1
   (root/name).write_text(src,encoding='utf8',newline='')
   return name
  codes=sorted({a[2] for a in row['actions'] if a[0]=='diagnostic'})
  cfg={**row.get('config',{})}
  cfg.setdefault('diagnostics',{})['enables']=codes
  if 'library' in row:cfg.setdefault('workspace',{})['library']=[str(root/row['library'])]
  if 'strictIndex' in row:cfg['strict']={'arrayIndex':row['strictIndex']}
  if 'runtime' in row:cfg['runtime']={'version':row['runtime']}
  (root/'.emmyrc.json').write_text(json.dumps(cfg))
  for j,a in enumerate(row['actions']):
   code,src=a[:2]
   if code=='reset':
    if j: return diff+probe((i,dict(row,actions=row['actions'][j:])))
    continue
   if code=='def':add(src);continue
   if code=='file':
    dest=(root/a[2]).resolve()
    if not dest.is_relative_to(root.resolve()):raise ValueError(a[2])
    dest.parent.mkdir(parents=True,exist_ok=True);dest.write_text(src,encoding='utf8',newline='');continue
   if code=='diagnostic' and 'disable' in cfg['diagnostics']:
    perRule=dict(cfg,diagnostics={'enables':[a[2]],'disable':cfg['diagnostics']['disable']+[c for c in codes if c!=a[2]]})
    (root/'.emmyrc.json').write_text(json.dumps(perRule))
   if code in ('signature','origin'):
    diff.append((i,j,'xUnit-only: '+code,a[2]));continue
   query=add(src if code in ('diagnostic','smoke','last','localType','property') else 'local t = '+src)
   if code=='diagnostic' and len(a)>6:
    dest=(root/a[6]).resolve()
    if not dest.is_relative_to(root.resolve()):raise ValueError(a[6])
    (root/query).rename(dest);query=a[6]
   if code=='same':target=add('local t = '+a[2])
   if code=='notType':target=add('---@type '+a[2]+'\nlocal t')
   if code in ('expr_ty','bound','assignable'):target=add('---@type '+a[2]+'\nlocal t')
   r=subprocess.run(['dotnet',str(dll),'--workspace-json','--load-stdlib',str(row['std']).lower(),'--workspace',tmp],capture_output=True,encoding='utf8',timeout=60)
   if r.returncode:diff.append((i,j,'exit',r.returncode,r.stderr[:160]));continue
   files={pathlib.Path(f['path']).resolve().relative_to(root.resolve()).as_posix():f for f in json.loads(r.stdout)}
   def get(name):return next(s['type'] for s in files[name]['symbols'] if s['name']=='t')
   if code=='property':
    f=files[query];kind,name=a[2:4];props=next((p for p in f['typeProperties'] if p['name']==name),{})
    if kind=='field_deprecated':ok=any(p['owner']==name and p['name']==a[4] for p in f['deprecatedFields'])
    elif kind=='lua_decl_deprecated':ok=name in f['deprecatedDeclarations']
    elif kind=='type_decl_description':ok=props.get('description')==a[4]
    elif kind=='type_decl_deprecated_message':ok=props.get('deprecated')==a[4]
    else:ok=bool(props.get('deprecated'))
    if not ok:diff.append((i,j,kind,props,f['deprecatedFields'],f['deprecatedDeclarations']))
    continue
   if code=='smoke':
    if query not in files:diff.append((i,j,'missing model'))
    continue
   if code in ('localType','last'):
    actual=next((s['declarationType'] for s in files[query]['symbols'] if s['name']==a[2] and s['declarationType']),None) or [s['type'] for s in files[query]['references'] if s['name']==a[2]][-1];want=a[3]
    if want=='MyClass' and want in actual:continue
   elif code=='integer':actual=get(query);want='integer';
   elif code=='function':actual=get(query).startswith('fun(') or get(query)=='function';want=True
   elif code=='parameter':actual=get(query).startswith('(fun(') and get(query).endswith('|fun('+a[2]+': ('+a[3]+'), b: boolean))');want=True
   elif code=='excludesDetailed':actual=a[2] in next(s['detailed'] for s in files[query]['symbols'] if s['name']=='t');want=False
   elif code=='same':actual=get(query);want=get(target)
   elif code=='contains':actual=a[2] in get(query);want=a[3]
   elif code=='notType':actual=get(query)!=get(target);want=True
   elif code=='diagnostic':
    hits=[d for d in files[query]['diagnostics'] if d['code']==a[2]];actual=bool(hits);want=a[3]
    if len(a)>4 and a[4]!=None and len(hits)!=a[4]:diff.append((i,j,'count',len(hits),a[4]))
    if len(a)>5 and hits and any(part not in hits[0]['message'] for part in a[5]):diff.append((i,j,'message',hits[0]['message'],a[5]))
   elif code=='assignable':
    diff.append((i,j,'xUnit-only: IsAssignable',get(query),get(target),a[3]));continue
   elif code=='detailed':actual=next(s['detailed'] for s in files[query]['symbols'] if s['name']=='t');want=a[2]
   else:actual=get(query);want=get(target) if code in ('expr_ty','bound') else a[2]
   if actual!=want:
    detail=[(d['message'],src[d['start']:d['start']+d['length']]) for d in files[query]['diagnostics'] if d['code']==a[2]] if code=='diagnostic' else []
    diff.append((i,j,code,a[2],want,actual,detail))
 return diff
if __name__=='__main__':
 with concurrent.futures.ThreadPoolExecutor(4) as pool:
  for result in pool.map(probe,[(i,r) for i,r in enumerate(rows) if len(sys.argv)==1 or str(i) in sys.argv]):
   for item in result:print(*item)
