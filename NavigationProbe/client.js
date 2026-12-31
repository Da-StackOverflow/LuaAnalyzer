'use strict';
const {spawn}=require('node:child_process');
const {performance}=require('node:perf_hooks');
const exe='D:/CSharp/LuaAnalyzer/LuaAnalyzer/bin/Delivery/win-x64/LuaAnalyzer.exe';
class Client {
  constructor(log,stop){
    const p=this.proc=spawn(exe,[],{windowsHide:true,stdio:'pipe'});
    this.log=log; this.pending=new Map(); this.seq=0;
    const fail=e=>{
      if(this.dead)return;
      this.dead=true;
      for(const task of this.pending.values()) task.finish(e);
      if(!this.closing){p.kill();stop(e);}
    };
    p.on('error',fail); p.stdin.on('error',fail);p.on('exit',code=>fail(Error('Analyzer exit '+code)));
    p.stderr.on('data',()=>log('Analyzer stderr received'));
    let buf=Buffer.alloc(0),length=null;
    p.stdout.on('data',chunk=>{
      try{
        buf=buf.length?Buffer.concat([buf,chunk]):chunk;
        for(;;){
          if(length===null){
            const end=buf.indexOf('\r\n\r\n');if(end<0)return;
            const header=buf.toString('ascii',0,end).match(/Content-Length:\s*(\d+)/i);
            if(!header)throw Error('Invalid LSP header');
            length=Number(header[1]);buf=buf.subarray(end+4);
          }
          if(buf.length<length)return;
          const m=JSON.parse(buf.toString('utf8',0,length));buf=buf.subarray(length);length=null;
          if(m.method){
            if(m.id!=null)this.write({id:m.id,error:{code:-32601,message:'Unsupported client method'}});
          }else this.pending.get(m.id)?.finish(m.error?Error(m.error.message):null,m.result);
        }
      }catch(e){fail(e);}
    });
    log('spawn pid='+p.pid);
  }
  write(msg){
    if(this.dead)return;
    const body=Buffer.from(JSON.stringify({jsonrpc:'2.0',...msg}));
    this.proc.stdin.write(Buffer.concat([Buffer.from(`Content-Length: ${body.length}\r\n\r\n`),body]));
  }
  notify(method,params){this.write({method,params});}
  call(method,params,token,tag=''){
    if(this.dead)return Promise.reject(Error('Analyzer offline'));
    if(token?.isCancellationRequested)return Promise.resolve(null);
    if(method==='textDocument/definition'||method==='textDocument/hover')this.onNavigation?.();
    const id=++this.seq,start=performance.now();this.log(`${tag} #${id} ${method} send`);
    return new Promise((resolve,reject)=>{
      let sub;
      const finish=(error,value)=>{
        if(!this.pending.delete(id))return;
        clearTimeout(timer);sub?.dispose();
        this.log(`${tag} #${id} ${method} ${error?'error':token?.isCancellationRequested?'cancel':'reply'} ${(performance.now()-start).toFixed(1)}ms`);
        if(error)reject(error);else resolve(value);
      };
      const cancel=()=>this.notify('$/cancelRequest',{id});
      const timer=setTimeout(()=>{cancel();finish(Error(method+' timeout'));},method==='initialize'?180000:method==='shutdown'?1200:30000);
      this.pending.set(id,{finish});this.write({id,method,params});
      sub=token?.onCancellationRequested(()=>{cancel();finish(null,null);});
    });
  }
  async close(){
    if(this.dead||this.closing)return;
    this.closing=true;
    try{await this.call('shutdown',null);this.notify('exit');this.proc.stdin.end();}catch{this.proc.kill();}
    setTimeout(()=>{if(!this.dead)this.proc.kill();},1500).unref();
  }
}
module.exports=Client;
