// Local-only integration checks: never contacts the business service or an AI provider.
const assert = require('node:assert/strict');
const http = require('node:http');
const fs = require('node:fs');
const path = require('node:path');
const { spawn } = require('node:child_process');
const root = path.resolve(__dirname, '..');
const sourceRoot = path.resolve(root, '..');
const out = path.join(root, 'test-output');
fs.mkdirSync(out, { recursive: true });
const base = 'http://127.0.0.1:17882';
const delay = n => new Promise(r => setTimeout(r, n));
const counts = { create: 0, read: 0, fail: 0 };
const fixture = http.createServer(async (req, res) => {
  let body = ''; for await (const chunk of req) body += chunk;
  res.setHeader('Content-Type', 'application/json');
  if (req.url === '/fixture/create') { counts.create++; res.end(JSON.stringify({ data:{ id:42, loginToken:'fixture-secret-token', items:[{id:42}] } })); }
  else if (req.url.startsWith('/fixture/read')) { counts.read++; assert.equal(req.headers.logintoken, 'fixture-secret-token'); assert.equal(new URL(req.url, 'http://fixture').searchParams.get('id'), '42'); res.end(JSON.stringify({ok:true, data:{id:42}})); }
  else { counts.fail++; res.statusCode=503; res.end('{"error":"fixture failure"}'); }
});
const fixtureOpenApi = { openapi:'3.0.1', info:{title:'Fixture',version:'1'}, components:{schemas:{Create:{type:'object',required:['name'],properties:{name:{type:'string'}}}}}, paths:{
 '/fixture/create':{post:{summary:'Fixture 创建',tags:['Fixture'],requestBody:{content:{'application/json':{schema:{$ref:'#/components/schemas/Create'}}}},responses:{'200':{description:'ok'}}}},
 '/fixture/read':{get:{summary:'Fixture 查询',tags:['Fixture'],parameters:[{name:'id',in:'query',required:true,schema:{type:'integer'}},{name:'loginToken',in:'header',required:true,schema:{type:'string'}}],responses:{'200':{description:'ok'}}}},
 '/fixture/fail':{get:{summary:'Fixture 失败',tags:['Fixture'],responses:{'503':{description:'fail'}}}}
}};
let host, browser;
async function api(p, method='GET', body, expected=200){const r=await fetch(base+'/api/apipilot/'+p,{method,headers:body===undefined?{}:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});const text=await r.text();assert.equal(r.status,expected,text);return text?JSON.parse(text):null;}
async function main(){
 await new Promise(r=>fixture.listen(17883,'127.0.0.1',r));
 const data=fs.mkdtempSync(path.join(out,'state-'));
 host=spawn('dotnet',[path.join(root,'bin/Debug/net10.0/ApiPilotHost.dll'),'--Port','17882'],{cwd:root,env:{...process.env,APIPILOT_DATA_DIR:data},stdio:['ignore','pipe','pipe']});
 let log='';host.stdout.on('data',d=>log+=d);host.stderr.on('data',d=>log+=d);
 for(let i=0;i<60;i++){try{if((await fetch(base)).ok)break;}catch{}await delay(150);if(i===59)throw Error(log);}
 const initial=await api('workspace');assert.equal(initial.apis.length,117);assert.equal(Object.keys(initial.schemas).length,69);
 await api('apis/import','POST',fixtureOpenApi);
 assert.equal((await api('workspace')).apis.length,120);
 await api('apis/notes?id='+encodeURIComponent('POST:/fixture/create'),'PATCH',{notes:'fixture note',tags:['fixture']},204);
 await api('apis/import','POST',fixtureOpenApi);
 assert.equal((await api('workspace')).apis.find(a=>a.id==='POST:/fixture/create').notes,'fixture note');
 await api('environments/fixture','PUT',{name:'本地自检',baseUrl:'http://127.0.0.1:17883',headers:{},variables:{name:'test'}});
 const directCall=await api('apis/try?id='+encodeURIComponent('POST:/fixture/create'),'POST',{environmentId:'fixture',input:{body:{name:'direct-test'}}});assert.equal(directCall.passed,true);assert.equal(directCall.statusCode,200);assert.equal(directCall.responseBody.data.loginToken,'***');assert.equal(counts.create,1);
 const plan={id:'fixture',name:'本地自检 · 创建 → 查询',environmentId:'fixture',description:'仅调用测试服务',steps:[
 {id:'create',apiId:'POST:/fixture/create',name:'创建测试记录',input:{body:{name:'{{name}}'}},extract:[{name:'id',jsonPath:'$.data.items[0].id'},{name:'loginToken',jsonPath:'$.data.loginToken'}],assertions:[{kind:'httpStatus',operator:'equals',expected:200,message:'HTTP 成功'}]},
 {id:'read',apiId:'GET:/fixture/read',name:'查询并验证',input:{query:{id:'{{id}}'},headers:{loginToken:'{{loginToken}}'}},extract:[],assertions:[{kind:'jsonPath',path:'$.data.id',operator:'equals',expected:42,message:'ID 一致'},{kind:'jsonPath',path:'$.ok',operator:'equals',expected:true,message:'业务成功'}]}
 ]};
 const invalid=structuredClone(plan);invalid.steps[0].input.body={};await api('plans/invalid','PUT',invalid,400);
 const undefinedVar=structuredClone(plan);undefinedVar.steps[0].input.body={name:'{{missing}}'};await api('plans/invalid','PUT',undefinedVar,400);
 await api('plans/fixture','PUT',plan);
 const changedFixture=structuredClone(fixtureOpenApi);changedFixture.components.schemas.Create.required=['name','addedAfterPlanSaved'];changedFixture.paths['/fixture/create'].post.summary='API 已更新';
 await api('apis/import','POST',changedFixture);const snapshotValidation=await api('plans/fixture/validate','POST');assert.deepEqual(snapshotValidation.errors,[],JSON.stringify(snapshotValidation));
 const run=await api('plans/fixture/execute','POST');assert.equal(run.passed,true);assert.equal(run.steps.length,2);assert.equal(run.steps[0].responseBody.data.loginToken,'***');assert.equal(run.variables.loginToken,'***');assert.equal(counts.read,1);
  const stop=structuredClone(plan);stop.steps[0].input.body.addedAfterPlanSaved='test';stop.steps.unshift({id:'fail',apiId:'GET:/fixture/fail',name:'预期失败',input:{},extract:[],assertions:[]});await api('plans/stop','PUT',stop);const failed=await api('plans/stop/execute','POST');assert.equal(failed.passed,false);assert.equal(failed.steps.length,1);assert.equal(counts.read,1);
 const origin=await fetch(base+'/api/apipilot/plans/fixture/execute',{method:'POST',headers:{Origin:'https://foreign.example'}});assert.equal(origin.status,403);
 const mcp=await api('mcp/config','PUT',{enabled:true,rotateToken:true,baseUrl:base});const conf=JSON.parse(mcp.configuration.claude).mcpServers['apipilot-local'];
 const rpc=async(method,params)=>{const r=await fetch(base+'/api/apipilot/mcp',{method:'POST',headers:{'Content-Type':'application/json',Authorization:'Bearer '+conf.env.API_PILOT_MCP_TOKEN},body:JSON.stringify({jsonrpc:'2.0',id:1,method,params})});assert.equal(r.status,200);return r.json();};
 assert.equal((await rpc('initialize',{})).result.serverInfo.name,'apipilot-local');
 const tools=(await rpc('tools/list',{})).result.tools;assert.equal(tools.length,10);
 for(const tool of tools.filter(t=>!['apipilot_execute_plan','apipilot_create_plan','apipilot_scan_current_openapi'].includes(t.name))){const args=tool.name==='apipilot_get_api_detail'?{api_id:'GET:/fixture/read'}:tool.name==='apipilot_get_run_result'?{run_id:run.id}:tool.name.includes('plan')?{plan_id:'fixture'}:{};assert.notEqual((await rpc('tools/call',{name:tool.name,arguments:args})).result.isError,true,tool.name);}
 assert.notEqual((await rpc('tools/call',{name:'apipilot_scan_current_openapi',arguments:{}})).result.isError,true);
 const sourceProject=await api('projects','POST',{name:'源码扫描测试',sourcePath:sourceRoot});assert.equal(sourceProject.workspace.apis.length,0);const sourceScan=await rpc('tools/call',{name:'apipilot_scan_current_openapi',arguments:{}});assert.notEqual(sourceScan.result.isError,true,JSON.stringify(sourceScan));const scanned=await api('workspace');const menu=scanned.apis.find(a=>a.id==='GET:/api/Common/GetMenuList');assert.ok(menu);const dataSchema=menu.responses['200'].content['application/json'].schema.properties.data;assert.equal(dataSchema.type,'array');assert.deepEqual(Object.keys(scanned.schemas.MenuSettings.properties).sort(),['icon','index','title']);
 const bridge=spawn(conf.command,conf.args,{cwd:root,env:{...process.env,...conf.env},stdio:['pipe','pipe','pipe']});let bridgeOut='';bridge.stdout.on('data',x=>bridgeOut+=x);bridge.stdin.end(JSON.stringify({jsonrpc:'2.0',id:9,method:'tools/list'})+'\n');await new Promise((resolve,reject)=>{bridge.on('close',code=>code===0?resolve():reject(Error('bridge '+code)));bridge.on('error',reject);});assert.equal(JSON.parse(bridgeOut.trim()).result.tools.length,10);
 const denied=await fetch(base+'/api/apipilot/mcp',{method:'POST',headers:{'Content-Type':'application/json'},body:'{"jsonrpc":"2.0","id":1,"method":"tools/list"}'});assert.equal(denied.status,401);
 const pkg=process.env.PLAYWRIGHT_PATH || 'playwright';const {chromium}=require(pkg);
 browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 const page=await browser.newPage({viewport:{width:1440,height:950}});const errors=[];page.on('pageerror',e=>errors.push(e.message));
 await page.goto(base);await page.locator('[data-api="GET:/api/Common/GetFtpInfo"]').click();await page.getByRole('heading',{name:'获取FTP信息',exact:true}).waitFor();
 await page.screenshot({path:path.join(out,'apis.png'),fullPage:true});
 await page.locator('nav [data-view="plans"]').click();await page.locator('[data-plan="fixture"]').click();await page.getByRole('heading',{name:'执行计划编辑器'}).waitFor();await page.screenshot({path:path.join(out,'plans.png'),fullPage:true});
 await page.locator('nav [data-view="runs"]').click();await page.getByRole('heading',{name:'本地自检 · 创建 → 查询'}).waitFor();await page.screenshot({path:path.join(out,'runs.png'),fullPage:true});
 await page.locator('nav [data-view="mcp"]').click();await page.getByRole('heading',{name:'MCP 连接'}).waitFor();
 await page.locator('nav [data-view="settings"]').click();await page.getByRole('heading',{name:'工作台设置'}).waitFor();
 await page.getByRole('button',{name:'环境配置',exact:true}).click();await page.locator('#env-name').waitFor({state:'visible'});await page.getByRole('button',{name:'关闭',exact:true}).click();
  const originalProject=(await api('projects')).find(p=>p.active);const newProject=await api('projects','POST',{name:'隔离测试项目'});assert.equal((await api('workspace')).apis.length,0);await api('projects/'+originalProject.id+'/activate','PUT',undefined,204);assert.ok((await api('workspace')).apis.some(a=>a.id==='POST:/fixture/create'));await api('projects/'+newProject.id+'/activate','PUT',undefined,204);assert.equal((await api('workspace')).apis.length,0);
 assert.deepEqual(errors,[]);await browser.close();browser=null;
 const result={passed:true,initialApis:117,initialSchemas:69,mcpTools:tools.length,checks:['incremental import and notes','schema ref validation','undefined variables','sequential execution','array extraction','response assertions','saved flow preserves API schema snapshot after OpenAPI update','secret redaction','stop on failure','foreign origin blocked','MCP authentication','all read tools','OpenAPI MCP sync','stdio bridge','five UI views and environment dialog'],requestsToBusinessService:0,liveAiProviderTested:false};fs.writeFileSync(path.join(out,'result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{if(browser)await browser.close();if(host)host.kill();fixture.close();});
