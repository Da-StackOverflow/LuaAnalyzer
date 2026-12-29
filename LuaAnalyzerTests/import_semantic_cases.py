"""Import complete VirtualWorkspace tests without executing Rust."""
from pathlib import Path
import json, re, sys

base = Path(sys.argv[1]) / 'crates/emmylua_code_analysis/src/compilation/test'
setup = re.compile(r'#\[test\]\s*fn\s+(\w+)\s*\(\)\s*\{\s*let\s+mut\s+ws\s*=\s*VirtualWorkspace::new\(\);\s*ws\.def\(\s*r#"((?:(?!"#).)*)"#\s*,?\s*\);', re.S)
space = re.compile(r'(?:\s+|//[^\n]*)*')
call = r'ws\.(?:expr_ty|ty)\(\s*"[^"\\\n]+"\s*,?\s*\)'
primitive = {'Integer':'integer','String':'string','Number':'number','Boolean':'boolean','Nil':'nil','Unknown':'unknown','Any':'any','Never':'never','Table':'table','Function':'function'}
operand = rf'(?:{call}|LuaType::(?:{"|".join(primitive)})|\w+)'
let = re.compile(rf'let\s+(\w+)\s*=\s*({call})\s*;')
assertion = re.compile(rf'assert_eq!\(\s*({operand})\s*,\s*({operand})\s*,?\s*\)\s*(;?)')
atom = r'(?:integer|string|boolean|number|unknown|nil|any|never|table|function|[A-Z]\w*)(?:\[\])*'
type_name = re.compile(rf'{atom}(?:\s*\|\s*{atom})*')

def parse(source, pos):
    values, used, expected = {}, set(), []
    while True:
        pos = space.match(source,pos).end()
        if source.startswith('}',pos):
            return expected if used == values.keys() else None
        if m := let.match(source,pos):
            if m[1] in values: return None
            values[m[1]] = m[2]
            pos = m.end()
            continue
        m = assertion.match(source,pos)
        if not m: return None
        pair = {}
        for item in m.group(1,2):
            if item in values:
                used.add(item)
                item = values[item]
            if item.startswith('LuaType::'):
                pair['ty'] = primitive[item.split('::')[1]]
                continue
            if not item.startswith('ws.'): return None
            pair[item[3:item.index('(')]] = item.split('"')[1]
        if set(pair) != {'expr_ty','ty'}: return None
        name, ty = pair['expr_ty'], pair['ty']
        if not re.fullmatch(r"[A-Za-z_]\w*(?:\.\w+|\[(?:\d+|'[^'\n]*')\]|(?::\w+)?\([\w., ']*\))*",name) or not type_name.fullmatch(ty.removesuffix('?')): return None
        expected.append([name,ty])
        pos = m.end()
        if not m[3] and not source.startswith('}',space.match(source,pos).end()): return None

cases = []
generic = base.parents[1] / 'semantic/generic/test.rs'
for path in [*sorted(base.rglob('*.rs')),generic]:
    source = path.read_text(encoding='utf-8')
    # Equivalent Rust setup using a local raw string instead of an inline argument.
    source = re.sub(r'let\s+code\s*=\s*(r#"(?:(?!"#).)*"#)\s*;\s*ws\.def\(\s*code\s*\);',r'ws.def(\1);',source,flags=re.S)
    for m in setup.finditer(source):
        expected = parse(source,m.end())
        if path==generic and not expected:
            body=source[m.end():].split('\n    }',1)[0].strip()
            if re.fullmatch(r'let ty = ws\.expr_ty\("b"\);\s*assert_eq!\(ws\.humanize_type\(ty\), "a"\);',body):
                expected=[['b','a']]
            else:
                clean=re.sub(r'(?m)^\s*//[^\n]*','',body).strip()
                named=re.fullmatch(r'let expected = ws\.ty\("(Promise<integer>)"\);\s*assert_eq!\(ws\.expr_ty\("(\w+)"\), expected\);',clean)
                direct=re.fullmatch(r'assert_eq!\(ws\.expr_ty\("(\w+)"\), ws\.ty\("(Promise<integer>)"\)\);',clean)
                if named: expected=[[named[2],named[1]]]
                if direct: expected=[[direct[1],direct[2]]]
        if expected:
            cases.append(dict(id=('semantic/generic/test.rs' if path==generic else path.relative_to(base).as_posix())+':'+m[1],source=m[2],expected=expected))
index = {c['id']:c for c in cases}
if not cases or len(index) != len(cases): raise ValueError('Empty corpus or duplicate test id')
out = Path(__file__).with_name('SemanticUpstream.json')
old = json.loads(out.read_text(encoding='utf-8')) if out.exists() else []
for c in old:
    if index.get(c['id']) != c: raise ValueError('Baseline changed: '+c['id'])
print(len(cases),'functions;',sum(len(c['expected']) for c in cases),'assertions')
print([(c['id'],c['expected']) for c in cases if c not in old])
out.write_text(json.dumps(cases,ensure_ascii=False,indent=2)+'\n',encoding='utf-8')
