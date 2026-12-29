"""Development probe for the isolated Windows distribution. Does not run xUnit."""
import sys,subprocess,pathlib,tempfile,time,os,shutil,json,zipfile
P=pathlib.Path
base=P(__file__).resolve().parents[1]/'LuaAnalyzer/bin'
with tempfile.TemporaryDirectory(prefix='Lua delivery ') as folder:
    t=P(folder); env=os.environ.copy(); work=t/'source';work.mkdir()
    if '--build' in sys.argv:cmd=['dotnet',base/'Release/net11.0/LuaAnalyzer.dll']
    else:
        exe=t/'LuaAnalyzer.exe';shutil.copyfile(base/'Delivery/win-x64/LuaAnalyzer.exe',exe);cmd=[exe]
        env.update(PATH=str(P(os.environ['SYSTEMROOT'])/'System32'),DOTNET_ROOT=str(t/'absent'),DOTNET_MULTILEVEL_LOOKUP='0',DOTNET_BUNDLE_EXTRACT_BASE_DIR=str(t/'runtime'))
    def run(*args,expected=0,data=None):
        start=time.monotonic();p=subprocess.run([*cmd,*args],cwd=t,env=env,input=data,capture_output=True,timeout=120)
        print(args[0],round(time.monotonic()-start,3),p.returncode,len(p.stdout),flush=True)
        assert p.returncode==expected,(p.stderr[:1100],p.stdout[:200]);return p.stdout
    src=work/'long.lua'
    src.write_text('local x=1'+'+1'*5000)
    x=json.loads(run('--workspace-json','--workspace',work))[0]['symbols'];print(str(x)[:180]);assert any(i['name']=='x' and i['type']=='integer' for i in x)
    src.write_text('local x='+'('*30000+'1'+')'*30000);assert b'syntax-error' in run('--check',src,expected=1)
    for code in ['local x=1'+' and 1'*5000,'local function f() return f end\nlocal x=f'+'()'*5000,'local a={}\nlocal x=a'+'.a'*5000]:
        src.write_text(code);row=json.loads(run('--workspace-json','--workspace',work))[0]
        assert any(s['name']=='x' for s in row['symbols']) and not any(d['code']=='syntax-error' for d in row['diagnostics'])
    if '--short' in sys.argv:sys.exit()
    src.write_text('--- **Hello**\n---@class Box\nlocal Box={}\nreturn Box\n');run('emmylua_doc_cli',src,'-o','docs');assert '<strong>Hello</strong>' in (t/'docs/class/Box.html').read_text(encoding='utf8')
    assert json.loads(run('schema_json_gen'))['properties'];run('std_i18n',work,t/'locales');assert (t/'locales/long/meta.yaml').exists()
    assert run('--format','--stdin','--stdin-filename','x.lua',data=b'local x=1\n').strip()==b'local x = 1'
    def frame(id,method,params):
        obj=dict(jsonrpc='2.0',method=method,params=params)
        if id:obj['id']=id
        raw=json.dumps(obj).encode();return ('Content-Length: %d\r\n\r\n'%len(raw)).encode()+raw
    payload=frame(1,'initialize',{'capabilities':{}})+frame(None,'initialized',{})+frame(2,'shutdown',None)+frame(None,'exit',None)
    raw=run('--lsp',data=payload);assert b'capabilities' in raw and b'"id":2' in raw
    for n in (500,2000):
        for i in range(n):(work/f'm{i}.lua').write_text('return 1' if not i else f"local n=require('m{i-1}')\nreturn n+1\n")
        rows=json.loads(run('--workspace-json','--workspace',work));assert len(rows)==n+1
        last=next(x for x in rows if P(x['path']).name==f'm{n-1}.lua');assert last['symbols'][0]['type']=='integer',last
        count=sum(len(x['diagnostics']) for x in rows)
        print('workspace',n+1,'diagnostics',count);assert count==0
    print('PASS')
