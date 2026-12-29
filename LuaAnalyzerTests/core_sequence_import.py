import re,json
# Restricted grammar: consume every statement; never retain only the passing half of a test.
string=r'(?:r#"(?:(?!"#).)*"#|"(?:[^"\\]|\\.)*")'
def decode(s):return s[3:-2] if s.startswith('r#') else json.loads(s)
def parse_sequence(body):
    body=re.sub(r'\A(?:\s+|//[^\n]*)*','',body)
    body=re.sub(r'let files = vec!\[(.*?)\];\s*ws\.def_files\(files\);',r'ws.def_files(vec![\1]);',body,flags=re.S)
    start=re.match(r'\s*let mut ws\s*=\s*VirtualWorkspace::(new(?:_with_init_std_lib)?)\(\);',body)
    if not start:
        loop=re.fullmatch(r'\s*for code in \[\s*((?:'+string+r'\s*,\s*)+)\]\s*\{\s*assert_inferred_return_without_nil\(code\);\s*\}\s*',body,re.S)
        one=re.fullmatch(r'\s*assert_inferred_return_without_nil\(\s*('+string+r')\s*,?\s*\);\s*',body,re.S)
        if not (loop or one):return
        steps=[]
        for src in re.findall(string,(loop or one)[1],re.S):
            steps.extend([['reset',''],['def',decode(src)],['assignable','result','integer',True],['assignable','result','nil',False]])
        return dict(std=False,actions=steps)
    env={};actions=[];i=start.end();count=0;scopes=[]
    file_pair=r'\(\s*('+string+r')\s*,\s*('+string+r')\s*,?\s*\)'
    def value(s):
        s=s.strip()
        if s in env:return env[s]
        if re.fullmatch(string,s,re.S):return ('text',decode(s))
        m=re.fullmatch(r'LuaType::(Integer|String|Boolean|Number|Table|Any|Unknown|Nil|Never|Function)',s)
        if m:return ('ty',m[1].lower())
        if m:=re.fullmatch(r'LuaType::IntegerConst\((-?\d+)\)',s):return ('ty',m[1])
        if m:=re.fullmatch(r'LuaType::StringConst\(SmolStr::new\(('+string+r')\)\.into\(\)\)',s):return ('ty',json.dumps(decode(m[1])))
        if m:=re.fullmatch(r'LuaType::from_vec\(vec!\[(.*?)\]\)',s,re.S):
            items=[value(x) for x in m[1].split(',') if x.strip()]
            if items and all(x and x[0]=='ty' for x in items):return ('ty','|'.join(x[1] for x in items))
        m=re.fullmatch(r'ws\.(expr_ty|ty|humanize_type|humanize_type_detailed)\(\s*(.*?)\s*,?\s*\)',s,re.S)
        if not m:return
        arg=value(m[2]);
        if not arg:return
        if m[1]=='humanize_type_detailed':return ('detailed',arg[1]) if arg[0]=='expr_ty' else None
        if m[1]=='humanize_type':
            if arg[0]=='ty':return ('bound',arg[1])
            return ('display',arg[1]) if arg[0]=='expr_ty' else None
        if arg[0]=='text':return (m[1],arg[1])
    while i<len(body):
        i=re.compile(r'(?:\s+|//[^\n]*)*').match(body,i).end()
        if i==len(body):break
        if body[i]=='{':scopes.append(env.copy());i+=1;continue
        if body[i]=='}' and scopes:env=scopes.pop();i+=1;continue
        def read(p):return re.compile(p,re.S).match(body,i)
        if m:=read(r'ws\.def_file'+file_pair+r'\s*;'):
            if count:return
            actions.append(['file',decode(m[2]),decode(m[1])]);i=m.end();continue
        if m:=read(r'ws\.def_files\(\s*vec!\[\s*((?:'+file_pair+r'\s*,?\s*)+)\]\s*,?\s*\);'):
            if count:return
            for path,src in re.findall(file_pair,m[1],re.S):actions.append(['file',decode(src),decode(path)])
            i=m.end();continue
        if m:=read(r'let (\w+)\s*=\s*((?:'+string+r'|[^;"\n])+?)\s*;'):
            item=value(m[2]);
            if not item:return
            env[m[1]]=item
        elif m:=read(r'ws\.def\(\s*('+string+r'|\w+)\s*,?\s*\);'):
            arg=value(m[1]);
            if not arg or arg[0]!='text':return
            env={k:v for k,v in env.items() if v[0]=='text'}
            actions.append(['def',arg[1]])
        elif m:=read(r'assert!\(\s*(!?)ws\.check_type\(\s*&(\w+),\s*&(\w+)\s*\)\s*\)\s*;'):
            left,right=value(m[2]),value(m[3])
            if not left or not right or (left[0],right[0])!=('expr_ty','ty'):return
            actions.append(['assignable',left[1],right[1],not m[1]]);count+=1
        elif m:=read(r'assert!\(\s*(!?)ws\.has_no_diagnostic\(\s*(?:crate::)?DiagnosticCode::(\w+),\s*('+string+r'|\w+)\s*,?\s*\)\s*,?\s*\)\s*;?'):
            arg=value(m[3])
            if not arg or arg[0]!='text':return
            actions.append(['diagnostic',arg[1],re.sub(r'(?<!^)(?=[A-Z])','-',m[2]).lower(),bool(m[1])]);count+=1
        elif m:=read(r'ws\.has_no_diagnostic\(\s*DiagnosticCode::\w+,\s*('+string+r')\s*,?\s*\);'):
            actions.append(['smoke',decode(m[1])]);count+=1
        elif m:=read(r'assert!\(\s*(!?)(.*?)\.contains\(('+string+r')\)\s*\);'):
            arg=value(m[2]);
            if not arg or arg[0]!='display':return
            actions.append(['contains',arg[1],decode(m[3]),not m[1]]);count+=1
        elif m:=read(r'assert_ne!\(ws\.expr_ty\(('+string+r')\),\s*ws\.ty\(('+string+r')\)\);'):
            actions.append(['notType',decode(m[1]),decode(m[2])]);count+=1
        elif m:=read(r'assert_eq!\(\s*((?:'+string+r'|[^;"])+?)\s*\)\s*(?:;|(?=$|\}))'):
            pairs=[]
            for split in re.finditer(',',m[1]):
                a=value(m[1][:split.start()]);b=value(m[1][split.end():].strip().removesuffix(','))
                if not a or not b:continue
                if a[0] in ('text','ty','bound'):a,b=b,a
                if a[0]==b[0]=='expr_ty':pairs.append(['same',a[1],b[1]])
                if (a[0],b[0])==('display','bound'):pairs.append(['bound',a[1],b[1]])
                if (a[0],b[0]) in [('display','text'),('detailed','text'),('expr_ty','ty')]:pairs.append([a[0],a[1],b[1]])
            if len(pairs)!=1:return
            actions.extend(pairs);count+=1
        else:return
        i=m.end()
    if count and not scopes:return dict(std=start[1]!='new',actions=actions)
