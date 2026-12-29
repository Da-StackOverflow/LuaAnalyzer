from pathlib import Path
import json,re,collections,sys
base=Path(__file__).parent
root=Path(sys.argv[1])/'crates/emmylua_code_analysis/src/diagnostic'
old=json.loads((base/'DiagnosticCases.json').read_text(encoding='utf8'))
prior=collections.defaultdict(list)
for id,code,src,expected in old:prior[id.rsplit(':',1)[0]].append((code,src,expected))
bodies={}
for f in root.rglob('*.rs'):
 for n,b in re.findall(r'(?ms)#\[test\]\s*fn (\w+)\(\)\s*\{((?:r#"(?:(?!"#).)*"#|(?!(?:^    \}|r#")).)*)^    \}',f.read_text(encoding='utf8')):bodies[f.stem+':'+n]=b
from core_sequence_import import decode,string
rows=[];pending={}
for k,b in bodies.items():
 if k in prior and k!='inject_field_test:test_tuple':continue
 actions=[];cfg={};env={};std='new_with_init_std_lib' in b
 for prop,val in re.findall(r'(?:emmyrc|config)\.strict\.(\w+) = (true|false)',b):cfg.setdefault('strict',{})[re.sub(r'_(.)',lambda m:m[1].upper(),prop)]=val=='true'
 if 'LuaVersion::LuaJIT' in b:cfg['runtime']={'version':'LuaJIT'}
 if 'known_tags.push' in b:cfg['doc']={'knownTags':['foobar']}
 if 'workspace.module_map' in b:cfg['workspace']={'moduleMap':[dict(pattern='^__(.*)__(.*)$',replace='$1$2'),dict(pattern='^(.*)\\.lua$',replace='$1')]}
 for m in re.finditer(r'let (\w+) = ('+string+r');|ws\.def(_file)?\(\s*(?:"([^"\n]+)",\s*)?('+string+r'|\w+)\s*,?\s*\)|assert!\(\s*(!?)ws\.has_no_diagnostic(_in_namespace)?\(\s*(?:crate::)?DiagnosticCode::(\w+),\s*(&?\w+|'+string+r')\s*,?\s*\)\s*\)',b,re.S):
  if m[1]:env[m[1]]=decode(m[2]);continue
  raw=(m[5] or m[9]).lstrip('&');src=env.get(raw) if raw.isidentifier() else decode(raw)
  if src is None:break
  if m[5]:actions.append(['file',src,m[4]] if m[4] else ['def',src]);continue
  if m[7]:src=f'---@namespace TestNamespace{len(actions)}\n'+src
  actions.append(['diagnostic',src,re.sub(r'(?<!^)([A-Z])',r'-\1',m[8]).lower(),bool(m[6])])
 if not actions or sum(a[0]=='diagnostic' for a in actions)!=b.count('assert!') or 'assert_eq!' in b or 'virtual_url_generator' in b or b.count('ws.def')!=sum(a[0] in ('def','file') for a in actions) or 'for ' in re.sub(r'r#".*?"#','',b,flags=re.S) or 'ws.has_no_diagnostic' not in b:pending[k]=b;continue
 rows.append(dict(id=k,std=std,actions=actions,config=cfg))
for k,b in list(pending.items()):
 src=re.findall(r'r#"(.*?)"#',b,re.S)
 extra={};actions=[]
 if 'assert_missing_return_' in b:
  for s in src:
   if actions:actions.append(['reset',''])
   actions.append(['diagnostic',s,'missing-return','assert_missing_return_error' in b])
 elif 'param_type_diagnostics(' in b:
  actions=[['diagnostic',src[0],'param-type-mismatch',True,1,re.findall(r'contains\("([^"]+)"\)',b)]]
 elif 'DiagnosticCode::GenericConstraintMismatch' in b:
  actions=[['diagnostic',src[0],'generic-constraint-mismatch',True,None,['"missing"']]]
 elif 'virtual_url_generator' in b or 'has_diagnostic(' in b:
  if 'virtual_url_generator' in b:extra['library']=re.search(r'new_path\("([^"]+)"',b)[1]
  for m in re.finditer(r'ws.def_file\(\s*"([^"]+)",\s*r#"(.*?)"#|assert!\((!?)ws.has_no_diagnostic\(\s*DiagnosticCode::RequireModuleNotVisible,\s*r#"(.*?)"#',b,re.S):
   actions.append(['file',m[2],m[1]] if m[1] else ['diagnostic',m[4],'require-module-not-visible',bool(m[3])])
  if 'has_diagnostic(' in b:
   _,s,path=actions.pop();actions.append(['diagnostic',s,'inconsistent-type-access-modifier','!has_diagnostic' not in b,None,[],path])
 elif 'ws.expr_ty' in b:
  if 'test_meta_pairs' in k:actions.append(['def',src.pop(0)])
  actions.extend(['diagnostic',s,'param-type-mismatch' if 'test_meta_pairs' in k else 'undefined-field',False] for s in src)
  actions.extend(['display' if 'humanize_type' in b else 'expr_ty',x,t] for x,t in zip(re.findall(r'ws.expr_ty\("(.*?)"',b),re.findall(r'ws.ty\("(.*?)"',b),strict=True))
 else:continue
 assert actions and any(a[0]=='diagnostic' for a in actions),k
 rows.append(dict(id=k,std='new_with_init_std_lib' in b,config={},actions=actions,**extra));del pending[k]
