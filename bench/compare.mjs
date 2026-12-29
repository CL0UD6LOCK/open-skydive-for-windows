import {spawn} from 'node:child_process';
import {once} from 'node:events';
import {createServer} from 'node:http';
import {randomUUID} from 'node:crypto';
import {createInterface} from 'node:readline';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import * as fs from 'node:fs/promises';
import {isDeepStrictEqual} from 'node:util';

const live=process.argv.includes('--live'), multi=process.argv.includes('--adapters');
const key=process.env.DEEPSEEK_API_KEY;
if(live && !key) throw Error('Set DEEPSEEK_API_KEY first');
const rounds=Number(process.argv.find(a=>a.startsWith('--rounds='))?.split('=')[1] ?? 1);
if(!Number.isInteger(rounds)||rounds<1||rounds>10) throw Error('rounds must be 1..10');
const root=process.env.SKY_BENCH_ROOT ?? join(tmpdir(),'sky-research-01a2c179');
const token=randomUUID(), dir=await fs.mkdtemp(join(tmpdir(),'skybench-'));
const model='deepseek-flash';
const cases=[
  ['报告.txt','报告旧版.txt','报告.csv','报告.png','其他.pdf'],
  ['三月账单.xlsx','三月账单.pdf','四月账单.pdf','发票.jpg','发票副本.jpg'],
  ['a1.txt','a2.txt','a10.txt','a100.txt','a11.txt'],
  ['会议记录.txt','会议截图.png','会议记录2.txt','数据.csv','数据.csv.bak'],
  ['图表 (1).png','图表.png','图表 (2).png','图表.csv','图表.xls']
];
const targets=[[0,2,3],[1,2,3],[0,1,4],[0,1,3],[0,2,4]];
function task(i) {
  const names=cases[i], pick=targets[i];
  return [
    {role:'system',content:'你是 Windows 文件操作规划器。只允许归档。严格输出一个 JSON 对象 {"action":"archive","ids":[0,1,2]}。选择用户精确指定的文件编号，不要解释。'},
    {role:'user',content:'文件清单 '+JSON.stringify(names.map((name,id)=>({name,id})))+
      '。新建“归档”文件夹，只移动 '+pick.map(j=>'「'+names[j]+'」').join('、')+'，保留其余文件。'}
  ];
}
// No path or command from the model reaches the filesystem.
async function fixture(folder,i) {
  await fs.mkdir(folder);
  for(const [j,n] of cases[i].entries()) await fs.writeFile(join(folder,n),'sample '+j,{flag:'wx'});
}
async function execute(folder,i,text,signal) {
  const plan=JSON.parse(text);
  if(!isDeepStrictEqual(Object.keys(plan).sort(),['action','ids']) || plan.action!=='archive' ||
      !Array.isArray(plan.ids)|| !isDeepStrictEqual([...plan.ids].sort(),targets[i])) throw Error('invalid plan');
  signal?.throwIfAborted();
  const out=join(folder,'归档');
  await fs.mkdir(out);
  for(const j of plan.ids) {
    signal?.throwIfAborted();
    const filename=cases[i][j];
    await fs.rename(join(folder,filename),join(out,filename));
  }
  if((await fs.readdir(out)).length!==3 || (await fs.readdir(folder)).length!==3) throw Error('unexpected entries');
  for(const [j,n] of cases[i].entries()){
    const content=await fs.readFile(join(targets[i].includes(j)?out:folder,n),'utf8');
    if(content!=='sample '+j) throw Error('verification failed');
  }
}
let active;
async function call(messages,stream,i){
  if(!live){
    const content=JSON.stringify({action:'archive',ids:targets[i]});
    if(!stream) return Response.json({choices:[{message:{content}}]});
    const chunk={choices:[{index:0,delta:{content},finish_reason:'stop'}]};
    return new Response('data: '+JSON.stringify(chunk)+'\n\ndata: [DONE]\n\n',{headers:{'Content-Type':'text/event-stream'}});
  }
  const resp=await fetch('https://api.deepseek.com/chat/completions',{
    method:'POST',redirect:'error',signal:AbortSignal.timeout(18000),
    headers:{Authorization:'Bearer '+key,'Content-Type':'application/json'},
    body:JSON.stringify({messages,model,stream,temperature:0.2,max_tokens:96,thinking:{type:'disabled'},
      ...(stream?{stream_options:{include_usage:true}}:{})})
  });
  if(!resp.ok) throw Error('DeepSeek HTTP '+resp.status);
  return resp;
}
// Only forward a locally constructed synthetic prompt, once per scheduled trial.
const server=createServer(async(req,res)=>{
  try {
    if(req.method!=='POST'||req.url!=='/chat/completions'||req.headers.authorization!=='Bearer '+token ||
      !active||active.used) return res.writeHead(403).end();
    let raw='';
    for await (const part of req){raw+=part;if(raw.length>8192) throw Error('oversize');}
    const data=JSON.parse(raw);
    if(!active||active.used||data.model!==model||!isDeepStrictEqual(data.messages,active.messages)) throw Error('prompt mismatch');
    const trial=active;
    trial.used=true;
    const start=performance.now();
    const resp=await call(trial.messages,!!data.stream,trial.i);
    res.writeHead(200,{'Content-Type':data.stream?'text/event-stream':'application/json'});
    for await (const part of resp.body) res.write(part);
    trial.upstream=Math.round(performance.now()-start);
    res.end();
  }catch(e){
    if(active)active.failure=e.message;
    console.error(e.message);
    if(res.headersSent)res.destroy();else res.writeHead(400).end();
  }
});
const children=[];
async function worker(name,url) {
  const isMars=name==='Mars', isFF=name==='Freefall';
  const bridge=join(root,'bin-check','think','bridge');
  const bin=isMars?process.execPath:isFF?join(root,'bin-check','free','brain','python','python.exe'):join(bridge,'runtime','python.exe');
  const args=isMars?[join(import.meta.dirname,'mars.mjs'),url,token,join(root,'1','src','agent','chat.js')]:
    ['-I','-B',join(import.meta.dirname,'adapter.py'),name,url,token,bridge];
  const env=Object.fromEntries(['SystemRoot','TEMP','TMP','PATH','USERPROFILE','LOCALAPPDATA'].map(k=>[k,process.env[k]]));
  const child=spawn(bin,args,{env,windowsHide:true,stdio:['pipe','pipe','inherit']});
  children.push(child);
  const it=createInterface({input:child.stdout})[Symbol.asyncIterator]();
  async function next(){
    const timer=setTimeout(()=>child.kill(),25000);
    try{const {value,done}=await it.next();if(done)throw Error(name+' exited');return JSON.parse(value);}
    finally{clearTimeout(timer);}
  }
  if(!(await next()).ready) throw Error('adapter not ready');
  return {name,send(messages){child.stdin.write(JSON.stringify(messages)+'\n');return next();}};
}
try {
  const group=[];
  if(multi){
    server.listen(0,'127.0.0.1');
    await once(server,'listening');
    for(const n of ['Freefall','Mars','ThinkFlow']) group.push(await worker(n,'http://127.0.0.1:'+server.address().port));
  }else group.push({name:'Direct',async send(messages){
    const resp=await call(messages,false,active.i);
    return {text:(await resp.json()).choices[0].message.content};
  }});
  for(let r=0;r<rounds;r++)for(let j=0;j<group.length;j++){
    const w=group[(j+r)%group.length],i=r%cases.length,folder=join(dir,w.name+'-'+r);
    await fixture(folder,i);
    active={messages:task(i),i};
    const row={live,name:w.name,round:r+1};
    const start=performance.now();
    try{
      const result=await w.send(active.messages);
      if(result.error)throw Error(result.error);
      row.firstMs=result.first;
      row.upstreamMs=active.upstream;
      const t=performance.now();
      await execute(folder,i,result.text);
      row.executeMs=+(performance.now()-t).toFixed(2);
      row.ok=true;
    }catch(e){row.ok=false;row.error=active.failure??(e instanceof SyntaxError?'bad JSON':e.message);process.exitCode=1;}
    row.totalMs=Math.round(performance.now()-start);
    console.log(JSON.stringify(row));
    active=null;
    if(!row.ok && live && r===0)throw Error('Check first trial before retrying.');
  }
}finally{
  for(const c of children)c.stdin.end();
  server.close();
  // Only the newly created, uniquely named fixture is owned by this run.
  for(const folder of await fs.readdir(dir)){
    const base=join(dir,folder);
    for(const inner of [join(base,'归档'),base]){
      try{for(const f of await fs.readdir(inner))await fs.unlink(join(inner,f));await fs.rmdir(inner);}
      catch(e){if(e.code!=='ENOENT')throw e;}
    }
  }
  await fs.rmdir(dir);
}
