import {pathToFileURL} from 'node:url';
import {createInterface} from 'node:readline';
const [endpoint, token, file] = process.argv.slice(2);
const {ChatBrain} = await import(pathToFileURL(file));
const brain = new ChatBrain({name:'bench', baseUrl:endpoint, apiKey:token,
  model:'deepseek-flash', timeoutMs:20000, agentMaxTokens:96,
  extraBody:{temperature:0.2,thinking:{type:'disabled'}}});
console.log('{"ready":true}');
for await (const line of createInterface({input:process.stdin})) {
  try {
    let first;
    const start = performance.now();
    const result = await brain.turn({messages:JSON.parse(line),
      onText(){first ??= performance.now();}});
    console.log(JSON.stringify({text:result.text, first:Math.round((first ?? performance.now())-start)}));
  } catch(e) { console.log(JSON.stringify({error:e.name})); }
}