for k,b in list(pending.items()):
 if k.startswith('deprecated_test:'):
  method=re.search(r'assert_(\w+)\(',b)[1];src=re.search(r'r#"(.*?)"#',b,re.S)[1]
  args=re.findall(r'"([^"]+)"',b.split('"#',1)[1]);action=['property',src,method,*args]
 elif 'get_flow_index_mut().clear()' in b:
  action=['initializer',decode(re.search(r'ws.def\(('+string+r')\)',b)[1]),'call-non-callable']
 else:continue
 rows.append(dict(id=k,std=False,config={},actions=[action]));del pending[k]
assert set(pending)=={'assign_type_mismatch_test:test_error','inject_field_test:test_tuple'}
coverage={k:'OriginalDiagnosticTests' for k in prior}
for row in rows:
 assert row['id'] not in coverage
 coverage[row['id']]='DiagnosticSequenceTests:'+row['actions'][0][0]
coverage['assign_type_mismatch_test:test_error']='commented only; no executable assertion'
coverage['inject_field_test:test_tuple']='OriginalDiagnosticTests; second assertion commented out'
assert coverage.keys()==bodies.keys() and len(coverage)==439
if __name__=='__main__':
 rust=(root/'lua_diagnostic_code.rs').read_text(encoding='utf8')
 cs=(base.parent/'LuaAnalyzer/Analysis/DiagnosticCode.cs').read_text(encoding='utf8')
 variants=re.findall(r'(?m)^    (\w+),$',rust)
 assert variants==re.findall(r'\b[A-Z][a-zA-Z]+\b',cs.split('public enum DiagnosticCode')[1].split('}')[0])
 severity=dict(re.findall(r'DiagnosticCode::(\w+) => DiagnosticSeverity::(\w+)',rust))
 off=set(re.findall(r'DiagnosticCode::(\w+) => false',rust));registry=[]
 for variant in variants:
  name=re.sub(r'(?<!^)([A-Z])',r'-\1',variant).lower()
  registry.append([variant,name,severity.get(variant,'WARNING').title(),variant not in off and variant!='IterVariableReassign',variant not in off])
 (base/'DiagnosticRegistry.json').write_text(json.dumps(registry,indent=2),encoding='utf8')
 checks={str(p.relative_to(root)):sorted(set(re.findall(r'DiagnosticCode::(\w+)',p.read_text(encoding='utf8')))) for p in (root/'checker').rglob('*.rs')}
 print('registry',len(registry),'checker files',len(checks),'no checker reference',set(variants)-set().union(*checks.values()))
 (base/'DiagnosticCoverage.json').write_text(json.dumps(coverage,indent=2,sort_keys=True),encoding='utf8')
 print(len(rows),len(pending));(base/'DiagnosticSequences.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2),encoding='utf8')
 print(len(bodies),len(prior),prior.keys()-bodies.keys());print(collections.Counter(x for k,b in bodies.items() if k not in prior for x in re.findall(r'\bws\.(\w+)',b)))
 for k,b in bodies.items():
  if k in prior or len(sys.argv)>2 and not re.search(sys.argv[2],k):continue
  print(k.split(':')[1], ' '.join(re.sub(r'r#".*?"#','SRC',b,flags=re.S).split())[:240])
