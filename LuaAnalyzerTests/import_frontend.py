import re,json,pathlib,sys,collections
base=pathlib.Path(__file__).parent
root=pathlib.Path(sys.argv[1])/'crates'
existing=json.loads((base/'ParserSnapshots.json').read_bytes());fmt={x['Id'].split('#')[0] for x in json.loads((base/'FormatterUpstream.json').read_bytes())}
coverage={};extra=[];refs=[];lexer=[];markup=[]
string=r'r#"[\s\S]*?"#|"(?:\\.|[^"\\])*"'
def decode(x):return x[3:-2] if x.startswith('r#') else json.loads(x.replace('\n','\\n'))
for crate in ['parser','parser_desc','formatter']:
 src=root/('emmylua_'+crate)/'src'
 for path in sorted(src.rglob('*.rs')):
  text=path.read_text(encoding='utf8');rel=path.relative_to(src).as_posix();tests=list(re.finditer(r'#\[g?test\]\s*(?:#.*\s*)*fn (\w+)',text))
  for j,m in enumerate(tests):
   name=m[1];body=text[m.end():tests[j+1].start() if j+1<len(tests) else len(text)];key=crate+'/'+rel+':'+name;kind='review'
   if crate=='formatter' and rel.startswith('test/') and path.stem+'.'+name in fmt:kind='FormatterUpstream'
   if crate=='parser' and rel.startswith('grammar/'):
    id=path.parent.name+'_'+name
    if id in existing:kind='ParserSnapshots'
    else:
     for code,result in re.findall(r'let code\d*\s*=\s*('+string+r');\s*let result\d*\s*=\s*(r#"\s*Syntax\(Chunk\).*?"#);',body,re.S):
      extra.append([id+'_'+str(len(extra)),decode(code),decode(result),'LuaJit' if 'LuaLanguageLevel::LuaJIT' in body else 'Lua55']);kind='DialectSnapshots'
   if rel=='ref_target.rs':
    for call in body.split('let res = parse_ref_target(')[1:]:
     srcText=decode(re.search(string,call)[0]);cursor=int(re.search(r'up_to\(\d+.into\(\)\),\s*(\d+)\.into',call)[1]);expect=[]
     for k,v,a,b in re.findall(r'LuaDescRefPathItem::(\w+)\(\s*('+string+r')\.to_string\(\)\s*\),\s*TextRange::at\((\d+)\.into\(\), (\d+)\.into',call):expect.append([k,decode(v),int(a),int(b)])
     assert expect;refs.append([name,srcText,cursor,expect]);kind='ReferencePath'
   if rel.startswith('lang/'):
    lang=path.parent.name.replace('vimscript','vim');code=decode(re.search(string,body)[0]);expected=[]
    if lang=='sql':expected=[x for x in re.findall(r'SqlTokenKind::Tk(\w+)',body) if x not in ['Whitespace','Eof']]
    lexer.append([lang,name,code,expected]);kind='EmbeddedExamples'
   if rel in ['markdown/test.rs','markdown_rst/test.rs']:
    clean=re.sub(r'(?m)^\s*//.*$','',body)
    for segment in clean.split('let code = ')[1:]:
     code,expected=[decode(x) for x in re.findall(string,segment)[:2]]
     offsets=[int(v) for v in re.findall(r'Some\((\d+)\)',segment)] or [None]
     for offset in offsets:markup.append([name,code,expected.strip(),offset,'Some("lua:obj"' in segment,'Some("lua"' in segment])
    kind='MarkupExamples'
   if kind=='review':
    if crate=='parser':
     if rel.startswith('grammar/') or rel=='syntax/node/lua/test.rs' or name.startswith('test_invalid_suffixed') or name=='test_parse_empty_file':kind='ParserRecoveryContracts'
     elif rel.startswith('text/') or rel in ('lexer/lua_doc_lexer.rs','syntax/node/token/test.rs'):kind='FrontendTextContracts'
     elif rel in ('parser/lua_parser.rs','syntax/node/doc/test.rs','syntax/node/test.rs','syntax/tree/test.rs'):kind='SyntaxAccessorContracts'
     if kind=='SyntaxAccessorContracts' and not re.search(r'assert(?:_eq|_ne)?!',body):kind='SyntaxAccessorContracts:upstream-smoke'
    if crate=='parser_desc' and rel=='util.rs':kind='EmbeddedContractTests.Lines'
    if crate=='formatter':
     if rel.startswith('diff/'):kind='FrontendTextContracts.Diff' if rel=='diff/test.rs' else 'FrontendTextContracts.HashVectors+BlobVector'
     elif rel=='formatter/range_format/test.rs':kind='FormatterRangeContracts'
     elif rel in ('formatter/layout/test.rs','formatter/render/test.rs'):kind='FrontendInventoryTests.'+('Layout' if 'layout' in rel else 'Render')
     elif rel in ('workspace.rs','formatter/test.rs','formatter/sequence.rs','printer/test.rs'):kind='FormatterWorkspaceContracts'+(':output-equivalent' if rel!='workspace.rs' else '')
   coverage[key]=kind
parser=root/'emmylua_parser/src';token_text=(parser/'syntax/node/token/test.rs').read_text(encoding='utf8');tokens=[]
for kind,id,code,want in re.findall(r'test_(float_|int_)?token_value!\(\s*(\w+),\s*('+string+r'),\s*('+string+r'|[\deE.+-]+)',token_text):tokens.append([id,kind or 'string',decode(code),decode(want) if not kind else want])
lex=[]
for part in (parser/'lexer/test.rs').read_text(encoding='utf8').split('#[test]')[1:]:
 code=decode(re.search(r'let text = ('+string+r')',part)[1]);features=re.findall(r'LuaFeatures::(\w+)',part);expected=[[k,int(a),int(b)] for k,a,b in re.findall(r'kind: (\w+), range: SourceRange \{ start_offset: (\d+), length: (\d+)',part)];lex.append([code,features,expected]);print(len(expected),len(code))
assert len(tokens)==len(re.findall(r'test_(?:float_|int_)?token_value!\(',token_text))==42
for key in coverage:
 if key.startswith('parser/lexer/test.rs:'):coverage[key]='LexerSnapshots'
for id,*_ in tokens:coverage['parser/syntax/node/token/test.rs:'+id]='TokenValues'
coverage['parser/grammar/doc/test.rs:test_comment_2']='commented-out'
print('macro cases',len(tokens))
for name,data in [('TokenValues',tokens),('LexerSnapshots',lex),('EmbeddedExamples',lexer),('MarkupExamples',markup),('DialectSnapshots',extra),('ReferencePaths',refs),('FrontendCoverage',coverage)]:
 (base/(name+'.json')).write_text(json.dumps(data,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
print(collections.Counter(coverage.values()),len(extra),len(refs))
