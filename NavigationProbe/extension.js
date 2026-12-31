'use strict';
const v=require('vscode');
const {performance}=require('node:perf_hooks');
const Client=require('./client');
let client,colors;
exports.deactivate=()=>client?.close();
exports.activate=async ctx=>{
  const {workspace:w,window:win,commands:cmd,languages:lang}=v;
  const out=win.createOutputChannel('LuaAnalyzer Probe',{log:true});
  const status=win.createStatusBarItem(v.StatusBarAlignment.Left,20);
  const use=(...items)=>ctx.subscriptions.push(...items);
  use(out,status,cmd.registerCommand('luaProbe.log',()=>out.show(true)));
  const log=s=>out.info(s);
  const supported=d=>d?.uri.scheme==='file' && /\.(lua|proto)$/i.test(d.fileName);
  const roots=()=> (w.workspaceFolders||[]).filter(x=>x.uri.scheme==='file').map(x=>({uri:x.uri.toString(),name:x.name}));
  let ready=false,starting=false;
  status.command='luaProbe.log';
  const show=()=>{if(supported(win.activeTextEditor?.document))status.show();else status.hide();};
  const blocked=()=>['tangzx.emmylua','local-luaanalyzer.lua-analyzer-colors'].filter(id=>v.extensions.getExtension(id));
  const fail=e=>{ready=false;status.text='Lua Probe: 离线';log(String(e));cmd.executeCommand('setContext','luaProbe.ready',false);};
  const ids=new Map();let next=0,run=0;
  const key=uri=>{const s=uri.fsPath.toLowerCase();if(!ids.has(s))ids.set(s,++next);return ids.get(s);};
  function open(d){
    if(!supported(d))return;
    log(`open doc=${key(d.uri)} lines=${d.lineCount}`);
    if(ready)client.notify('textDocument/didOpen',{textDocument:{uri:d.uri.toString(),languageId:d.languageId,version:d.version,text:d.getText()}});
    else if(!starting)start();
  }
  const pos=p=>({line:p.line,character:p.character});
  const range=r=>new v.Range(r.start.line,r.start.character,r.end.line,r.end.character);
  const args=(d,p)=>({textDocument:{uri:d.uri.toString()},position:pos(p)});
  async function lookup(d,p,token,tag){
    const version=d.version;
    const result=await client.call('textDocument/definition',args(d,p),token,tag);
    if(token?.isCancellationRequested||version!==d.version)return [];
    const hits=(Array.isArray(result)?result:result?[result]:[]).map(l=>new v.Location(v.Uri.parse(l.targetUri||l.uri),range(l.targetSelectionRange||l.range||l.targetRange)));
    log(`${tag} providerReturn count=${hits.length} target=${hits.length?key(hits[0].uri):'-'}`);
    return hits;
  }
  use(cmd.registerCommand('luaProbe.direct',async()=>{
    const ed=win.activeTextEditor;
    if(!ready||!supported(ed?.document)){win.showWarningMessage(status.text);return;}
    const tag=`direct:${++run} doc=${key(ed.document.uri)}`,t=performance.now();
    const mark=s=>log(`${tag} ${s} ${(performance.now()-t).toFixed(1)}ms`);
    mark('start');const hits=await lookup(ed.document,ed.selection.active,null,tag);
    if(win.activeTextEditor!==ed)return;
    if(!hits.length){mark('no target');return;}
    const hit=hits.length===1?hits[0]:(await win.showQuickPick(hits.map(h=>({label:w.asRelativePath(h.uri)+':'+(h.range.start.line+1),h}))))?.h;
    if(!hit||hit.uri.scheme!=='file')return;
    mark('beforeOpen');const doc=await w.openTextDocument(hit.uri);mark('afterOpen');
    await win.showTextDocument(doc,{selection:hit.range,preview:true});mark('afterShow');
  }));
  async function start(){
    if(starting)return;
    starting=true;
    const conflicts=blocked();
    if(conflicts.length){status.text='Lua Probe: 未隔离';status.tooltip='请在此工作区禁用 '+conflicts.join(', ');log(status.tooltip);show();return;}
    status.text='Lua Probe: 加载中';show();
    try{
      client=new Client(log,fail);
      const folders=roots();
      await client.call('initialize',{processId:process.pid,clientInfo:{name:'Visual Studio Code'},rootUri:folders[0]?.uri||null,workspaceFolders:folders,capabilities:{workspace:{workspaceFolders:true},textDocument:{hover:{contentFormat:['markdown','plaintext']},definition:{linkSupport:false}}}});
      client.notify('initialized',{});ready=true;
      for(const d of w.textDocuments)if(supported(d))open(d);
      const selector=['lua','proto'].map(ext=>({scheme:'file',pattern:`**/*.${ext}`}));
      use(lang.registerDefinitionProvider(selector,{provideDefinition:(d,p,token)=>lookup(d,p,token,`standard:${++run} doc=${key(d.uri)}`)}),
        lang.registerHoverProvider(selector,{async provideHover(d,p,token){
          const h=await client.call('textDocument/hover',args(d,p),token,`hover:${++run} doc=${key(d.uri)}`);
          if(!h||token.isCancellationRequested)return;
          const content=[].concat(h.contents).map(c=>typeof c==='string'?new v.MarkdownString(c):c.kind==='plaintext'?new v.MarkdownString().appendText(c.value):new v.MarkdownString(c.value));
          return new v.Hover(content,h.range?range(h.range):undefined);
        }}));
      colors=require('./colors')(v,client,supported,key,log);
      use(colors);
      await cmd.executeCommand('setContext','luaProbe.ready',true);
      status.text='Lua Probe: 就绪';status.tooltip='F12 标准跳转 / Ctrl+Alt+F12 直接跳转，点击查看计时';show();log('ready pid='+client.proc.pid);
    }catch(e){fail(e);await client?.close();}
  }
  use(w.onDidOpenTextDocument(open),w.onDidCloseTextDocument(d=>{
    if(ready&&supported(d)){log(`close doc=${key(d.uri)}`);client.notify('textDocument/didClose',{textDocument:{uri:d.uri.toString()}});}
  }),w.onDidChangeTextDocument(e=>{
    const d=e.document;if(ready&&supported(d)&&e.contentChanges.length)client.notify('textDocument/didChange',{textDocument:{uri:d.uri.toString(),version:d.version},contentChanges:[{text:d.getText()}]});
  }),w.onDidSaveTextDocument(d=>{if(ready&&supported(d))client.notify('textDocument/didSave',{textDocument:{uri:d.uri.toString()}});}),
  w.onDidChangeWorkspaceFolders(e=>{if(ready){const map=xs=>xs.map(x=>({uri:x.uri.toString(),name:x.name}));client.notify('workspace/didChangeWorkspaceFolders',{event:{added:map(e.added),removed:map(e.removed)}});}}),
  win.onDidChangeActiveTextEditor(e=>{show();if(supported(e?.document))log(`active doc=${key(e.document.uri)}`);}),
  win.onDidChangeVisibleTextEditors(es=>{for(const e of es)if(supported(e.document))log(`visible doc=${key(e.document.uri)}`);}));
  let tick=performance.now();const timer=setInterval(()=>{const now=performance.now();if(now-tick>300)log(`hostTimerLag ${(now-tick-100).toFixed(1)}ms`);tick=now;},100);
  use({dispose(){clearInterval(timer);}});
  if(w.textDocuments.some(supported))await start();
};
