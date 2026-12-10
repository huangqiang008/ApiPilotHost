// Current product contract: six menus, eight tools; all network calls target local fixtures.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),http=require('node:http'),net=require('node:net');
const {spawn,spawnSync}=require('node:child_process');
const root=path.resolve(__dirname,'..'),out=path.join(root,'test-output');
const state=fs.mkdtempSync(path.join(out,'simple-state-')),source=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'apiverify-simple-source-'));
let host,browser,base,log='';let writes=0,uploads=0,reads=0,largeUploadBytes=0;
const fixture=http.createServer(async(req,res)=>{let body='';for await(const chunk of req)body+=chunk;res.setHeader('content-type','application/json');
 const url=new URL(req.url,'http://fixture');if(url.pathname==='/Test/create'){assert.equal(req.headers.token,'SECRET-TOKEN');writes++;const input=JSON.parse(body);assert.equal(typeof input.count,'number');assert.equal(typeof input.enabled,'boolean');res.end(JSON.stringify({id:42,count:input.count}));}
 else if(url.pathname==='/Test/read'){reads++;assert.equal(url.searchParams.get('id'),'42');res.end('{"id":42}');}
 else if(url.pathname==='/Test/upload'){uploads++;assert.ok(req.headers['content-type'].includes('multipart/form-data'));assert.ok(body.includes('sample.txt'));assert.ok(body.includes('file-fixture'));largeUploadBytes=Buffer.byteLength(body);res.end('{"uploaded":true}');}
 else if(url.pathname==='/Test/slow'){setTimeout(()=>res.end('{"ok":true}'),2000);}
 else if(url.pathname==='/Test/download'){res.setHeader('content-type','application/octet-stream');res.end('fixture file');}
 else{res.end('{"ok":true}');}});
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function freePort(){const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const p=s.address().port;await new Promise(r=>s.close(r));return p;}
async function api(p,method='GET',body,status=200){const r=await fetch(base+'/api/apiverify/'+p,{method,headers:body===undefined?{}:{'content-type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});const text=await r.text();assert.equal(r.status,status,p+': '+text);return text?JSON.parse(text):null;}
async function rpc(name,args={},error=false){const r=await api('mcp','POST',{jsonrpc:'2.0',id:1,method:'tools/call',params:{name,arguments:args}});assert.equal(r.result.isError,error,JSON.stringify(r));return r.result.structuredContent;}
async function context(args={}){return rpc('apiverify_get_plan_context',args);}
const status=n=>({kind:'httpStatus',operator:'equals',expected:n});
const step=(id,apiId,extra={})=>({id,apiId,name:id,input:{},extract:[],assertions:[status(200)],...extra});
const plan=(name,steps,parameters=[])=>({name,category:'核心业务',description:'需求：完整创建查询链路；前序ID传递，检查业务结果。',environmentId:'local',parameters,steps});
async function save(plans,ctx,extra={}){ctx??=await context();return rpc('apiverify_save_plans',{project_id:ctx.projectId,revision:ctx.revision,plans,...extra});}
async function finished(id){for(let i=0;i<100;i++){const e=await rpc('apiverify_execution',{action:'get',execution_id:id});if(e.status!=='running')return e;await delay(50);}throw Error('execution timeout');}
async function main(){
 await new Promise(r=>fixture.listen(0,'127.0.0.1',r));const port=await freePort();base='http://127.0.0.1:'+port;
 host=spawn('dotnet',[process.env.APIPILOT_HOST_DLL||path.join(out,'simple-build/ApiVerifyHost.dll'),'--Port',String(port)],{cwd:root,env:{...process.env,APIVERIFY_DATA_DIR:state},stdio:['ignore','pipe','pipe']});host.stdout.on('data',d=>log+=d);host.stderr.on('data',d=>log+=d);
 for(let i=0;i<100;i++){try{if((await fetch(base)).ok)break;}catch{}await delay(100);}
 const connection=await api('mcp/config','PUT',{enabled:true,baseUrl:base});
 const bridgeConfig=JSON.parse(connection.configuration.claude).mcpServers['apiverify-local'];
 const bridge=spawnSync(bridgeConfig.command,bridgeConfig.args,{cwd:root,env:{...process.env,...bridgeConfig.env},input:JSON.stringify({jsonrpc:'2.0',id:1,method:'tools/list'})+'\n',encoding:'utf8',timeout:20000});
 assert.equal(bridge.status,0,bridge.stderr);assert.equal(JSON.parse(bridge.stdout).result.tools.length,8);
 const tools=(await api('mcp','POST',{jsonrpc:'2.0',id:1,method:'tools/list'})).result.tools;
 assert.deepEqual(tools.map(t=>t.name),['apiverify_scan_apis','apiverify_get_apis','apiverify_complete_descriptions','apiverify_get_plan_context','apiverify_save_plans','apiverify_validate_plan','apiverify_execute_plan','apiverify_execution']);
 const schema=tools.find(t=>t.name==='apiverify_save_plans').inputSchema.properties.plans.items.properties;assert.ok(!schema.dataRows&&!schema.coverage&&!schema.steps.items.properties.scenario);assert.deepEqual(schema.steps.items.properties.kind.enum,['api','download']);
 for(const name of ['apiverify_generate_plan','apiverify_create_plan','apiverify_get_plan','apiverify_get_overview','apiverify_generate_data','apiverify_compare_runs','apiverify_start_execution'])await rpc(name,{},true);
 const foreign=await fetch(base+'/api/apiverify/workspace',{headers:{Origin:'https://external.invalid'}});assert.equal(foreign.status,403);
 await api('ai/config','GET',undefined,410);await api('ai/generate-plan','POST',{},410);await api('plans/old','PUT',{steps:[]},410);await api('apis/import','POST',{},410);await api('backups/preview','POST',{},410);
 fs.writeFileSync(path.join(source,'Fixture.csproj'),'<Project Sdk="Microsoft.NET.Sdk.Web"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>');
 fs.writeFileSync(path.join(source,'Program.cs'),'public class Program { public static void Main() {} }');
 fs.writeFileSync(path.join(source,'TestController.cs'),`using Microsoft.AspNetCore.Mvc;using Microsoft.AspNetCore.Http;
 [ApiController][Route("Test")] public class TestController:ControllerBase {
 [HttpPost("create")] public object Create([FromBody] Input value)=>new { id=42,count=value.Count };
 [HttpGet("read")] public object Read(int id)=>new { id };
 [HttpPost("upload")] [Consumes("multipart/form-data")] public object Upload(IFormFile file)=>new { uploaded=true };
 [HttpGet("slow")] public object Slow()=>new { ok=true };
 [HttpGet("download")] public object Download()=>new { ok=true };
 } public class Input {
 /// <summary><see cref="SourceFields.Count"/></summary>
 public int Count {get;set;}
 /// <summary><see cref="MissingFields.Enabled"/></summary>
 public bool Enabled {get;set;}
 } public class SourceFields {
 /// <summary>创建数量，依据业务规则填写</summary>
 public int Count {get;set;}
 }
 `);
 const restored=spawnSync('dotnet',['restore',path.join(source,'Fixture.csproj'),'-v:quiet'],{cwd:root,encoding:'utf8'});assert.equal(restored.status,0,restored.stdout+restored.stderr);
 const projectCount=(await api('projects')).length;
 const preview=await rpc('apiverify_scan_apis',{action:'preview',source_path:source});assert.equal(preview.failures.length,0,JSON.stringify(preview));assert.equal((await api('projects')).length,projectCount);assert.equal(writes,0);
 await rpc('apiverify_scan_apis',{action:'apply',preview_id:preview.previewId});
 const catalog=await rpc('apiverify_get_apis',{limit:2});assert.equal(catalog.total,5);assert.equal(catalog.apis.length,2);assert.equal((await rpc('apiverify_get_apis',{offset:2,limit:2})).apis.length,2);
 assert.equal((await rpc('apiverify_get_apis',{api_id:'POST:/Test/create'})).method,'POST');
 const scannedSchemas=(await api('workspace')).schemas;assert.equal(scannedSchemas.Input.properties.count.description,'创建数量，依据业务规则填写');assert.ok(!scannedSchemas.Input.properties.enabled.description);assert.ok(!JSON.stringify(scannedSchemas).includes('"description":"!:'));
 const manifest=await rpc('apiverify_complete_descriptions',{action:'context'});assert.equal(manifest.completed,false);assert.ok(manifest.instruction.includes('apiverify_complete_descriptions'));
 const desc=await rpc('apiverify_complete_descriptions',{action:'context',project_id:manifest.projectId,api_id:'POST:/Test/create'});assert.ok(desc.input.sources.length);assert.ok(!JSON.stringify(desc).includes('apiverify_save_descriptions'));
 const enriched=await rpc('apiverify_complete_descriptions',{action:'save',project_id:desc.projectId,api_id:'POST:/Test/create',revision:desc.revision,items:[{id:desc.input.targets[0].id,description:'根据源码创建隔离测试资源',evidence:'public object Create'}]});assert.equal(enriched.added,1);
 await api('environments/local','PUT',{name:'隔离测试环境',baseUrl:'http://127.0.0.1:'+fixture.address().port,headers:{token:'SECRET-TOKEN'},variables:{}});
 const ctx=await context({environment_id:'local',goal:'完整创建查询'});assert.ok(ctx.context.sources.length);assert.ok(!JSON.stringify(ctx.environments).includes('SECRET-TOKEN'));
 const flow=plan('创建并查询',[step('create','POST:/Test/create',{input:{headers:{ToKeN:'{{authToken}}'},body:{count:'{{count}}',enabled:'{{enabled}}'}},extract:[{name:'taskId',jsonPath:'$.id'}]}),step('read','GET:/Test/read',{input:{query:{id:'{{taskId}}'}},assertions:[status(200),{kind:'jsonPath',path:'$.id',operator:'equals',expected:42}]})],[{name:'count',description:'要创建的数量',type:'integer',value:null},{name:'enabled',description:'是否启用',type:'boolean',value:false},{name:'authToken',description:'旧计划管理员token',type:'string',value:null}]);
 const saved=await save([flow],ctx);const id=saved.plans[0].id;assert.equal(writes,0);assert.equal((await rpc('apiverify_validate_plan',{plan_id:id})).valid,false);
 await rpc('apiverify_execute_plan',{plan_id:id},true);assert.equal(writes,0);
 const stale=await context();const changed=structuredClone(saved.plans[0]);changed.description='更新后的测试目的';await save([changed],stale);await rpc('apiverify_save_plans',{project_id:stale.projectId,revision:stale.revision,plans:[changed]},true);assert.equal((await context({plan_id:id})).plan.description,changed.description);
 const atomic=await context();const invalid=structuredClone(changed);invalid.id='bad';invalid.steps[0].apiId='GET:/missing';await rpc('apiverify_save_plans',{project_id:atomic.projectId,revision:atomic.revision,plans:[plan('不会部分保存',[step('read','GET:/Test/read')]),invalid]},true);assert.equal((await context()).plans.length,1);
 for(const mutate of [p=>p.dataRows=[{id:'r',name:'r',evidence:'fixture',values:{}}],p=>p.steps[0].kind='manual',p=>{p.steps[0].scenario='A';p.steps[1].scenario='B';}]){const bad=structuredClone(changed);mutate(bad);const c=await context();await rpc('apiverify_save_plans',{project_id:c.projectId,revision:c.revision,plans:[bad]},true);}
 let prep=await api('plans/'+id+'/preparation');await api('plans/'+id+'/preparation','PUT',{projectId:prep.projectId,revision:prep.revision,environmentId:'local',values:{count:3},steps:[]},400);
 await api('plans/'+id+'/preparation','PUT',{projectId:prep.projectId,revision:prep.revision,environmentId:'local',values:{count:3}});await api('plans/'+id+'/preparation','PUT',{projectId:prep.projectId,revision:prep.revision,environmentId:'local',values:{count:4}},409);
 const execution=await rpc('apiverify_execute_plan',{plan_id:id});const completed=await finished(execution.executionId);assert.equal(completed.status,'passed');assert.equal(writes,1);assert.equal(reads,1);assert.equal((await rpc('apiverify_execution',{action:'get',run_id:completed.run.id})).passed,true);
 const html=await fetch(base+'/api/apiverify/runs/'+completed.run.id+'/report?format=html');assert.equal(html.status,200);assert.ok((await html.text()).includes('创建并查询'));await api('runs/'+completed.run.id+'/report?format=xlsx','GET',undefined,400);
 // A scan changing a consumed contract requires explicit re-review, never a silent snapshot replacement.
 const controller=path.join(source,'TestController.cs');fs.writeFileSync(controller,fs.readFileSync(controller,'utf8').replace('Read(int id)','Read(long id)'));
 const changedScan=await rpc('apiverify_scan_apis',{action:'preview',source_path:source});await rpc('apiverify_scan_apis',{action:'apply',preview_id:changedScan.previewId});let reviewed=await context({plan_id:id});assert.equal(reviewed.plan.needsReview,true);await rpc('apiverify_execute_plan',{plan_id:id},true);
 await save([reviewed.plan],reviewed);assert.equal((await context({plan_id:id})).plan.needsReview,true);reviewed=await context({plan_id:id});await save([reviewed.plan],reviewed,{adopt_latest_apis:true});assert.equal((await context({plan_id:id})).plan.needsReview,false);assert.equal((await rpc('apiverify_validate_plan',{plan_id:id})).valid,true);
 const upload=plan('文件上传',[step('upload','POST:/Test/upload',{input:{body:{file:'{{file}}'}}})],[{name:'file',description:'选择测试文件',type:'file',value:null}]);const slow=plan('停止测试',[step('wait','GET:/Test/slow')]);const savedMore=await save([upload,slow]);const uploadId=savedMore.plans[0].id,slowId=savedMore.plans[1].id;
 const slowExecution=await rpc('apiverify_execute_plan',{plan_id:slowId});await rpc('apiverify_execution',{action:'stop',execution_id:slowExecution.executionId});assert.equal((await finished(slowExecution.executionId)).status,'cancelled');
 // Browser: actual six-menu contract, read-only plan, fill/save/execute/report, file validation.
 const {chromium}=require(process.env.PLAYWRIGHT_PATH||'playwright');browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});const page=await browser.newPage({viewport:{width:1440,height:1000}});const errors=[];page.on('pageerror',e=>errors.push(e.message));await page.goto(base);
 await page.locator('.metric-grid').waitFor();assert.deepEqual(await page.locator('nav [data-view]').evaluateAll(els=>els.map(e=>e.dataset.view)),['overview','apis','plans','runs','mcp','settings']);
 await page.locator('nav [data-view="apis"]').click();await page.locator('h3').first().waitFor();assert.equal(await page.locator('#import-api,#try-api,#scan-api,#save-notes').count(),0);
 await page.locator('nav [data-view="plans"]').click();await page.locator(`[data-plan="${id}"]`).click();await page.locator('#execute-plan').waitFor();assert.equal(await page.locator('.step-scenario,.step-kind,.step-input,#generate-plan,#plan-data-rows,#plan-coverage,#new-plan').count(),0);assert.equal(await page.locator('[data-param="1"]').inputValue(),'false');assert.ok((await page.locator('.inherited-input').innerText()).includes('无需重复填写'));assert.ok(!(await page.locator('#readiness').innerText()).includes('待补参数 authToken'));
 const blockedRoute='**/plans/'+id+'/preparation';await page.route(blockedRoute,route=>route.fulfill({json:{projectId:ctx.projectId,revision:'legacy',unsupported:['旧计划含人工步骤，需整理'],errors:['旧计划含人工步骤，需整理']}}));await page.locator(`[data-plan="${id}"]`).click();await page.getByRole('button',{name:'需整理后执行'}).waitFor();assert.equal(await page.locator('#execute-plan').isDisabled(),true);assert.equal(await page.locator('#plan-environment').isDisabled(),true);assert.ok((await page.locator('#readiness').innerText()).includes('人工步骤'));await page.unroute(blockedRoute);await page.locator(`[data-plan="${id}"]`).click();await page.getByRole('button',{name:'执行测试',exact:true}).waitFor();
 await page.locator('[data-param="0"]').fill('7');await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();await page.locator('[data-param="0"]').fill('8');await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();assert.equal((await context({plan_id:id})).plan.parameters[0].value,8);
 await page.screenshot({path:path.join(out,'simple-plan.png'),fullPage:true});page.once('dialog',d=>d.accept());await page.locator('#execute-plan').click();await page.locator('#execution-progress').waitFor();await page.waitForFunction(()=>document.querySelector('#execution-progress')?.textContent.includes('通过'));await page.locator('#open-execution-report').click();await page.getByRole('link',{name:'导出HTML报告'}).waitFor();await page.screenshot({path:path.join(out,'simple-report.png'),fullPage:true});
 await page.locator('nav [data-view="plans"]').click();await page.locator(`[data-plan="${uploadId}"]`).click();await page.locator('input[type="file"]').setInputFiles({name:'sample.txt',mimeType:'text/plain',buffer:Buffer.from('file-fixture')});await page.waitForFunction(()=>document.querySelector('[data-param="0"]').validity.valid);await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();await page.locator('input[type="file"]').setInputFiles({name:'too-big',mimeType:'application/octet-stream',buffer:Buffer.alloc(50000001)});await page.getByText('单文件最多50MB，请重新选择',{exact:true}).waitFor();await page.locator('#save-inputs').click();await page.getByText('请修正执行参数',{exact:true}).waitFor();assert.equal((await context({plan_id:uploadId})).plan.parameters[0].value.fileName,'sample.txt');
 const largeFile=Buffer.alloc(7000000,65);largeFile.write('file-fixture');
 await page.locator('input[type="file"]').setInputFiles({name:'sample.txt',mimeType:'text/plain',buffer:largeFile});await page.waitForFunction(()=>document.querySelector('[data-param="0"]').validity.valid);page.once('dialog',d=>d.accept());await page.locator('#execute-plan').click();await page.waitForFunction(()=>document.querySelector('#execution-progress')?.textContent.includes('通过'),null,{timeout:60000});assert.equal(uploads,1);assert.ok(largeUploadBytes>7000000);assert.ok(largeUploadBytes<7001000);
 await page.locator('nav [data-view="settings"]').click();await page.locator('#env-token').waitFor();assert.equal(await page.locator('#ai-model,#backup-file,#compare-runs').count(),0);await page.locator('#env-token').fill('CHANGED');await page.locator('#save-environment').click();await page.getByText('环境已保存',{exact:true}).waitFor();assert.equal((await api('workspace')).environments[0].headers.token,'CHANGED');
 await page.locator('nav [data-view="mcp"]').click();await page.locator('table tbody tr').first().waitFor();assert.equal(await page.locator('table tbody tr').count(),8);await page.locator('#enable-mcp').click();await page.locator('#mcp-config').waitFor();assert.ok((await page.locator('#mcp-config').inputValue()).includes('--mcp-stdio'));assert.deepEqual(errors,[]);
 // Removed operations must not make the old plan unreadable to the agent repairing it.
 fs.writeFileSync(controller,fs.readFileSync(controller,'utf8').replace('[HttpGet("read")]','[HttpGet("renamed-read")]'));const removal=await rpc('apiverify_scan_apis',{action:'preview',source_path:source});await rpc('apiverify_scan_apis',{action:'apply',preview_id:removal.previewId});assert.equal((await context({plan_id:id})).plan.needsReview,true);
 const result={passed:true,tools:8,menus:6,checks:['source scan preview/apply and explicit plan review','stdio eight-tool schema and foreign-origin rejection','description context and evidence-backed save','atomic create/update and stale revision rejection','removed tools and HTTP entry rejection','single-plan variable transfer','typed execution preparation and concurrency','parameter-only HTTP cannot edit steps','read-only interface and plan UI','file selection/oversize guard and multipart upload','background execution/stop/report','HTML export','environment settings and MCP config','old plans readable after route removal'],businessRequests:0,liveAiTested:false};fs.writeFileSync(path.join(out,'simple-result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{if(browser)await browser.close();if(host){host.kill();await new Promise(r=>host.once('exit',r));}fixture.closeAllConnections();fixture.close();fs.writeFileSync(path.join(out,'simple-host.log'),log);});
