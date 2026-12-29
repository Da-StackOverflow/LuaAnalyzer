import re,json

def special(name,body):
    n=name.removeprefix('test_')
    src=re.findall(r'r#"(.*?)"#',body,re.S)
    if not src:return
    s=src[0]
    actions=[['def',s]]
    row=dict(std='new_with_init_std_lib' in body,actions=actions)
    def eq(x,t):return ['expr_ty',x,t]
    def check(x,t):return ['assignable',x,t,True]
    cases={
        'branch_join_keeps_union_when_only_one_side_narrows':[eq('after_join','string|integer')],
        'enum_key_pairs':[eq('key','1|2|3|4')],
        'pairs_value_field_integer_keys':[eq('key_out','1|2|3'),eq('value_out','10|20|30')],
        'pairs_self_iterator_method_does_not_recurse':[['smoke','local k,v=key_out,value_out']],
        'issue_291_2':[eq('d','string|number')],
        'type_annotation_generic_constraint_is_not_default':[eq('Result','any')],
        'overload_self_generic_class_instance':[eq('a1','any'),['display','a2','A<unknown>'],['display','a3','A<string>']],
        'issue_318':[eq('c','"a"|"b"|"c"|nil')],
        'keyof':[eq('A','string|number')],
        'keyof_generic_instantiates_to_union':[['def','---@type B<A>\nKeyResult=nil'],eq('KeyResult','"one"|"three"|"two"')],
        'union_tuple':[eq('A','36|826')],
        'return_overload_partial_rows_preserve_return_docs_fallback':[check('status','boolean'),['display','status','boolean'],*[check('value',t) for t in ('integer|string','integer','string')]],
        'extends_conditional_generic_preserves_partial_instantiation':[['excludesDetailed','Value','foo: any'],['notType','Foo','any']],
        'plain_call_condition_keeps_inner_call_prefix_type':[['function','inner',''],['reset',''],['diagnostic',s,'call-non-callable',False]],
    }
    if n in cases:actions.extend(cases[n])
    elif n=='closure_return':actions.append(eq(src[1],'string[]'))
    elif n=='array_index':row['strictIndex']=False;actions.append(['diagnostic',src[1],'need-check-nil',False])
    elif n=='issue_594':row['runtime']='Lua5.1';actions[:]=[['diagnostic',s,'assign-type-mismatch',False]]
    elif n=='issue_464':actions[:]=[['diagnostic',x,'return-type-mismatch',i==0] for i,x in enumerate(src)]
    elif n=='issue_367':actions.extend([['notType','a','nil'],['def',src[1]],['display','b','table']])
    elif n=='unorder_analysis_2':actions[:]=[['file',s,'meta.lua'],['file',src[1],'options.lua'],['smoke','local x,y=vim.o,vim.o.a']]
    elif n=='unreachable_continue_loop_after_return_does_not_cycle':row['runtime']='LuaJIT2';actions[:]=[['smoke',s]]
    elif n.startswith('table_expr_key_'):actions.append(['integer','value',''])
    elif n.startswith('issue_1075_'):
        names='\n'.join(f'    ITEM_{i} = "Item {i}",' for i in range(256))
        actions[:]=[['file',s.format(names=names),'strings.lua'],['file',src[1],'skinsutils.lua'],check('Result','string?')]
    elif n.startswith('issue_1114_'):
        actions.clear()
        for init,assignment,count in re.findall(r'(r#".*?"#|"local value = .*?"),\s*"(value = .*?)",\s*(REPEATED_\w+),',body):
            actions.extend([['reset',''],['smoke',src[-1].format(init=init[3:-2] if init.startswith('r') else json.loads(init),repeated_assignments=(assignment+'\n')*(128 if 'VARIANT' in count else 512))]])
        assert len(actions)==10
    elif 'let block = format!' in body:
        args={}
        for key,text,count in re.findall(r'let (\w+)\s*=\s*(".*?")\s*\.repeat\((.*?)\);',body):
            args[key]=json.loads(text)*(512 if 'ASSIGNMENT' in count else 90 if '/ 2' in count else 180)
        if '{repeated_groups}' in s or '{repeated_calls}' in s:
            key='repeated_groups' if '{repeated_groups}' in s else 'repeated_calls'
            fmt=json.loads(re.search(r'format!\(\s*(".*?")\s*\)',body)[1]);args[key]=''.join(fmt.format(i=i) for i in (range(2048) if key=='repeated_groups' else range(2,31)))
        block=s.format(**args);actions[:]=[['smoke',block]]
        if 'after_guard_ty' in body:actions.extend([['contains','after_guard',v,v!='string'] for v in ('false','integer','string')])
        elif 'after_assign' in body:actions.append(['display','after_assign','Pattern'])
        elif m:=re.search(r'assert_eq!\(ws.expr_ty\("(\w+)"\), ws.ty\("(.*?)"\)\)',body):actions.append(eq(*m.groups()))
        else:assert body.count('assert')==1,name
    elif 'last_name_expr_type' in body:
        key=re.search(r'last_name_expr_type\(&ws, file_id, "(\w+)"',body)[1];actions[:]=[['last',s,key,'integer' if key=='index' else 'MyClass' if 'contains(' in body else 'nil']]
    elif n.startswith('decl_initializer_assert_'):actions[:]=[['localType',s,'_v3','string']]
    elif n=='type_narrow':actions[:]=[['localType',s,'A','T']]
    elif n=='issue_234':actions[:]=[['signature',s,'GG.fun','76']]
    elif n=='field_doc_function':actions.append(['parameter','A','a','string|number'])
    elif n.startswith('member_origin_owner_'):actions[:]=[['origin',s,'fn']]
    else:return
    return row
