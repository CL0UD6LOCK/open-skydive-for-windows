import {spawn} from 'node:child_process';
import {join} from 'node:path';
import {tmpdir} from 'node:os';
import {mkdtemp} from 'node:fs/promises';
import {once} from 'node:events';
import {randomUUID} from 'node:crypto';

const edge=join(process.env['ProgramFiles(x86)'],'Microsoft','Edge','Application','msedge.exe');
const profile=await mkdtemp(join(tmpdir(),'sky-edge-'));
const started=performance.now();
const child=spawn(edge,['--headless=new','--disable-background-networking','--disable-sync','--disable-extensions',
  '--no-first-run','--no-default-browser-check','--remote-debugging-pipe','--user-data-dir='+profile,'about:blank'],
  {windowsHide:true,env:{...process.env,DEEPSEEK_API_KEY:undefined},stdio:['ignore','ignore','ignore','pipe','pipe']});
const exit=once(child,'exit');
let seq=0, data='';
const waiting=new Map();
child.stdio[4].setEncoding('utf8').on('data',piece=>{
  data+=piece;
  while(data.includes('\0')){
    const end=data.indexOf('\0');
    const m=JSON.parse(data.slice(0,end));data=data.slice(end+1);
    const pending=waiting.get(m.id);if(pending){waiting.delete(m.id);pending(m);}
  }
});
function call(method,params={},sessionId){
  return new Promise((resolve,reject)=>{
    const id=++seq;
    const timer=setTimeout(()=>reject(Error(method+' timeout')),8000);
    waiting.set(id,m=>{clearTimeout(timer);if(m.error)reject(Error(m.error.message));else resolve(m.result);});
    child.stdio[3].write(JSON.stringify({id,method,params,sessionId})+'\0');
  });
}
try{
  const {targetId}=await call('Target.createTarget',{url:'about:blank'});
  const {sessionId}=await call('Target.attachToTarget',{targetId,flatten:true});
  const evaluate=async expression=>(await call('Runtime.evaluate',{expression,returnByValue:true},sessionId)).result.value;
  const code=randomUUID();
  await evaluate('document.body.innerHTML='+JSON.stringify('<input type="search"><button>Search</button><output></output>'));
  await evaluate("document.querySelector('button').onclick=()=>{document.querySelector('output').textContent=document.querySelector('input').value==='订单号'?'"+code+"':'no result'};true");
  const opened=performance.now();
  await evaluate("document.querySelector('input').focus()");
  await call('Input.insertText',{text:'订单号'},sessionId);
  await evaluate("document.querySelector('button').click()");
  const match=await evaluate("document.querySelector('output').textContent")===code;
  console.log(JSON.stringify({ok:match,launchAndSetupMs:Math.round(opened-started),searchAndReadMs:Math.round(performance.now()-opened)}));
  if(!match)process.exitCode=1;
}finally{
  await call('Browser.close').catch(()=>{});
  const timer=setTimeout(()=>child.kill(),3000);
  await exit;
  clearTimeout(timer);
}
