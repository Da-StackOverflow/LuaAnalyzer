"""Import freshly generated Rust std_i18n output from an isolated workspace."""
import pathlib,sys,json,yaml
root=pathlib.Path(sys.argv[1])/'crates/emmylua_ls/std_i18n'
records={}
for path in sorted(root.rglob('meta.yaml')):
    data=yaml.safe_load(path.read_bytes())
    records[data['f']]={'meta':data,'translations':yaml.safe_load((path.parent/'zh_CN.yaml').read_bytes()) or {}}
assert len(records)==20 and sum(len(r['translations']) for r in records.values())==305
pathlib.Path(__file__).with_name('ToolLocales.json').write_text(json.dumps(records,ensure_ascii=False,indent=1)+'\n',encoding='utf8')
