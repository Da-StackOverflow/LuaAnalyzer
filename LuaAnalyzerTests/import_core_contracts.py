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
def link(path,method,names):
    for name in names.split():
        assert inventory[path][name]=='unmapped',(path,name)
        inventory[path][name]=method
link('semantic/guard.rs','CoreIdentityTests.Branches','test_lazy_allocation test_fork_without_write test_recursive_detection test_parent_chain_detection test_memory_efficiency')
link('vfs/document.rs','CoreIdentityTests.Document','test_basic test_text_slice test_to_lsp_conversions test_file_name_and_uri test_document_lsp_range')
link('vfs/file_id.rs','CoreIdentityTests','test_file_id_serialization test_file_id_new_and_virtual test_infiled_new test_file_id_deserialization_error')
link('db_index/type/types/test.rs','CoreIdentityTests.DeepTypes','test_deep_contain_tpl_uses_iterative_walk test_deep_visit_type_uses_iterative_walk')
link('db_index/type/types/test.rs','CoreIdentityTests.UnionSlot','test_union_with_variadic_uses_result_slot_extraction')
link('compilation/test/flow.rs','CoreIdentityTests.LinearAssignments','test_large_linear_assignment_file_builds_semantic_model')
link('compilation/test/flow.rs','CoreIdentityTests.LargeArray','test_issue_1028_maxwellhome_like_large_array_builds_semantic_model')
vfs='vfs/collect_workspace_files.rs'
link(vfs,'PackageWorkspaceTests.RootIgnoreBoundary','library_is_indexed_even_when_root_is_globally_ignored global_ignore_globs_still_apply_to_libraries configured_workspace_root_is_indexed_even_when_parent_is_globally_ignored nested_global_ignore_dirs_still_apply_inside_library_roots package_is_indexed_even_when_parent_is_globally_ignored')
link(vfs,'PackageWorkspaceTests.ScopedFilters','library_specific_ignores_still_apply package_specific_ignores_still_apply')
link(vfs,'PackageWorkspaceTests.PackagePrefix','sibling_packages_under_shared_parent_only_index_configured_dirs')
module='db_index/module/test.rs'
link(module,'CoreModuleIndexTests.Paths','test_basic test_multi_workspace test_find_module')
link(module,'CoreModuleIndexTests.Nodes','test_find_module_node')
link(module,'CoreModuleIndexTests.Factorio','test_module_map_applies_to_factorio_require_paths')
link(module,'CoreModuleIndexTests.Merge','test_merge_visibility_treats_default_as_neutral_state test_return_visibility_uses_latest_explicit_state test_default_public_visibility_is_requireable_across_workspaces')
link(module,'CoreModuleIndexTests.Source','test_set_module_visibility test_module_visibility_source_has_higher_priority_than_return_visibility test_explicit_internal_can_narrow_public_default_visibility test_explicit_public_preserves_default_public_visibility')
link('compilation/test/module_test.rs','CoreModuleIndexTests.Source','test_module_no_require test_module_default_visibility test_module_internal')
link('compilation/test/module_test.rs','CoreModuleIndexTests.Annotation','test_module_annotation')
link(module,'WorkspaceTests.FuzzyLookupUsesSegmentsThenOrdinalName','test_require_fuzzy_match_honors_segment_boundaries test_require_fuzzy_match_prefers_shortest_prefix_independent_of_insert_order')
link(module,'WorkspaceTests.RewritePrioritySurvivesRemovalAndRestoration','test_module_map_keeps_configured_rule_order test_module_map_exact_match_has_priority_over_fuzzy_match test_remove_module')
link(module,'CoreEngineTests.VisibleCandidate','test_find_module_prefers_non_hidden_candidate_when_multiple_modules_share_name')
link(module,'PackageWorkspaceTests.SiblingPackageBoundary','test_sibling_packages_under_same_parent_keep_distinct_package_scopes')
for suffix in ('index_chain','call_chain','paren_chain','logical_chain','nested_blocks'):
    tests=inventory['compilation/analyzer/flow/bind_analyze/engine.rs']
    assert 'test_flow_bind_deep_'+suffix in tests
    tests['test_flow_bind_deep_'+suffix]='CoreEngineTests'
for name in ('test_basic','test_clear_file','test_file_path_to_uri','test_uri_to_file_path','test_relative_path','test_chinese_path'):
    assert name in inventory['vfs/file_uri_handler.rs']
    inventory['vfs/file_uri_handler.rs'][name]='CoreUriTests'
