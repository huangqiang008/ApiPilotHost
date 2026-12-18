// Real isolated host and loopback fixtures; no production service or business API calls.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),http=require('node:http'),net=require('node:net');
const {spawn}=require('node:child_process');
const root=path.resolve(__dirname,'..'),out=path.join(root,'test-output');
fs.mkdirSync(out,{recursive:true});
const content=fs.mkdtempSync(path.join(out,'runtime-settings-')),state=path.join(content,'state');
const dll=process.env.TESTPILOT_HOST_DLL||path.join(out,'simple-build/TestPilot.Api.dll');
let host,base,log='',fixtureCalls=0,cookie='';
const delay=ms=>new Promise(r=>setTimeout(r,ms));
const fixture=http.createServer((req,res)=>{fixtureCalls++;const send=()=>{res.setHeader('Content-Type','application/json');res.end('{"ok":true}');};if(req.url==='/slow')setTimeout(send,2000);else send();});
async function freePort(){const server=net.createServer();await new Promise(r=>server.listen(0,'0.0.0.0',r));const port=server.address().port;await new Promise(r=>server.close(r));return port;}
async function stop(){if(host){const current=host;host=null;const ended=new Promise(r=>current.once('exit',r));current.kill();await ended;}}
async function start(){
 const env={...process.env,TESTPILOT_DATA_DIR:state,TESTPILOT_ACCESS_PASSWORD:'fixture-settings-password',DOTNET_ENVIRONMENT:'Testing'};
 for(const key of Object.keys(env))if(/^(Port|ListenAddress|OpenApiPath|DefaultEnvironmentBaseUrl|Execution[:_].*|Access[:_].*)$/i.test(key))delete env[key];
 host=spawn('dotnet',[dll,'--contentRoot',content],{cwd:out,env,stdio:['ignore','pipe','pipe']});
 host.stdout.on('data',d=>log+=d);host.stderr.on('data',d=>log+=d);
 for(let i=0;i<100;i++){try{const login=await fetch(base+'/access/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({username:'admin',password:env.TESTPILOT_ACCESS_PASSWORD})});if(login.ok){cookie=login.headers.get('set-cookie').split(';')[0];return;}}catch{}if(host.exitCode!==null)throw Error(log);await delay(100);}
 throw Error('Isolated configuration host did not start: '+log);
}
async function api(endpoint,method='GET',body,status=200){const response=await fetch(base+'/api/testpilot/'+endpoint,{method,headers:{Cookie:cookie,...(body===undefined?{}:{'Content-Type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});const text=await response.text();assert.equal(response.status,status,endpoint+': '+text);return text?JSON.parse(text):null;}
async function rpc(name,args={},error=false){
 args={project_id:'local',...args};
 if(name==='testpilot_execute_plan'&&!args.revision){
  const check=(await rpc('testpilot_validate_plan',{plan_id:args.plan_id})).structuredContent;
  args={...args,project_id:check.projectId,revision:check.revision};
 }
 const response=await api('mcp','POST',{jsonrpc:'2.0',id:1,method:'tools/call',params:{name,arguments:args}});assert.equal(response.result.isError,error,JSON.stringify(response));return response.result;}
async function finished(executionId){for(let i=0;i<150;i++){const result=(await rpc('testpilot_execution',{action:'get',execution_id:executionId})).structuredContent;if(result.status!=='running'){const saved=await api('workspace');if(saved.executions.some(e=>e.id===executionId&&e.status!=='running'))return result;}await delay(30);}throw Error('Configured execution did not complete.');}
async function main(){
 await new Promise(r=>fixture.listen(0,'127.0.0.1',r));
 const settings={Port:await freePort(),ListenAddress:'0.0.0.0',OpenApiPath:'specs/custom api.json',DefaultEnvironmentBaseUrl:'http://127.0.0.1:'+fixture.address().port,Execution:{RequestTimeoutSeconds:1,MaxConcurrentTasks:1,HistoryRetentionCount:2},Access:{SessionHours:3,LoginAttemptsPerMinute:2}};
 base='http://127.0.0.1:'+settings.Port;
 fs.mkdirSync(path.join(content,'specs'));
 fs.writeFileSync(path.join(content,settings.OpenApiPath),JSON.stringify({openapi:'3.0.1',paths:Object.fromEntries(['/ok','/slow'].map(route=>[route,{get:{responses:{200:{description:'OK',content:{'application/json':{schema:{type:'object'}}}}}}}]))}));
 const saveConfig=()=>fs.writeFileSync(path.join(content,'appsettings.json'),JSON.stringify(settings));saveConfig();
 await start();
 let workspace=await api('workspace');assert.equal(workspace.environments[0].baseUrl,settings.DefaultEnvironmentBaseUrl);assert.deepEqual(workspace.apis.map(a=>a.path).sort(),['/ok','/slow']);
 const created=await api('projects','POST',{name:'configured project'});assert.equal(created.workspace.environments[0].baseUrl,settings.DefaultEnvironmentBaseUrl);
 const dbPath=path.join(state,'data','apiverify.db');
 assert.ok(fs.statSync(dbPath).size>0);
 assert.equal((await api('workspace')).environments[0].baseUrl,settings.DefaultEnvironmentBaseUrl);
 const folder=(await api('projects')).find(p=>p.id===created.id).dataDirectory;
 assert.equal(path.dirname(folder),path.join(state,'data','objects'));
 for(const name of ['apiverify.db','objects/'+path.basename(folder)+'/']){
  assert.equal((await fetch(base+'/data/'+name,{headers:{Cookie:cookie}})).status,404);
  assert.equal((await fetch(base+'/state/data/'+name,{headers:{Cookie:cookie}})).status,404);
 }
 // Creating another project leaves the original workspace unchanged.
 assert.equal((await api('workspace')).projectId,'local');
 await api('mcp/config','PUT',{enabled:true,baseUrl:base});
 const context=(await rpc('testpilot_get_plan_context')).structuredContent;
 const plans=['/ok','/slow'].map(route=>({name:route,description:'Isolated runtime configuration check',environmentId:'local',parameters:[],steps:[{id:'request',apiId:'GET:'+route,name:route,input:{},extract:[],assertions:[{kind:'httpStatus',operator:'equals',expected:200}]}]}));
 const saved=(await rpc('testpilot_save_plans',{project_id:context.projectId,revision:context.revision,plans})).structuredContent.plans;
 const slow=saved.find(p=>p.name==='/slow'),ok=saved.find(p=>p.name==='/ok');
 assert.deepEqual((await api('workspace')).plans.map(p=>p.id),[ok.id,slow.id]);
 const next=(await rpc('testpilot_get_plan_context')).structuredContent;
 const mixed=[{...plans[0],name:'Z'}, {...plans[1],id:slow.id}, {...plans[0],name:'A'}];
 await rpc('testpilot_save_plans',{project_id:next.projectId,revision:next.revision,plans:mixed});
 const expectedOrder=['Z','A','/ok','/slow'];
 assert.deepEqual((await api('workspace')).plans.map(p=>p.name),expectedOrder);
 for(const route of ['preparations','executions/batch-preparation','results/overview'])
  assert.deepEqual((await api(route+'?projectId=local')).items.map(p=>p.name),expectedOrder,route);
 const started=(await rpc('testpilot_execute_plan',{plan_id:slow.id})).structuredContent;
 const rejected=await rpc('testpilot_execute_plan',{plan_id:ok.id},true);assert.ok(JSON.stringify(rejected).includes('同时执行1个任务'));
 const timed=await finished(started.executionId);assert.equal(timed.status,'failed');assert.ok(timed.run.steps[0].error.includes('超时'));assert.ok(timed.run.elapsedMs>=800&&timed.run.elapsedMs<1900,'Configured 1-second timeout not observed.');
 for(let i=0;i<3;i++){const run=(await rpc('testpilot_execute_plan',{plan_id:ok.id})).structuredContent;assert.equal((await finished(run.executionId)).status,'passed');}
 workspace=await api('workspace');assert.equal(workspace.runs.length,2);assert.equal(workspace.executions.length,2);assert.ok(workspace.runs.every(r=>r.planId===ok.id));assert.equal(workspace.latestResults.length,2);
 for(const expected of [401,429]){const response=await fetch(base+'/access/login',{method:'POST',headers:{'Content-Type':'application/json'},body:'{"password":"wrong"}'});assert.equal(response.status,expected);}
 await stop();
 settings.DefaultEnvironmentBaseUrl='http://127.0.0.1:12345';saveConfig();await start();
 workspace=await api('workspace');assert.notEqual(workspace.environments[0].baseUrl,settings.DefaultEnvironmentBaseUrl);assert.equal(workspace.runs.length,2);
 assert.deepEqual(workspace.plans.map(p=>p.name),expectedOrder);
 const afterRestart=await api('projects','POST',{name:'new default after restart'});assert.equal(afterRestart.workspace.environments[0].baseUrl,settings.DefaultEnvironmentBaseUrl);
 fs.writeFileSync(path.join(out,'runtime-configuration-result.json'),JSON.stringify({passed:true,checks:['Configured listener/OpenAPI/default environment from another working directory','configured HTTP timeout and concurrency limit','configured report/task retention and latest summaries','configured login rate limit','restart preserves existing environments and history; new projects use new default'],fixtureRequests:fixtureCalls,businessRequests:0},null,2));
 console.log('PASS: runtime configuration integration, timeout/concurrency/history/login limits, relative OpenAPI path and restart compatibility. No business requests.');
}
main().catch(error=>{console.error(error.stack);process.exitCode=1;}).finally(async()=>{await stop();fixture.closeAllConnections();await new Promise(r=>fixture.close(r));});
