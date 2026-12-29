import json,pathlib,concurrent.futures,subprocess,tempfile,sys,collections
base=pathlib.Path(__file__).parent
dll=base.parent/'LuaAnalyzer/bin/Release/net11.0/publish/LuaAnalyzer.dll'
rows=json.loads((base/'FormatterUpstream.json').read_bytes())
def run(row):
 k=row['Kind'];name=row['Id']
 if k in ('Diff','Config'):return None
 with tempfile.TemporaryDirectory() as folder:
  cfg=pathlib.Path(folder)/'opts.toml';cfg.write_text(row['Options'],encoding='utf8')
  args=['dotnet',str(dll),'--format','--stdin','--rust-defaults','--config',str(cfg)]
  if name.startswith('statement_tests.test_short_function_'):args.append('--luajit')
  def fmt(text):return subprocess.check_output(args,input=text.encode(),cwd=folder,timeout=20).decode()
  try:
   s=row['Input'];a=fmt(s);e=row['Expected']
   if k=='Stable':e,a=a,fmt(a)
   if k=='Repeat':e,a=a,fmt(s)
   ok=bool(a) if k=='NonEmpty' else e in a if k=='Contains' else e==a
   if not ok:return name,repr(e)[:130],repr(a)[:130]
  except Exception as ex:return name,str(ex)
with concurrent.futures.ThreadPoolExecutor(5) as pool:errors=list(filter(None,pool.map(run,rows)))
print('CLI cases',sum(r['Kind'] not in ('Diff','Config') for r in rows),'differences',len(errors));print(errors[:6]);sys.exit(bool(errors))
