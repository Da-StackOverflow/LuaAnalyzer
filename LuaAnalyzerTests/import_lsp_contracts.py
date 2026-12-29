import pathlib,re,json,sys,collections,textwrap
base=pathlib.Path(__file__).parent
root=pathlib.Path(sys.argv[1])/'crates/emmylua_ls/src/handlers'
strings=r'r(#+)"(.*?)"\1|"(?:\\.|[^"\\])*"'
def literal(m):return m[2] if m[1] else json.loads(m[0])
def extract(body):
 vals=[]
 def sub(m):
  if m[0].startswith('//'):return ''
  vals.append(literal(m));return '@'+str(len(vals)-1)
 body=re.sub(strings+r'|//[^\n]*',sub,body,flags=re.S)
 def value(s):return vals[int(s[1:])]
 def field(s,k):
  m=re.search(r'\b'+k+r':\s*(?:Some\(\s*)?(@\d+)',s);return value(m[1]) if m else None
 def num(s,k):return int(re.search(r'\b'+k+r':\s*(\d+)',s)[1])
 actions=[];idx=0
 for m in re.finditer(r'ws\.(def_file|def|check_\w+)\(\s*(@\d+)\s*,?',body):
  op=m[1];src=value(m[2]);s=body[m.end():];s=s[:s.find('));')];name=f'virtual_{idx}.lua';idx+=1
  if op=='def_file':
   if not re.match(r'\s*@\d+',s):print('indirect',id,s[:50]);continue
   name=src;src=value(re.search('@[0-9]+',s)[0]);idx-=1
  q=dict(file=name,src=src,op='open')
  if op.startswith('check_'):
   op=op[6:];q['op']=op
   if op=='hover':
    expected=field(s,'value')
    if expected is None and 'dedent' in s:expected=textwrap.dedent(value(re.search('@[0-9]+',s)[0])).strip()
   elif op in ['definition','implementation','references']:
    if op=='references':
     for file,bodyref in re.findall(r'\(\s*(@\d+),\s*(@\d+)',s):actions.append(dict(op='open',file=value(file),src=value(bodyref)))
    expected=[[field(a,'file') or '',num(a,'line')] for a in re.findall(r'\{([^{}]*?line:\s*\d+[^{}]*)\}',s)]
   elif op=='completion_resolve':q['op']='resolve';expected=[field(s,'detail'),field(s,'documentation')]
   elif op=='code_action':q['op']='codeAction';expected=[value(v) for v in re.findall(r'title:\s*(@\d+)',s)]
   elif op.startswith('completion'):
    q['op']='completion';q['trigger']=2 if 'TRIGGER_CHARACTER' in s else 1
    expected=[[field(a,'label'),re.search(r'Kind::(\w+)',a)[1],field(a,'label_detail')] for a in re.findall(r'\{([^{}]*?label:\s*@\d+[^{}]*)\}',s) if 'Kind::' in a]
   elif op=='signature_helper':q['op']='signatureHelp';expected=[field(s,'target_label'),num(s,'active_signature'),num(s,'active_parameter')]
   elif op=='inlay_hint':q['op']='inlayHint';expected=[[field(a,'label'),num(a,'line'),num(a,'pos'),field(a,'ref_file')] for a in re.findall(r'VirtualInlayHint\s*\{([^{}]*)\}',s)]
   elif op=='rename':
    q['name']=value(re.search('@[0-9]+',s)[0]);expected=[]
    for a in re.finditer(r'(@\d+)\.to_string\(\),\s*vec!\[(.*?)(?=\]\s*,?\s*\))',s[s.index('vec!'):],re.S):
     for e in re.findall(r'TextEdit\s*\{([^{}]*)\}',a[2]):expected.append([value(a[1]),*map(int,re.findall(r'\d+',e.split('new_text')[0])),field(e,'new_text')])
   else:continue
   q['expected']=expected
  actions.append(q)
 def query(op,src,expected,**extra):
  nonlocal idx
  actions.append(dict(op=op,src=src,file=f'virtual_{idx}.lua',expected=expected,**extra));idx+=1
 if 'get_completion_items(' in body and not any(a['op']=='completion' for a in actions):
  label=re.search(r'item.label == (@\d+)',body)
  if label:
   expected=dict(label=value(label[1]),absent='unexpected completion' in ' '.join(vals),details=[value(t) for t in re.findall(r'Some\((@\d+)\.to_string',body)])
   edit=re.search(r'completion_edit_text, Some\((@\d+)\)',body)
   if edit:expected['edit']=value(edit[1])
   for src in vals:
    if '<??>' in src:query('completionCheck',src,expected,trigger=2 if 'TRIGGER_CHARACTER' in body else 1)
 if 'hover_position(usage)' in body:
  query('hoverCheck',next(s for s in vals if '<??>' in s),[[value(s),not neg] for neg,s in re.findall(r'(not\()?contains_substring\((@\d+)\)',body)])
 if 'references(&ws.analysis' in body:
  include='position, true' in body;query('referenceCheck',next(s for s in vals if '<??>' in s),[2,3,4] if include else [2,3],include=include)
 if 'get_semantic_token_data' in body:
  if 'make_issue_1028_repeated_prefix_guard_chain_content();' in body:
   src='V_cfad19afc42b = V_cfad19afc42b or {}\n'+''.join(f'if V_cfad19afc42b[3121212] and V_cfad19afc42b[3121212][{1111112+i}] then\n    V_cfad19afc42b[3121212][{1111112+i}]["__STR_{i}__"] = "__STR_{i+1}__"\nend\n\n' for i in range(600));query('semanticTokens/full',src,[])
  else:
   kinds=dict(re.findall(r'let (\w+) = SemanticTokenTypeKind::(\w+)',body));mods=dict(readonly=4,doc=64,default_library=32,declaration=1)
   tests=[[int(l),int(c),int(n),kinds[t],mods.get(m,0),not neg] for neg,l,c,n,t,m in re.findall(r'(not\()?contains\(eq\(&\((\d+), (\d+), (\d+), (\w+), (\w+)',body)]
   if 'get_semantic_token_data_for_file' in body:actions[-1].update(op='semanticTokens/full',expected=tests)
   else:query('semanticTokens/full',''.join(value(t) for t in re.findall(r'@\d+',body.split('get_semantic_token_data(')[1].split(')?;')[0])),tests)
 return actions
