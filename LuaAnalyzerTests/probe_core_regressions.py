from probe_core_sequences import *
def run(files,config=None):
 with tempfile.TemporaryDirectory() as t:
  for name,text in files.items():(pathlib.Path(t)/(name+'.lua')).write_text(text,encoding='utf8')
  if config:(pathlib.Path(t)/'.emmyrc.json').write_text(json.dumps(config))
  data=json.loads(subprocess.check_output(['dotnet',str(dll),'--workspace-json','--workspace',t]))
  for f in data:
   if f['path'].endswith('use.lua'):print([(s['name'],s['type'],s['module']) for s in f['symbols']], [d['message'] for d in f['diagnostics'] if d['code']=='undefined-field'])
for imported in [False,True]:
 for second in [False,True]:
  factory="function() local A={kind=1,title=1} local B={kind='b',title='s'} local R=A if flag then R=B end return R end"
  api='local f='+("require('lib')" if imported else factory)+' local X=f() local Y=f() X.title=false return '+('Y' if second else 'X')
  run(dict(lib='return '+factory,api=api,use="local m=require('api') local result=m.title local kind=m.kind"))
run(dict(a='local a={} return a',db='---@module "a"\naaa={}',use='local t=aaa'))
run(dict(use='---@generic Super: string\n---@param super? `Super`\nlocal function declare(super)\n---@type table<string, string>\nlocal config\nlocal superClass=config[super]\nend'),{'diagnostics':{'enables':['undefined-field']}})
run(dict(use="local r=select('#',1,nil,'abc')\n---@generic T\n---@param ... T...\n---@return T...\nlocal function identity(...) end\nlocal a,b,c=identity(42,'text',true)"))
run(dict(use="local flag=false local x if flag then x=1 else x='s' end local result=x"))
run(dict(use="local function read(flag) if flag then return true,42 end return false,'error' end local ok,value=read(condition) if ok then return end local result=value"))
run(dict(use="local a={1,[3]='s'} for k,v in pairs(a) do result=v end"))
run(dict(use="local t={} if flag then t.x=1 else return end local result=t.x"))
r=next(r for r in json.loads((base/'SemanticUpstream.json').read_text(encoding='utf8')) if 'Outfit_t' in str(r));run(dict(lib=r['source'],use='local t=a'))