for method, names in {'Namespaces':'test_namespace test_using_namespace test_type_remove test_type_info test_find_type_decls_merges_namespace_using_and_bare_prefixes_in_order','MergedRemoval':'test_merged_type_decl_stays_indexed_until_last_location_removed','Scopes':'test_internal_type_ids_are_workspace_scoped_and_lookup_respects_workspace test_find_type_decl_prefers_local_then_internal_then_global test_find_type_decls_filters_internal_types_by_workspace','Identity':'test_internal_type_decl_id_serialization_roundtrip'}.items():link('db_index/type/test.rs','ScopedTypeIndexTests.'+method,names)
link(vfs,'PackageWorkspaceTests.IgnoredParentOfRoot','workspace_root_is_indexed_even_when_parent_is_globally_ignored')
link('semantic/visibility/test.rs','CoreTypeOperationTests.Visibility','type_decl_visibility_comes_from_type_flags_instead_of_standalone_visibility_tags std_workspace_types_are_visible_without_explicit_public remote_workspace_types_are_visible_without_explicit_public')
link('semantic/infer/narrow/mod.rs','CoreTypeOperationTests.Replay','test_replay_overlay_is_scoped_without_cache_seed')
link('db_index/type/basic_union.rs','CoreTypeOperationTests.BasicSet','test_basic_type_union')
link('db_index/type/type_ops/test.rs','CoreTypeOperationTests.Operations','test_custom_ops test_basic')
link('db_index/type/type_ops/test.rs','CoreTypeOperationTests.Callable','test_union_collapses_equivalent_callable_variants test_union_all_keeps_union_semantics')
for method,names in {'GenericMetadata':'test_generic_default_metadata_storage test_function_generic_default_metadata_storage test_generic_const_metadata_storage','Cycles':'test_missing_required_generic_param_does_not_complete_defaults test_generic_default_direct_cycle_materializes_unknown test_generic_default_indirect_cycle_materializes_unknown','ForwardDefault':'test_generic_default_can_reference_defaulted_generic_type test_generic_default_can_reference_later_defaulted_generic_type'}.items():link('compilation/test/generic_test.rs','CoreTypeOperationTests.'+method,names)
from core_sequence_import import parse_sequence
sequences=[]
for name in ('constructor_attribute_uses_builtin_defaults','constructor_attribute_supports_string_return_mode','field_accessor_defaults_to_camel_case','lsp_optimization_parses_known_codes','lsp_optimization_accepts_skip_table_fields_check_aliases'):
    tests=inventory['db_index/property/builtin_attribute.rs']
    assert tests[name]=='unmapped'
    tests[name]='CoreBuiltinAttributeTests'
for path,tests in inventory.items():
    if 'unmapped' not in tests.values():continue
    source=(root/path).read_text(encoding='utf8')
    for name,body in re.findall(r'(?ms)^    fn (\w+)\(\) \{(.*?)^    \}',source):
        if tests.get(name)!='unmapped':continue
        row=parse_sequence(body)
        if path=='compilation/test/flow.rs' and name.startswith('test_stacked_'):
            count=int(re.search(r'const STACKED_TYPE_GUARDS: usize = (\d+);',source)[1])
            guard=json.loads(re.search(r'let repeated_guards\s*=\s*(".*?")\s*\.repeat\(STACKED_TYPE_GUARDS\);',body)[1])
            block=re.search(r'let block = format!\(\s*r#"(.*?)"#',body,re.S)[1].format(repeated_guards=guard*count)
            result=re.search(r'assert_eq!\(ws.expr_ty\("(\w+)"\), ws.ty\("(\w+)"\)\);',body)
            if result:row=dict(std=False,actions=[['def',block],['expr_ty',result[1],result[2]]])
            elif 'assert!(ws.has_no_diagnostic(DiagnosticCode::AssignTypeMismatch, &block));' in body:row=dict(std=False,actions=[['def',block],['diagnostic',block,'assign-type-mismatch',False]])
        if not row:
            from core_special_import import special
            row=special(name,body)
        if row:
            sequences.append(dict(id=path+':'+name,**row)); tests[name]='CoreSequenceTests'
file=out/'CoreSequences.json'
if file.exists():
    for old in json.loads(file.read_text(encoding='utf8')):
        if old not in sequences:raise ValueError(old['id'])
file.write_text(json.dumps(sequences,ensure_ascii=False,indent=2)+'\n',encoding='utf8')
print(collections.Counter(a[0] for row in sequences for a in row['actions']))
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