words=[]
for neg,key,candidate in re.findall(r'assert!\((!?)check_match_word\("([^"]*)", "([^"]*)"\)\)',(root/'completion/add_completions/check_match_word.rs').read_text(encoding='utf8')):words.append([key,candidate,not neg])
(base/'LspWords.json').write_text(json.dumps(words,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
rows=[];coverage={}
for f in sorted(root.parent.rglob('*.rs')):
 raw=f.read_text(encoding='utf8');marks=list(re.finditer(r'#\[(?:g?test|tokio::test\([^)]*\))\]\s*(?:#\[ignore\]\s*)?(?:async )?fn (\w+)',raw))
 for i,m in enumerate(marks):
  body=raw[m.end():marks[i+1].start() if i+1<len(marks) else None];id=f.relative_to(root.parent).as_posix().removeprefix('handlers/')+':'+m[1];actions=extract(body) if f.parent.name=='test' else []
  queries=[q for q in actions if q['op']!='open'];coverage[id]=len(queries)
  if queries:
   settings={}
   if 'DiagnosticCode::UnknownDocTag' in body:settings['diagnostics']={'enables':['unknown-doc-tag']}
   if 'EmmyrcFilenameConvention::KeepClass' in body:settings['completion']={'autoRequireNamingConvention':'keep-class'}
   if 'emmyrc.doc.private_name' in body:settings['doc']={'privateName':re.findall(r'"([^"]+)"',re.search(r'emmyrc.doc.private_name\s*=\s*vec!\[(.*?)\]',body)[1])}
   if 'emmyrc.hint.enum_param_hint = true' in body:settings['hint']={'enumParamHint':True}
   if 'DocSyntax::Rst' in body or 'DocSyntax::Myst' in body:settings.setdefault('doc',{})['syntax']='rst' if 'DocSyntax::Rst' in body else 'myst'
   if 'let mut ws = make_ws();' in body:
    setup, *sessions=body.split('let mut ws = make_ws();');fixture=setup.split('let make_ws = || {')[-1].split('};')[0];actions=[]
    for session in sessions:
     group=extract(fixture+session)
     if group:group[0]['reset']=True;actions.extend(group)
   rows.append(dict(id=id,std='new_with_init_std_lib' in body,settings=settings,actions=actions))
print(len(coverage),len(rows),collections.Counter(q['op'] for r in rows for q in r['actions']));print([k.split(':')[-1] for k,v in coverage.items() if not v]);
def category(key):
 if key.endswith(':test_return_union_function'):return 'commented-no-assertions'
 if key.endswith(':test_generate_translated'):return 'upstream-ignored'
 if ':benchmark_' in key:return 'FormatBenchmark'
 return {'context':'ExternalMembership','configuration':'RepeatedConfiguration','completion':'Word','document_formatting':'LineDiff','document_range_formatting':'RangeEdit','initialized':'StandardMetadata'}[key.split('/')[0]]
coverage={k:dict(queries=v,test='Protocol' if v else category(k)) for k,v in coverage.items()}
for name,data in [('LspSequences',rows),('LspCoverage',coverage)]: (base/(name+'.json')).write_text(json.dumps(data,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
