import {spawn,execFileSync} from 'node:child_process';
import {createInterface} from 'node:readline';
import {once} from 'node:events';
import {randomUUID} from 'node:crypto';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {pathToFileURL} from 'node:url';
import {createServer} from 'node:http';
import {setTimeout as sleep} from 'node:timers/promises';

const root=process.env.SKY_BENCH_ROOT??join(tmpdir(),'sky-research-01a2c179');
const bin=join(root,'bin-check'), mars=join(process.env.LOCALAPPDATA,'Programs','OpenSkydive');
const app='SkyBenchWindow.exe';
const live=process.argv.includes('--live');
const cancelTest=process.argv.includes('--cancel');
const rounds=live?3:5;
async function decide(round) {
  const tasks=['请把测试计数增加一次','在两个按钮里选择累加一次，保留已有结果','计数器加一，不要清零'];
  const options=round===2?['Count sample','Reset sample']:['Reset sample','Count sample'];
  const req=await fetch('https://api.deepseek.com/chat/completions',{
    method:'POST',redirect:'error',signal:AbortSignal.timeout(7000),
    headers:{Authorization:'Bearer '+process.env.DEEPSEEK_API_KEY,'Content-Type':'application/json'},
    body:JSON.stringify({model:'deepseek-flash',thinking:{type:'disabled'},temperature:0,max_tokens:24,
      messages:[{role:'system',content:'根据任务选择一个按钮。只输出按钮原名，不要额外标点。'},
        {role:'user',content:tasks[round-1]+'。按钮选项：'+options.join(' / ')}]})
  });
  if(!req.ok)throw Error('DeepSeek HTTP '+req.status);
  const selected=(await req.json()).choices[0].message.content.trim();
  if(selected!=='Count sample')throw Error('rejected selection');
  return selected;
}
const env=Object.fromEntries(['SystemRoot','TEMP','TMP','PATH','USERPROFILE','LOCALAPPDATA','APPDATA','PROGRAMFILES','ProgramData','COMSPEC','PATHEXT'].map(k=>[k,process.env[k]]));
const running=new Set();
function launch(file,args=[],extra={}){
  const proc=spawn(file,args,{env:{...env,...extra},windowsHide:true,stdio:['pipe','pipe','inherit']});
  running.add(proc);
  proc.stdin.on('error',e=>{if(e.code!=='EPIPE')throw e});
  proc.once('exit',()=>running.delete(proc));
  const iter=createInterface({input:proc.stdout})[Symbol.asyncIterator]();
  proc.line=async()=>{
    const timer=setTimeout(()=>proc.kill(),16000);
    try{const r=await iter.next();if(r.done)throw Error('child exited: '+file);return r.value;}
    finally{clearTimeout(timer);}
  };
  return proc;
}

