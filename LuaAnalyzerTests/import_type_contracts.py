"""Extract every assertion in semantic/type_check/test.rs; reject unhandled statements."""
import json, re, sys
from pathlib import Path
src=(Path(sys.argv[1])/'crates/emmylua_code_analysis/src/semantic/type_check/test.rs').read_text(encoding='utf8')
rows=[]
string=r'"(?:[^"\\]|\\.)*"'
raw=r'r#"((?:(?!"#).)*)"#'
functions=list(re.finditer(r'(?ms)^    #\[test\]\s*fn (\w+)\(\) \{(.*?)^    \}',src))
assert len(functions)==src.count('#[test]')
for fn in functions:
    name,body=fn.groups(); env={}; defs=[]; pos=0; num=0; std=False
    while pos<len(body):
        def take(pattern): return re.compile(pattern,re.S).match(body,pos)
        if m:=take(r'(?:\s+|//[^\n]*|[{}])+'): pass
        elif m:=take(r'let mut ws = VirtualWorkspace::(new(?:_with_init_std_lib)?)\(\);'): std=m[1]!='new'
        elif m:=take(r'ws\.def(?:_file)?\(\s*(?:"([^"]+)",\s*)?'+raw+r'\s*,?\s*\);'): defs.append([m[1] or 'definitions.lua',m[2]])
        elif m:=take(r'let (\w+) = ws\.(ty|expr_ty)\(('+string+r')\);'): env[m[1]]=[m[2],json.loads(m[3])]
        else:
            num+=1
            if m:=take(r'assert!\(\s*(!?)ws\.check_type\(&(\w+), &(\w+)\)(?:,\s*'+string+r')?\s*\);'):
                args=['check',env[m[2]],env[m[3]],not m[1]]
            elif m:=take(r'assert!\(\s*(!?)ws\.has_no_diagnostic\(\s*DiagnosticCode::(\w+),\s*'+raw+r'\s*,?\s*\)\s*\);'):
                code=re.sub(r'(?<!^)([A-Z])',r'-\1',m[2]).lower()
                args=['diagnostic',[code,m[3]],None,bool(m[1])]
            elif m:=take(r'assert_eq!\(ws\.expr_ty\(('+string+r')\), (?:LuaType::Unknown|ws\.ty\(('+string+r')\))\);'):
                args=['equal',['expr_ty',json.loads(m[1])],['ty',json.loads(m[2]) if m[2] else 'unknown'],True]
            else: raise ValueError((name,body[pos:pos+90]))
            rows.append([name+':'+str(num),std,defs.copy(),*args])
        pos=m.end()
    assert num==body.count('assert!(')+body.count('assert_eq!(') and num>0
out=Path(__file__).with_name('TypeCheckUpstream.json')
if out.exists():
    for old in json.loads(out.read_text(encoding='utf8')):
        if old not in rows: raise ValueError(old[0])
print(len(functions),len(rows),{kind:sum(r[3]==kind for r in rows) for kind in ['check','diagnostic','equal']})
out.write_text(json.dumps(rows,indent=2,ensure_ascii=False)+'\n',encoding='utf8')
