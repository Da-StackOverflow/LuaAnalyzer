"""One-time fixture import. Usage: python import_formatter_cases.py path/to/emmylua_formatter/src/test"""
import json, pathlib, re, sys, collections
root=pathlib.Path(sys.argv[1]); rows=[]
string=re.compile(r'r(#+)"(.*?)"\1|"(?:\\.|[^"\\])*"',re.S)
def literal(m): return m[2] if m[1] else json.loads(re.sub(r'\\\n\s*','',m[0]),strict=False)
def value(v):
    if '::' in v: return json.dumps(v.split('::')[-1])
    assert re.fullmatch('true|false|[0-9]+',v),v
    return v
for path in sorted(root.glob('*_tests.rs')):
    text=path.read_text(encoding='utf8')
    funcs=list(re.finditer(r'(?m)^    #\[test\]\s+fn (test_\w+)\(\)',text))
    for i,m in enumerate(funcs):
        f=text[m.end():funcs[i+1].start() if i+1<len(funcs) else len(text)]
        name=m[1]; line=text.count('\n',0,m.start())+2
        cfg={}; lits=list(string.finditer(f)); clean=string.sub('STR',f)
        clean=re.sub(r'//[^\n]*','',clean)
        for group,body in re.findall(r'(\w+):\s*(?:\w+::)*\w+Config\s*\{([^{}]*)\}',clean):
            for field in body.split(','):
                field=field.strip()
                if not field or field.startswith('..'): continue
                k,v=field.split(':',1);cfg[group+'.'+k]=value(v.strip())
        for k,v in re.findall(r'config\.(\w+\.\w+)\s*=\s*([^;]+);',clean): cfg[k]=value(v.strip())
        level=re.search(r'LuaLanguageLevel::(Lua\w+)',clean)
        if level: cfg['syntax.level']=json.dumps(level[1])
        kind='Exact'; a=b=''; opts='\n'.join(k+'='+v for k,v in cfg.items())
        macros=list(re.finditer(r'assert_format(?:_with_config)?!\(',f))
        if macros:
            for j,macro in enumerate(macros[1:],2):
                x,y=[literal(t).lstrip('\n') for t in list(string.finditer(f,macro.end()))[:2]]
                rows.append(dict(Id=path.stem+'.'+name+'#'+str(j),Line=line,Kind=kind,Input=x,Expected=y,Options=opts))
            pair=list(string.finditer(f,macros[0].end()))
            assert len(pair)>=2,name
            a,b=[literal(x).lstrip('\n') for x in pair[:2]]
            if 'with_config' in macros[0][0]: assert opts or 'LuaFormatConfig::default()' in f,name
        elif name=='test_structured_toml_deserialize': kind='Config';opts=literal(lits[0])
        elif 'settings_differing_from_default' in f: kind='Diff'
        elif 'let expected' in f:
            a,b=[literal(string.search(f,f.index('let '+x))) for x in ['input','expected']]
        else:
            a=literal(string.search(f,re.search(r'let input\s*=|text:\s*r#',f).start()))
            if 'trim_start_matches' in f: a=a.lstrip('\n')
            if 'result.contains' in f: kind='Contains';b=') == "hiho"'
            elif '!result.is_empty()' in f: kind='NonEmpty'
            elif 'let second' in f: kind='Stable'
            else:
                assert f.count('reformat_lua_code(&source, &config)')==2,name
                kind='Repeat'
        rows.append(dict(Id=path.stem+'.'+name,Line=line,Kind=kind,Input=a,Expected=b,Options=opts))
assert len(rows)==len({x['Id'] for x in rows}) and len({x['Id'].split('#')[0] for x in rows})==435
print(collections.Counter(r['Kind'] for r in rows))
pathlib.Path(__file__).with_name('FormatterUpstream.json').write_text(json.dumps(rows,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