async function test(name){
  if(execFileSync('tasklist.exe',['/FI','IMAGENAME eq '+app],{windowsHide:true,env}).toString().includes(app))throw Error('Another fixture is open');
  const id=randomUUID(), title='SkyBench '+id;
  const window=launch(join(import.meta.dirname,'fixture','bin','Release','net10.0-windows',app),[id],{SKY_DIAG:process.env.SKY_DEBUG});
  const {hwnd}=JSON.parse(await window.line());
  let api,engine,click,server;
  try{
    if(name==='Mars'){
      const {NativeClient}=await import(pathToFileURL(join(mars,'service','src','executor','native','client.js')));
      const path='\\\\.\\pipe\\openskydive-native-bench-'+id;
      engine=launch(join(mars,'openskydive-native.exe'),[],{OPENSKYDIVE_NATIVE_SOCK:path});
      api=new NativeClient({path});
      await sleep(900);
      if(process.env.SKY_DEBUG)console.error('expected pid',window.pid);
      click=async()=>{
        const view=await api.call('ax',{app,bind:{window:hwnd,pid:window.pid}});
        if(view.bound?.pid!==window.pid||view.bound.window!==hwnd||!view.text.includes(title))throw Error('wrong binding');
        const target=view.text.match(/^\s*(\d+)\s+button\s+Count sample/im);
        if(!target)throw Error('button missing');
        const result=await api.call('click',{app,target:Number(target[1]),bind:view.bound});
        if(process.env.SKY_DEBUG)console.error(view.text,result);
      };
    }else if(name==='ThinkFlow'){
      engine=launch(join(bin,'think','bridge','runtime','python.exe'),['-I','-B',join(import.meta.dirname,'think-window.py'),title]);
      if(await engine.line()!=='ready')throw Error('driver not ready');
      click=async()=>{engine.stdin.write('go\n'); if(await engine.line()!=='ok')throw Error('input failed');};
    }else if(name==='Freefall'){
      // The Windows CLI only sees the dedicated app. A loopback planner uses the private UIA list.
      let issued=false;
      server=createServer(async(req,res)=>{
        const chunks=[];
        for await (const data of req)chunks.push(data);
        const msg=JSON.parse(Buffer.concat(chunks)).messages;
        const prompt=msg.filter(m=>m.role==='user').flatMap(m=>Array.isArray(m.content)?m.content.map(p=>p.text||''):[m.content]).join('\n');
        const line=prompt.split('\n').find(l=>l.includes('Count sample')&&/#\d{1,4}\b/.test(l));
        if(process.env.SKY_DEBUG&&!line)console.error(prompt.split('\n').filter(l=>l.includes('sample')).map(l=>l.slice(0,120)));
        const index=line?.match(/#(\d+)/)?.[1];
        if(process.env.SKY_DEBUG)console.error('sample row',line?.slice(0,180),'issued',issued);
        if(!index&&!issued)console.error('UIA target not available');
        const content=issued?'done "ok"\n':index?'press #'+index+'\n':'done "no target"\n';
        if(index)issued=true;
        res.writeHead(200,{'Content-Type':'text/event-stream'});
        res.end('data: '+JSON.stringify({choices:[{index:0,delta:{content},finish_reason:'stop'}]})+'\n\ndata: [DONE]\n\n');
      });
      server.listen(0,'127.0.0.1');
      await once(server,'listening');
      const folder=join(bin,'ffup','PFiles64','Freefall','bin');
      const opts={USERPROFILE:join(bin,'ffup'),HOME:join(bin,'ffup'),DEEPSEEK_API_KEY:'local-only', FREEFALL_DEEPSEEK_BASE_URL:'http://127.0.0.1:'+server.address().port,
        FREEFALL_OWNER_TOKEN:randomUUID().replaceAll('-',''),FREEFALL_OWNER_BRAIN:'ws://127.0.0.1:18763/v1/session'};
      engine=launch(join(folder,'freefall-brain.exe'),['--port','18763','--provider','deepseek:deepseek-flash','--decider','local','--only-named-hosted'],opts);
      await sleep(2300);
      if(engine.exitCode!==null)throw Error('brain not running');
      click=async()=>{
        issued=false;
        const c=launch(join(folder,'freefall-windows.exe'),['--brain',opts.FREEFALL_OWNER_BRAIN,'--private','SkyBenchWindow','--mode','background','--yes','--text','Press the Count sample button once','--seconds','9'],opts);
        c.stdout.on('data',b=>{if(process.env.SKY_DEBUG)console.error(b.toString().slice(0,300));});
        const [code]=await once(c,'exit');
        if(code!==0)throw Error('CLI exit '+code);
        if(!issued)throw Error('No actionable UIA element');
      };
    }else throw Error('unknown test');
    if(cancelTest){
      // Introduce a queue with a second step waiting for its precondition.
      // Do not assume that aborting can undo input a driver has already received.
      const stop=new AbortController();
      const event=window.line();
      await click();
      const first=JSON.parse(await event);
      if(first.count!==1)throw Error('wrong first click');
      const next=sleep(250,undefined,{signal:stop.signal}).then(click);
      const start=performance.now();
      stop.abort();
      await next.catch(e=>{if(e.name!=='AbortError')throw e;});
      const cancelMs=performance.now()-start;
      await sleep(450);
      const readback=window.line();
      window.stdin.end('verify\n');
      const final=JSON.parse(await readback);
      console.log(JSON.stringify({name,ok:final.final===1,dispatched:final.final,cancelMs:+cancelMs.toFixed(2)}));
      if(final.final!==1)throw Error('post-cancel action');
      return;
    }
    let hits=0;
    for(let round=1;round<=rounds;round++){
      const start=performance.now();
      if(live)try{await decide(round);}catch(e){
        console.log(JSON.stringify({name,round,live,ok:false,planMs:Math.round(performance.now()-start),error:e.name==='TimeoutError'?'timeout':e.message}));
        process.exitCode=1;
        continue;
      }
      const planMs=Math.round(performance.now()-start);
      const event=window.line().then(s=>({receipt:JSON.parse(s),at:performance.now()}));
      const [_,{receipt,at}]=await Promise.all([click(),event]);
      hits++;
      console.log(JSON.stringify({name,round,live,planMs,ok:receipt.count===hits,hitMs:Math.round(at-start),returnMs:Math.round(performance.now()-start)}));
      if(receipt.count!==hits)throw Error('unexpected count');
      await sleep(130);
    }
  }finally{
    api?.close();server?.close();
    if(window.exitCode===null&&!window.killed&&!window.stdin.writableEnded)window.stdin.end('stop\n');
    if(engine&&name==='ThinkFlow')engine.stdin.end();
    await sleep(250);
    if(engine?.exitCode===null)engine.kill();
    if(window.exitCode===null)window.kill();
  }
}
if(live&&!process.env.DEEPSEEK_API_KEY)throw Error('Set DEEPSEEK_API_KEY first');
try{for(const name of process.argv.slice(2).filter(n=>!n.startsWith('--')))await test(name);}
finally{for(const p of running)p.kill();}
