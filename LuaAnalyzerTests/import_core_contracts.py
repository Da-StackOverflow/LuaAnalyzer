"""Extract complete display contracts and track uncovered Rust tests independently of pass status."""
from pathlib import Path
import re,json,sys,collections
root=Path(sys.argv[1])/'crates/emmylua_code_analysis/src'
out=Path(__file__).parent
known={c['id'] for c in json.loads((out/'SemanticUpstream.json').read_text(encoding='utf8'))}
rows=[]; inventory={}; diagnostics=[]

def diagnostic_contract(body):
    start=re.match(r'\s*let mut ws\s*=\s*VirtualWorkspace::new\(\);',body)
    if not start:return
    pattern=re.compile(r'\s*assert!\(\s*(!?)ws\.has_no_diagnostic\(\s*DiagnosticCode::(\w+),\s*r#"(.*?)"#\s*,?\s*\)\s*\);',re.S)
    pos=start.end(); checks=[]
    while body[pos:].strip():
        comment=re.match(r'\s*//[^\n]*',body[pos:])
        if comment:pos+=comment.end();continue
        m=pattern.match(body,pos)
        if not m:return
        code=re.sub(r'(?<!^)(?=[A-Z])','-',m[2]).lower()
        checks.append([code,m[3],bool(m[1])]);pos=m.end()
    return checks
def parse(body):
    head=re.match(r'\s*let mut ws = VirtualWorkspace::new\(\);\s*ws.def\(\s*r#"(.*?)"#\s*,?\s*\);',body,re.S)
    if not head:return
    source=head[1]; rest=re.sub(r'(?m)^\s*//.*$','',body[head.end():]); variables={};expected=[]
    def val(text):
        text=text.strip()
        if text in variables:return variables[text]
        m=re.fullmatch(r'ws\.expr_ty\("(\w+)"\)',text)
        if m:return ('expr',m[1])
        m=re.fullmatch(r'ws\.humanize_type\((.+)\)',text)
        if m:
            arg=val(m[1]);return ('display',arg[1]) if arg and arg[0]=='expr' else None
        if re.fullmatch(r'"(?:[^"\\]|\\.)*"',text):return ('literal',json.loads(text))
    for line in rest.split(';'):
        line=line.strip()
        if not line:continue
        m=re.fullmatch(r'let (\w+)\s*=\s*(.*)',line,re.S)
        if m:
            value=val(m[2]);
            if not value:return
            variables[m[1]]=value;continue
        m=re.fullmatch(r'assert_eq!\(\s*([^,]+),\s*(.*?)\s*,?\s*\)',line,re.S)
        if not m:return
        a,b=val(m[1]),val(m[2]);
        if not a or not b or a[0]!='display' or b[0]!='literal':return
        expected.append([a[1],b[1]])
    if expected and len(expected)==rest.count('assert_eq!'):return source,expected
for folder in ['compilation','semantic','db_index','vfs']:
 for f in sorted((root/folder).rglob('*.rs')):
    path=f.relative_to(root).as_posix();text=f.read_text(encoding='utf8');names=re.findall(r'(?m)^\s*#\[test\]\s*(?:#\[.*?\]\s*)*fn\s+(\w+)',text)
    inventory[path]={name:'unmapped' for name in names}
    for name in names:
        if path.removeprefix('compilation/test/')+':'+name in known:inventory[path][name]='SemanticUpstream'
    for name,body in re.findall(r'(?ms)^    fn (test_\w+)\(\) \{(.*?)^    \}',text):
        if name not in inventory[path] or inventory[path][name]!='unmapped':continue
        checks=diagnostic_contract(body)
        if checks:
            diagnostics.append(dict(id=path+':'+name,checks=checks));inventory[path][name]='CoreDiagnosticContracts';continue
        case=parse(body)
        if case:
            rows.append(dict(id=path+':'+name,source=case[0],expected=case[1]));inventory[path][name]='CoreDisplay'
    if path in ('semantic/infer/test.rs','semantic/type_check/test.rs','db_index/dependency/file_dependency_relation.rs','semantic/infer/engine.rs','semantic/infer/infer_call/mod.rs'):
        for name in names:
            if inventory[path][name]=='unmapped': inventory[path][name]={'semantic/infer/test.rs':'InferContractTests','semantic/type_check/test.rs':'TypeContractTests','db_index/dependency/file_dependency_relation.rs':'CoreDependencyTests'}.get(path,'CoreEngineTests')
for suffix in ('index_chain','call_chain','paren_chain','logical_chain','nested_blocks'):
    tests=inventory['compilation/analyzer/flow/bind_analyze/engine.rs']
    assert 'test_flow_bind_deep_'+suffix in tests
    tests['test_flow_bind_deep_'+suffix]='CoreEngineTests'
for name in ('test_basic','test_clear_file','test_file_path_to_uri','test_uri_to_file_path','test_relative_path','test_chinese_path'):
    assert name in inventory['vfs/file_uri_handler.rs']
    inventory['vfs/file_uri_handler.rs'][name]='CoreUriTests'
file=out/'CoreDiagnosticContracts.json'
if file.exists():
    for old in json.loads(file.read_text(encoding='utf8')):
        if old not in diagnostics:raise ValueError(old['id'])
file.write_text(json.dumps(diagnostics,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
print(collections.Counter(c[0] for row in diagnostics for c in row['checks']))
file=out/'CoreDisplay.json'
if file.exists():
    for old in json.loads(file.read_text(encoding='utf8')):
        if old not in rows:raise ValueError(old['id'])
file.write_text(json.dumps(rows,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
(out/'CoreCoverage.json').write_text(json.dumps(inventory,indent=2)+'\n',encoding='utf8')
print(len(inventory),collections.Counter(v for tests in inventory.values() for v in tests.values()),sum(len(r['expected']) for r in rows))
