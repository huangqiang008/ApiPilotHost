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
let receivedToken, beforeFixtureResponse;
const fixture = http.createServer(async (req, res) => {
  receivedToken=req.headers.token;
  let body = ''; for await (const chunk of req) body += chunk;
  if(beforeFixtureResponse){const wait=beforeFixtureResponse;beforeFixtureResponse=null;await wait();}
  res.setHeader('Content-Type', 'application/json');
  if (req.url === '/fixture/create') { counts.create++; res.end(JSON.stringify({ data:{ id:42, loginToken:'fixture-secret-token', items:[{id:42}] } })); }
  else if (req.url.startsWith('/fixture/read')) { counts.read++; assert.equal(req.headers.logintoken, 'fixture-secret-token'); assert.equal(new URL(req.url, 'http://fixture').searchParams.get('id'), '42'); res.end(JSON.stringify({ok:true, data:{id:42}})); }
  else if (req.url === '/fixture/protected') { counts.fail++; res.statusCode=403; res.end('{"error":"permission denied"}'); }
  else { counts.fail++; res.statusCode=503; res.end('{"error":"fixture failure"}'); }
});
const fixtureOpenApi = { openapi:'3.0.1', info:{title:'Fixture',version:'1'}, components:{schemas:{Create:{type:'object',required:['name'],properties:{name:{type:'string'}}}}}, paths:{
 '/fixture/create':{post:{summary:'Fixture 创建',tags:['Fixture'],requestBody:{content:{'application/json':{schema:{$ref:'#/components/schemas/Create'}}}},responses:{'200':{description:'ok'}}}},
 '/fixture/read':{get:{summary:'Fixture 查询',tags:['Fixture'],parameters:[{name:'id',in:'query',required:true,schema:{type:'integer'}},{name:'loginToken',in:'header',required:true,schema:{type:'string'}}],responses:{'200':{description:'ok'}}}},
 '/fixture/protected':{get:{summary:'Fixture 权限校验',tags:['Fixture'],responses:{'403':{description:'permission denied'}}}},
 '/fixture/fail':{get:{summary:'Fixture 失败',tags:['Fixture'],responses:{'503':{description:'fail'}}}}
}};
let host, browser, hostLog='';
fixtureOpenApi.components.schemas.RecursiveData={type:'object',properties:{id:{type:'integer'},child:{$ref:'#/components/schemas/RecursiveData'}}};
fixtureOpenApi.paths['/fixture/read'].get.responses['200'].content={'application/json':{schema:{type:'object',properties:{data:{$ref:'#/components/schemas/RecursiveData'}}}}};
async function api(p, method='GET', body, expected=200){const r=await fetch(base+'/api/apiverify/'+p,{method,headers:body===undefined?{}:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});const text=await r.text();assert.equal(r.status,expected,text);return text?JSON.parse(text):null;}
async function main(){
 await new Promise(r=>fixture.listen(17883,'127.0.0.1',r));
 const data=fs.mkdtempSync(path.join(out,'state-'));
 host=spawn('dotnet',[process.env.APIPILOT_HOST_DLL || path.join(root,'bin/Web/Debug/net10.0/ApiVerifyHost.dll'),'--Port','17882'],{cwd:root,env:{...process.env,APIVERIFY_DATA_DIR:data},stdio:['ignore','pipe','pipe']});
 host.stdout.on('data',d=>hostLog+=d);host.stderr.on('data',d=>hostLog+=d);
 for(let i=0;i<60;i++){try{if((await fetch(base)).ok)break;}catch{}await delay(150);if(i===59)throw Error(hostLog);}
 const initial=await api('workspace');assert.equal(initial.apis.length,117);assert.equal(Object.keys(initial.schemas).length,69);
 await api('projects/'+initial.projectId,'DELETE',undefined,409);
 await api('projects/missing-project','DELETE',undefined,404);
 await api('projects/missing-project','PUT',{name:'不存在的项目'},404);
 await api('apis/import','POST',fixtureOpenApi);
 assert.equal((await api('workspace')).apis.length,121);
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
 const suite=structuredClone(stop);suite.id='smoke-suite';suite.name='冒烟集成测试集';suite.steps.forEach(s=>s.scenario='S01 前置失败');suite.steps[0].assertions=[{kind:'httpStatus',operator:'equals',expected:200}];
 const expectedError={id:'expected-error',apiId:'GET:/fixture/fail',name:'预期 HTTP 503',scenario:'S02 依赖失败',input:{},extract:[],assertions:[{kind:'httpStatus',operator:'equals',expected:503}]};
 const independent=structuredClone(suite.steps.slice(1));independent.forEach((s,i)=>{s.id='independent-'+i;s.scenario='S03 独立主链路';});suite.steps.push(expectedError,...independent);suite.coverage=suite.steps.map(s=>({apiId:s.apiId,scenario:s.scenario,evidence:'integration fixture handler'}));
 await api('plans/smoke-suite','PUT',suite);const suiteRun=await api('plans/smoke-suite/execute','POST');assert.equal(suiteRun.passed,false);assert.deepEqual(suiteRun.steps.map(s=>s.skipped),[false,true,true,false,false,false]);assert.equal(suiteRun.steps[3].passed,true);assert.equal(suiteRun.steps[5].passed,true);assert.equal(suiteRun.steps[3].scenario,'S02 依赖失败');
 await api('plans/fixture/execute','POST');
 const origin=await fetch(base+'/api/apiverify/plans/fixture/execute',{method:'POST',headers:{Origin:'https://foreign.example'}});assert.equal(origin.status,403);
 const mcp=await api('mcp/config','PUT',{enabled:true,rotateToken:true,baseUrl:base});const conf=JSON.parse(mcp.configuration.claude).mcpServers['apiverify-local'];
 const rpc=async(method,params)=>{const r=await fetch(base+'/api/apiverify/mcp',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({jsonrpc:'2.0',id:1,method,params})});assert.equal(r.status,200);return r.json();};
 assert.equal((await rpc('initialize',{})).result.serverInfo.name,'apiverify-local');
 const tools=(await rpc('tools/list',{})).result.tools;assert.ok(tools.some(t=>t.name==='apiverify_generate_plan'));assert.ok(tools.some(t=>t.name==='apiverify_complete_descriptions'));
 const stepSchema=tools.find(t=>t.name==='apiverify_create_plan').inputSchema.properties.plan.properties.steps.items;
 assert.deepEqual(stepSchema.required,['id','apiId','name']);assert.ok(stepSchema.properties.scenario);assert.ok(stepSchema.properties.allowInvalidInput);assert.equal(tools.find(t=>t.name==='apiverify_create_plan').inputSchema.properties.plan.properties.coverage.items.properties.category.enum,undefined);assert.ok(stepSchema.properties.input.properties.body);assert.ok(stepSchema.properties.extract.items.properties.jsonPath);assert.ok(stepSchema.properties.assertions.items.properties.expected);
 const mcpPlan=structuredClone(plan);mcpPlan.id='mcp-fixture';mcpPlan.steps[0].input.body.addedAfterPlanSaved='test';
 const countsBeforePlan={...counts};const created=await rpc('tools/call',{name:'apiverify_create_plan',arguments:{plan:mcpPlan}});assert.equal(created.result.isError,false,JSON.stringify(created));assert.equal(created.result.structuredContent.steps[0].apiId,'POST:/fixture/create');assert.deepEqual(counts,countsBeforePlan);
 const mcpValidation=await rpc('tools/call',{name:'apiverify_validate_plan',arguments:{plan_id:'mcp-fixture'}});assert.equal(mcpValidation.result.structuredContent.valid,true,JSON.stringify(mcpValidation));
 const editablePlan=structuredClone(mcpPlan);editablePlan.id='editable-ai';editablePlan.source='ai';editablePlan.steps=editablePlan.steps.slice(0,1);editablePlan.steps[0].scenario='S01 原场景';editablePlan.coverage=[{apiId:'POST:/fixture/create',scenario:'S01 原场景',evidence:'本地替身创建接口'}];
 const originalEditable=await api('plans/editable-ai','PUT',editablePlan);
 const replacedApi=structuredClone(originalEditable);replacedApi.steps[0].apiId='GET:/fixture/fail';replacedApi.steps[0].input={};replacedApi.steps[0].assertions=[{kind:'httpStatus',operator:'equals',expected:503}];replacedApi.coverage[0].apiId='GET:/fixture/fail';replacedApi.coverage[0].evidence='本地替身失败接口';
 const replacedSaved=await api('plans/editable-ai','PUT',replacedApi);assert.equal(replacedSaved.steps[0].id,originalEditable.steps[0].id);assert.equal(replacedSaved.steps[0].apiSnapshot.id,'GET:/fixture/fail');assert.equal(replacedSaved.steps[0].apiSnapshot.path,'/fixture/fail');assert.deepEqual(counts,countsBeforePlan);
 for(const tool of tools.filter(t=>['apiverify_list_apis','apiverify_get_api_detail','apiverify_list_environments','apiverify_list_plans','apiverify_get_plan','apiverify_validate_plan','apiverify_get_run_result','apiverify_get_overview','apiverify_list_suites'].includes(t.name))){const args=tool.name==='apiverify_get_api_detail'?{api_id:'GET:/fixture/read'}:tool.name==='apiverify_get_run_result'?{run_id:run.id}:tool.name.includes('plan')?{plan_id:'fixture'}:{};assert.notEqual((await rpc('tools/call',{name:tool.name,arguments:args})).result.isError,true,tool.name);}
 assert.equal((await rpc('tools/call',{name:'apiverify_scan_current_openapi',arguments:{}})).result.isError,true);
 const bridge=spawn(conf.command,conf.args,{cwd:root,env:{...process.env,...conf.env},stdio:['pipe','pipe','pipe']});let bridgeOut='';bridge.stdout.on('data',x=>bridgeOut+=x);bridge.stdin.end(JSON.stringify({jsonrpc:'2.0',id:9,method:'tools/list'})+'\n');await new Promise((resolve,reject)=>{bridge.on('close',code=>code===0?resolve():reject(Error('bridge '+code)));bridge.on('error',reject);});assert.equal(JSON.parse(bridgeOut.trim()).result.tools.length,tools.length);
 const denied=await fetch(base+'/api/apiverify/mcp',{method:'POST',headers:{'Content-Type':'application/json'},body:'{"jsonrpc":"2.0","id":1,"method":"tools/list"}'});assert.equal(denied.status,200);
 const pkg=process.env.PLAYWRIGHT_PATH || 'playwright';const {chromium}=require(pkg);
 browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 const page=await browser.newPage({viewport:{width:1440,height:950}});const errors=[];page.on('pageerror',e=>errors.push(e.message));
 await page.goto(base);await page.locator('[data-api="GET:/fixture/read"]').click();await page.getByText('结构较深或存在递归引用，已停止展开',{exact:true}).first().waitFor({state:'attached'});await page.locator('[data-api="GET:/api/Common/GetFtpInfo"]').click();await page.getByRole('heading',{name:'获取FTP信息',exact:true}).waitFor();
 await page.screenshot({path:path.join(out,'apis.png'),fullPage:true});
 await page.locator('nav [data-view="plans"]').click();assert.equal(await page.locator('#ai-test-cases').count(),1);assert.equal(await page.locator('#ai-case-files').count(),1);assert.equal(await page.locator('#ai-prefer-source').isChecked(),true);await page.locator('[data-plan="smoke-suite"]').click();await page.getByRole('heading',{name:'场景覆盖清单'}).waitFor();assert.equal(await page.locator('.step-scenario').count(),6);await page.screenshot({path:path.join(out,'smoke-scenes.png'),fullPage:true});await page.locator('[data-plan="fixture"]').click();await page.getByRole('heading',{name:'执行计划编辑器'}).waitFor();await page.screenshot({path:path.join(out,'plans.png'),fullPage:true});
 await page.locator('[data-plan="editable-ai"]').click();const countsBeforeEdit={...counts};
 await page.locator('#plan-name').fill('AI 计划手动修改验证');await page.locator('#plan-category').fill('手动编辑验证');await page.locator('#plan-description').fill('修改 AI 生成的计划后保存并重新打开');
 await page.locator('.parameter-advanced').evaluate(el=>el.open=true);await page.locator('#plan-parameters').fill(JSON.stringify([{name:'editedName',description:'手动填写的测试名称',value:'manual-test'}]));
 await page.locator('.step-api').selectOption('POST:/fixture/create');await page.locator('.step-name').fill('手动更换为创建接口');await page.locator('.step-scenario').fill('S01 手动修改');
 const editedCoverage=[{apiId:'POST:/fixture/create',category:'手动编辑验证',scenario:'S01 手动修改',evidence:'本地替身创建接口：返回 data.id=42'}];await page.getByText('编辑覆盖清单 JSON',{exact:true}).click();await page.locator('#plan-coverage').fill(JSON.stringify(editedCoverage));
 const editedInput={body:{name:'{{editedName}}',addedAfterPlanSaved:'test'},headers:{'X-Manual':'saved'}};
 await page.locator('.step-input').fill(JSON.stringify(editedInput));await page.locator('.step-extract').fill('[{"name":"createdId","jsonPath":"$.data.id"}]');await page.locator('.step-assertions').fill('[{"kind":"httpStatus","operator":"equals","expected":200},{"kind":"jsonPath","path":"$.data.id","operator":"equals","expected":42}]');
 await page.locator('#add-api').selectOption('GET:/fixture/fail');await page.locator('#add-step').click();assert.equal(await page.locator('.step-name').count(),2);await page.locator('[data-step-index="1"] > summary').click();await page.locator('.step-scenario').nth(1).fill('S01 手动修改');
 await page.locator('[data-move="1"][data-dir="-1"]').click();assert.equal(await page.locator('.step-api').first().inputValue(),'GET:/fixture/fail');await page.locator('[data-remove="0"]').click();assert.equal(await page.locator('.step-name').inputValue(),'手动更换为创建接口');
 await page.locator('.step-input').fill('{invalid');await page.locator('#save-plan-top').click();await page.waitForFunction(()=>document.querySelector('#toast').textContent.includes('JSON'));assert.equal((await api('workspace')).plans.find(p=>p.id==='editable-ai').name,originalEditable.name);
 await page.locator('.step-input').fill(JSON.stringify(editedInput));await page.locator('#save-plan-top').click();await page.getByText('计划已保存',{exact:true}).waitFor();
 const editedSaved=(await api('workspace')).plans.find(p=>p.id==='editable-ai');assert.equal(editedSaved.source,'ai');assert.equal(editedSaved.name,'AI 计划手动修改验证');assert.equal(editedSaved.category,'手动编辑验证');assert.equal(editedSaved.description,'修改 AI 生成的计划后保存并重新打开');assert.equal(editedSaved.parameters[0].value,'manual-test');assert.equal(editedSaved.steps.length,1);assert.equal(editedSaved.steps[0].id,originalEditable.steps[0].id);assert.equal(editedSaved.steps[0].apiSnapshot.id,'POST:/fixture/create');assert.deepEqual(editedSaved.steps[0].input,editedInput);assert.equal(editedSaved.steps[0].extract[0].name,'createdId');assert.equal(editedSaved.steps[0].assertions.length,2);assert.equal(editedSaved.coverage[0].evidence,editedCoverage[0].evidence);assert.equal(editedSaved.coverage[0].scenario,'S01 手动修改');assert.deepEqual(counts,countsBeforeEdit);
 await page.reload();await page.locator('nav [data-view="plans"]').click();await page.locator('[data-plan="editable-ai"]').click();assert.equal(await page.locator('#plan-name').inputValue(),editedSaved.name);assert.equal(await page.locator('.step-api').inputValue(),'POST:/fixture/create');assert.deepEqual(JSON.parse(await page.locator('.step-input').inputValue()),editedInput);await page.screenshot({path:path.join(out,'manual-plan-edit.png'),fullPage:true});
 const editedRun=await api('plans/editable-ai/execute','POST');assert.equal(editedRun.passed,true);assert.equal(editedRun.steps[0].method,'POST');assert.ok(editedRun.steps[0].url.endsWith('/fixture/create'));assert.equal(editedRun.variables.createdId,'42');
 await page.locator('[data-plan="fixture"]').click();
 await page.locator('#plan-edit-env').click();await page.locator('#env-token').fill('shared-test-token');await page.locator('#env-headers').fill('{"X-Test":"keep"}');await page.getByRole('button',{name:'保存环境'}).click();await page.locator('#env-dialog').waitFor({state:'hidden'});
 const savedEnvironment=(await api('workspace')).environments.find(e=>e.id==='fixture');assert.equal(savedEnvironment.headers.token,'shared-test-token');assert.equal(savedEnvironment.headers['X-Test'],'keep');
 await api('apis/try?id='+encodeURIComponent('POST:/fixture/create'),'POST',{environmentId:'fixture',input:{body:{name:'token-test',addedAfterPlanSaved:'test'}}});assert.equal(receivedToken,'shared-test-token');
 await page.locator('nav [data-view="runs"]').click();await page.locator('[data-run="'+run.id+'"]').click();await page.getByRole('heading',{name:'本地自检 · 创建 → 查询'}).waitFor();await page.screenshot({path:path.join(out,'runs.png'),fullPage:true});
 await page.locator('nav [data-view="mcp"]').click();await page.getByRole('heading',{name:'MCP 连接'}).waitFor();
 await page.locator('nav [data-view="settings"]').click();await page.getByRole('heading',{name:'工作台设置'}).waitFor();
 await page.getByRole('button',{name:'环境配置',exact:true}).click();await page.locator('#env-name').waitFor({state:'visible'});await page.getByRole('button',{name:'关闭',exact:true}).click();
  const originalProject=(await api('projects')).find(p=>p.active);const newProject=await api('projects','POST',{name:'隔离测试项目'});assert.equal((await api('workspace')).apis.length,0);await api('projects/'+originalProject.id+'/activate','PUT',undefined,204);assert.ok((await api('workspace')).apis.some(a=>a.id==='POST:/fixture/create'));await api('projects/'+newProject.id+'/activate','PUT',undefined,204);assert.equal((await api('workspace')).apis.length,0);
 const sourceFixture=fs.mkdtempSync(path.join(out,'plan-source-'));
 fs.writeFileSync(path.join(sourceFixture,'Fixture.csproj'),'<Project Sdk="Microsoft.NET.Sdk.Web" />');
 fs.writeFileSync(path.join(sourceFixture,'Fixture.cs'),'// Fixture creates id 42, reads it using loginToken; fail returns 503 fixture failure; protected returns 403 permission denied.');
 const sourceProject=await api('projects','POST',{name:'源码场景计划验证',sourcePath:sourceFixture});await api('apis/import','POST',fixtureOpenApi);
 await api('environments/local','PUT',{name:'本地场景自检',baseUrl:'http://127.0.0.1:17883',headers:{},variables:{name:'test'}});
 const selectedApis=['GET:/fixture/fail','POST:/fixture/create','GET:/fixture/read','GET:/fixture/protected'];
 const contextResult=await rpc('tools/call',{name:'apiverify_generate_plan',arguments:{environment_id:'local',api_ids:selectedApis}});
 assert.equal(contextResult.result.isError,false,JSON.stringify(contextResult));const ctx=contextResult.result.structuredContent;
 assert.equal(ctx.mode,'client_ai');assert.equal(ctx.completed,false);assert.equal(ctx.input.basis,'sourceCode');assert.ok(ctx.instruction.includes('apiverify_create_plans'));assert.ok(ctx.instruction.includes('不是必填目录'));assert.ok(ctx.instruction.includes('数据正确性与一致性'));assert.ok(ctx.instruction.includes('资源生命周期与清理'));assert.ok(ctx.input.sources.length>0);assert.deepEqual([...ctx.selectedApiIds].sort(),selectedApis.sort());
 const normal=structuredClone(plan);delete normal.id;normal.name='创建后查询';normal.category='本项目的结果正确性';normal.steps.forEach(s=>s.scenario='S01 创建后查询');
 const dependency={name:'依赖服务失败',category:'外部依赖与故障处理',environmentId:'local',steps:[{...expectedError}]};
 const permission={name:'无权限访问',category:'身份、权限与数据隔离',environmentId:'local',steps:[{id:'permission',apiId:'GET:/fixture/protected',name:'验证权限拒绝',scenario:'S03 权限拒绝',input:{},extract:[],assertions:[{kind:'httpStatus',operator:'equals',expected:403}]}]};
 const anotherFlow=structuredClone(normal);anotherFlow.name='再次创建并检查结果';anotherFlow.steps.forEach(s=>s.scenario='S04 再次创建并查询');
 const plans=[normal,dependency,permission,anotherFlow];
 const coverage=plans.flatMap(p=>p.steps.map(s=>({apiId:s.apiId,category:p.category,scenario:s.scenario,evidence:'Fixture.cs: '+s.scenario,reason:''})));
 coverage.push({apiId:'GET:/fixture/protected',category:'待确认的跨账号权限',scenario:'',evidence:'Fixture.cs: 跨账号资源规则待明确',reason:'权限契约 <待确认>，本批未设计跨账号场景'});
 const args={project_id:ctx.projectId,revision:ctx.revision,environment_id:'local',api_ids:ctx.selectedApiIds,plans,coverage};
 const batchSchema=tools.find(t=>t.name==='apiverify_create_plans').inputSchema;assert.ok(batchSchema.properties.plans.items.properties.steps.items.properties.extract);assert.ok(batchSchema.properties.coverage.items.properties.category);assert.ok(batchSchema.properties.plans.items.required.includes('category'));assert.equal(batchSchema.properties.plans.items.properties.category.enum,undefined);assert.equal(batchSchema.properties.coverage.items.properties.category.enum,undefined);assert.ok(batchSchema.properties.plans.items.properties.steps.items.required.includes('scenario'));
 // Save all plans to the original project even if the active project changes.
 await api('projects/'+newProject.id+'/activate','PUT',undefined,204);
 const callsBeforeSave={...counts};const savedGenerated=await rpc('tools/call',{name:'apiverify_create_plans',arguments:args});
 assert.equal(savedGenerated.result.isError,false,JSON.stringify(savedGenerated));const savedBatch=savedGenerated.result.structuredContent;
 assert.equal(savedBatch.plans.length,plans.length);assert.equal(new Set(savedBatch.plans.map(p=>p.id)).size,plans.length);assert.equal((await api('workspace')).plans.length,0);assert.deepEqual(counts,callsBeforeSave);
 await api('projects/'+sourceProject.id+'/activate','PUT',undefined,204);assert.equal((await api('workspace')).plans.length,plans.length);
 const invalidBatch=structuredClone(args);invalidBatch.plans[2].steps[0].input={query:{id:'{{fromAnotherPlan}}'}};
 const failedBatch=await rpc('tools/call',{name:'apiverify_create_plans',arguments:invalidBatch});assert.equal(failedBatch.result.isError,true);assert.equal((await api('workspace')).plans.length,plans.length);
 const combined=structuredClone(args);combined.plans=[{...normal,steps:[...normal.steps,...dependency.steps,...permission.steps]}];
 assert.equal((await rpc('tools/call',{name:'apiverify_create_plans',arguments:combined})).result.isError,true);
 const incomplete=structuredClone(args);incomplete.coverage=incomplete.coverage.filter(c=>c.apiId!=='GET:/fixture/protected');
 assert.equal((await rpc('tools/call',{name:'apiverify_create_plans',arguments:incomplete})).result.isError,true);
 const emptyPlan=structuredClone(args);emptyPlan.plans[2].steps=[];assert.equal((await rpc('tools/call',{name:'apiverify_create_plans',arguments:emptyPlan})).result.isError,true);
 assert.equal((await api('workspace')).plans.length,plans.length);
 // Each plan can be executed by itself, in reverse order, with no cross-plan variables.
 for(const p of [...savedBatch.plans].reverse()){const r=await api('plans/'+p.id+'/execute','POST');assert.equal(r.passed,true,JSON.stringify(r));}
 await page.reload();await page.locator('nav [data-view="plans"]').click();
 for(const p of savedBatch.plans){await page.locator('[data-plan="'+p.id+'"]').click();assert.equal(await page.locator('#plan-name').inputValue(),p.name);assert.equal(await page.locator('#plan-category').inputValue(),p.category);assert.equal(await page.locator('.step-name').count(),p.steps.length);}
 await page.locator('[data-plan="'+savedBatch.plans[0].id+'"]').click();assert.equal(await page.locator('.plan-designed-coverage tbody tr').count(),2);assert.equal(await page.locator('.plan-omitted-coverage tbody tr').count(),1);assert.equal(await page.locator('.plan-omitted-coverage').getAttribute('open'),null);assert.equal(await page.locator('.step-name').count(),2);
 assert.ok((await page.locator('#plan-overview').innerText()).includes('本项目已保存 4 条计划 · 6 个步骤'));assert.ok((await page.locator('#plan-overview').innerText()).includes('另有 1 条未设计项'));assert.ok((await page.locator('#plan-overview').innerText()).includes('当前选中「创建后查询」：2 个步骤，另附 1 条未设计项'));assert.ok((await page.locator('[data-plan="'+savedBatch.plans[0].id+'"] small').innerText()).includes('附 1 项未设计'));await page.locator('#plan-overview a').click();assert.ok(new URL(page.url()).hash==='#steps');
 await page.getByText('当前计划 2 个步骤 · 2 条设计覆盖记录 · 附带 1 条未设计项。设计覆盖不代表已执行或通过。',{exact:true}).waitFor();await page.locator('.plan-omitted-coverage > summary').click();await page.locator('.plan-omitted-coverage').getByRole('cell').filter({hasText:'权限契约 <待确认>，本批未设计跨账号场景'}).waitFor();assert.equal(await page.locator('.plan-omitted-coverage script').count(),0);await page.locator('.plan-omitted-coverage > summary').click();await page.screenshot({path:path.join(out,'separated-plan-coverage.png'),fullPage:true});
 await page.locator('[data-plan="'+savedBatch.plans[1].id+'"]').click();assert.equal(await page.locator('.plan-omitted-coverage').count(),0);assert.equal(await page.locator('.plan-designed-coverage tbody tr').count(),1);
 assert.equal(await page.locator('.plan-category-group').count(),3);
 const resultsGroup=page.locator('.plan-category-group').filter({has:page.locator('summary').getByText(normal.category,{exact:false})});assert.equal(await resultsGroup.locator('[data-plan]').count(),2);
 assert.ok((await resultsGroup.locator('summary').innerText()).includes('2 条计划 · 4 步 · 1 项未设计'));
 await resultsGroup.locator('summary').click();assert.equal(await resultsGroup.locator('[data-plan]').first().isVisible(),false);await resultsGroup.locator('summary').click();
 await page.locator('#search').fill(normal.category);assert.equal(await page.locator('.plan-category-group').count(),1);assert.equal(await page.locator('[data-plan]').count(),2);await page.locator('#search').fill('');
 await page.screenshot({path:path.join(out,'classified-scene-plans.png'),fullPage:true});
 // Check the batch response handled by the page without contacting a real AI provider.
 let generatedRequest;await page.route('**/api/apiverify/ai/generate-plan',async route=>{generatedRequest=route.request().postDataJSON();await route.fulfill({json:savedBatch});});
 await page.getByText('✦ 基于代码生成多条场景计划',{exact:true}).click();await page.locator('#ai-goal').fill('基于代码分别生成正常、异常和权限校验计划');await page.locator('#generate-plan').click();
 await page.getByText('已在所属项目分别保存 4 条场景计划，可在左侧逐条查看和执行',{exact:true}).waitFor();assert.equal(generatedRequest.preferSourceCode,true);assert.equal(await page.locator('#plan-name').inputValue(),savedBatch.plans[0].name);
 await page.locator('#plan-category').fill('自定义分类 <结果核对>');await page.locator('#save-plan').click();await page.getByText('计划已保存',{exact:true}).waitFor();const renamedPlan=(await api('workspace')).plans.find(p=>p.id===savedBatch.plans[0].id);assert.equal(renamedPlan.category,'自定义分类 <结果核对>');assert.ok(renamedPlan.coverage.filter(c=>c.scenario).every(c=>c.category===renamedPlan.category));
 await page.reload();await page.locator('nav [data-view="plans"]').click();await page.locator('[data-plan="'+renamedPlan.id+'"]').click();assert.equal(await page.locator('#plan-category').inputValue(),renamedPlan.category);assert.equal(await page.locator('#sidebar .plan-category-group > summary').filter({hasText:renamedPlan.category}).count(),1);assert.equal(await page.locator('#sidebar script').count(),0);
 // Missing inputs do not remove the business workflow. Save, inspect and fill it later.
 const pending=structuredClone(normal);pending.name='待补参数仍保留创建与结果查询';pending.parameters=[{name:'recordName',description:'隔离测试记录名，字符串',value:null},{name:'expectedId',description:'本地fixture返回的ID，JSON整数',value:42}];
 pending.steps[0].input.body.name='{{recordName}}';pending.steps[1].assertions[0].expected='{{expectedId}}';
 const pendingArgs={...args,api_ids:['POST:/fixture/create','GET:/fixture/read'],plans:[pending],coverage:pending.steps.map(s=>({apiId:s.apiId,category:pending.category,scenario:s.scenario,evidence:'Fixture create followed by read'}))};
 const beforePending={...counts};const pendingResult=await rpc('tools/call',{name:'apiverify_create_plans',arguments:pendingArgs});assert.equal(pendingResult.result.isError,false,JSON.stringify(pendingResult));
 let pendingPlan=pendingResult.result.structuredContent.plans[0];assert.equal(pendingPlan.steps.length,2);assert.equal(pendingPlan.parameters[0].value,null);
 const notReady=await api('plans/'+pendingPlan.id+'/validate','POST');assert.equal(notReady.valid,false);assert.ok(notReady.errors.some(e=>e.includes('recordName')));
 await api('plans/'+pendingPlan.id+'/execute','POST',undefined,400);assert.deepEqual(counts,beforePending);
 const manualArgs=structuredClone(pendingArgs);manualArgs.plans[0].name='保留上传与等待的完整流程';manualArgs.plans[0].steps.splice(1,0,{id:'manual-wait',kind:'manual',apiId:'',name:'等待后台任务完成并检查结果文件',scenario:pending.steps[0].scenario,instructions:'使用本次创建ID等待任务成功，验证结果文件存在；超时应失败。来源 Fixture asynchronous workflow。',input:{},extract:[],assertions:[]});
 const manualResult=await rpc('tools/call',{name:'apiverify_create_plans',arguments:manualArgs});assert.equal(manualResult.result.isError,false,JSON.stringify(manualResult));const manualPlan=manualResult.result.structuredContent.plans[0];assert.equal(manualPlan.steps.length,3);assert.equal(manualPlan.steps[1].kind,'manual');
 const manualReady=await api('plans/'+manualPlan.id+'/validate','POST');assert.ok(manualReady.errors.some(e=>e.includes('人工衔接')));await api('plans/'+manualPlan.id+'/execute','POST',undefined,400);assert.deepEqual(counts,beforePending);
 const pendingSchema=batchSchema.properties.plans.items.properties;assert.ok(pendingSchema.parameters.items.properties.value);assert.ok(pendingSchema.steps.items.properties.kind.enum.includes('manual'));assert.ok(pendingSchema.steps.items.properties.instructions);
 await page.reload();await page.locator('nav [data-view="plans"]').click();await page.locator('[data-plan="'+pendingPlan.id+'"]').click();assert.ok((await page.locator('#plan-parameters').inputValue()).includes('recordName'));
 let executionCalls=0;page.on('request',r=>{if(r.url().endsWith('/execute'))executionCalls++;});
 await page.locator('#execute-plan').click();await page.getByText(/计划已保存，尚不能执行/).waitFor();assert.equal(executionCalls,0);assert.deepEqual(counts,beforePending);
 await page.locator('[data-plan="'+manualPlan.id+'"]').click();assert.equal(await page.locator('.step-kind').nth(1).inputValue(),'manual');assert.ok((await page.locator('.step-instructions').nth(1).inputValue()).includes('等待任务成功'));await page.screenshot({path:path.join(out,'pending-business-flow.png'),fullPage:true});
 await page.locator('[data-plan="'+pendingPlan.id+'"]').click();const filled=JSON.parse(await page.locator('#plan-parameters').inputValue());filled[0].value='user-filled-isolated-record';await page.locator('.parameter-advanced').evaluate(el=>el.open=true);await page.locator('#plan-parameters').fill(JSON.stringify(filled,null,2));await page.locator('#save-plan').click();await page.getByText('计划已保存',{exact:true}).waitFor();
 const afterFill=await api('plans/'+pendingPlan.id+'/validate','POST');assert.equal(afterFill.valid,true,JSON.stringify(afterFill));const filledRun=await api('plans/'+pendingPlan.id+'/execute','POST');assert.equal(filledRun.passed,true,JSON.stringify(filledRun));assert.equal(filledRun.steps.length,2);assert.equal(filledRun.variables.recordName,'***');
 await api('projects/'+originalProject.id+'/activate','PUT',undefined,204);assert.equal((await api('workspace')).plans.some(p=>savedBatch.plans.some(x=>x.id===p.id)),false);
 // Edit/delete only isolated test projects; verify data retention and no cross-project run writes.
 const managedSource=fs.mkdtempSync(path.join(out,'managed-source-'));fs.writeFileSync(path.join(managedSource,'Fixture.csproj'),'<Project Sdk="Microsoft.NET.Sdk.Web" />');
 const managed=await api('projects','POST',{name:'管理测试 <项目>'});await api('apis/import','POST',fixtureOpenApi);
 await api('environments/local','PUT',{name:'管理测试环境',baseUrl:'http://127.0.0.1:17883',headers:{},variables:{}});
 await api('plans/management-run','PUT',{id:'management-run',name:'管理测试运行',environmentId:'local',steps:[{id:'failure',apiId:'GET:/fixture/fail',name:'预期错误',input:{},extract:[],assertions:[{kind:'httpStatus',operator:'equals',expected:503}]}]});
 const beforeEdit=await api('workspace');
 await api('projects/'+managed.id,'PUT',{name:' '},400);
 await api('projects/'+managed.id,'PUT',{name:'x'.repeat(101)},400);
 await api('projects/'+managed.id,'PUT',{name:'不应保存',sourcePath:path.join(out,'missing-project-source')},400);
 assert.equal((await api('projects')).find(p=>p.id===managed.id).name,managed.name);
 await page.reload();await page.locator('#manage-projects').click();await page.locator('#project-dialog').waitFor({state:'visible'});
 assert.equal(await page.locator('#project-name').inputValue(),managed.name);assert.equal(await page.locator('#project-dialog script').count(),0);
 await page.locator('#project-name').fill('已编辑项目');await page.locator('#project-source').fill(path.join(out,'missing-project-source'));await page.locator('#save-project').click();
 await page.locator('#project-error').filter({hasText:'无法'}).waitFor();assert.equal(await page.locator('#project-dialog').isVisible(),true);
 await api('projects/'+managed.id,'PUT',{name:'重复绑定',sourcePath:sourceFixture},409);await page.locator('#project-source').fill(path.join(managedSource,'Fixture.csproj'));await page.locator('#save-project').click();await page.locator('#project-dialog').waitFor({state:'hidden'});
 let editedProject=(await api('projects')).find(p=>p.id===managed.id);assert.equal(editedProject.name,'已编辑项目');assert.equal(editedProject.sourcePath,path.join(managedSource,'Fixture.csproj'));
 let afterEdit=await api('workspace');for(const key of ['apis','environments','plans','runs'])assert.deepEqual(afterEdit[key],beforeEdit[key]);assert.equal(afterEdit.projectId,managed.id);
 await page.reload();await page.locator('#manage-projects').click();await page.locator('#project-dialog').waitFor({state:'visible'});assert.equal(await page.locator('#project-source').inputValue(),editedProject.sourcePath);await page.screenshot({path:path.join(out,'project-management.png'),fullPage:true});await page.locator('#close-project').click();
 // Editing an inactive project does not activate it; blank source unbinds it.
 await page.locator('#project-picker').selectOption(originalProject.id);await page.getByText('已切换项目',{exact:true}).waitFor();
 await page.locator('#manage-projects').click();await page.locator('#manage-project-picker').selectOption(managed.id);await page.locator('#project-source').fill('');await page.locator('#save-project').click();await page.locator('#project-dialog').waitFor({state:'hidden'});
 assert.equal((await api('workspace')).projectId,originalProject.id);assert.equal((await api('projects')).find(p=>p.id===managed.id).sourcePath,null);
 const originalRunCount=(await api('workspace')).runs.length;
 // Pause a fixture request, switch projects, then complete: the run belongs to its source project.
 await api('projects/'+managed.id+'/activate','PUT',undefined,204);
 let releaseRequest,requestStarted;let started=new Promise(r=>requestStarted=r);let held=new Promise(r=>releaseRequest=r);
 beforeFixtureResponse=async()=>{requestStarted();await held;};
 let running=api('plans/management-run/execute','POST');await started;await api('projects/'+originalProject.id+'/activate','PUT',undefined,204);releaseRequest();assert.equal((await running).passed,true);
 assert.equal((await api('workspace')).runs.length,originalRunCount);assert.equal((await api('projects')).find(p=>p.id===managed.id).runCount,1);
 // Cancel deletion first; accepting deletion of an inactive project leaves the active one intact.
 await page.reload();await page.locator('#manage-projects').click();await page.locator('#manage-project-picker').selectOption(managed.id);
 page.once('dialog',dialog=>dialog.dismiss());await page.locator('#delete-project').click();assert.ok((await api('projects')).some(p=>p.id===managed.id));
 page.once('dialog',async dialog=>{assert.ok(dialog.message().includes('全部接口、环境、计划和执行记录'));await dialog.accept();});await page.locator('#delete-project').click();await page.locator('#project-dialog').waitFor({state:'hidden'});
 assert.equal((await api('workspace')).projectId,originalProject.id);assert.equal((await api('projects')).some(p=>p.id===managed.id),false);await api('projects/'+managed.id+'/activate','PUT',undefined,404);
 // Delete the active project while a request is in flight; its result cannot enter the replacement project.
 const disposable=await api('projects','POST',{name:'运行中删除测试'});await api('apis/import','POST',fixtureOpenApi);
 await api('environments/local','PUT',{name:'删除测试环境',baseUrl:'http://127.0.0.1:17883',headers:{},variables:{}});
 await api('plans/management-run','PUT',beforeEdit.plans[0]);
 started=new Promise(r=>requestStarted=r);held=new Promise(r=>releaseRequest=r);beforeFixtureResponse=async()=>{requestStarted();await held;};
 running=api('plans/management-run/execute','POST');await started;
 await page.reload();await page.locator('#manage-projects').click();page.once('dialog',dialog=>dialog.accept());await page.locator('#delete-project').click();await page.locator('#project-dialog').waitFor({state:'hidden'});
 releaseRequest();assert.equal((await running).passed,true);assert.equal((await api('workspace')).projectId,originalProject.id);assert.equal((await api('workspace')).runs.length,originalRunCount);assert.equal((await api('projects')).some(p=>p.id===disposable.id),false);
 assert.equal(await page.locator('#project-picker').inputValue(),originalProject.id);assert.equal(fs.existsSync(path.join(sourceFixture,'Fixture.csproj')),true);
 assert.deepEqual(errors,[]);await browser.close();browser=null;
 const result={passed:true,initialApis:117,initialSchemas:69,mcpTools:tools.length,checks:['project edit and reload preserve ID and workspace data','invalid project edits leave saved state intact','edit inactive project and clear source binding without activating it','delete cancellation, active/inactive deletion and last-project protection','in-flight runs stay with their project and cannot leak after deletion','incremental import and notes','schema ref validation','undefined variables','sequential execution','array extraction','response assertions','saved flow preserves API schema snapshot after OpenAPI update','secret redaction','stop on failure','independent scenarios and skipped dependent steps','expected HTTP errors','scenario editor and coverage view','designed coverage separated from collapsed batch omissions with explicit counts','manual AI plan editing, step add/move/remove, coverage and reload persistence','replaced API refreshes snapshot and executes the selected route','invalid editor JSON leaves saved plan intact','manual save sends no API requests','MCP source-first multi-plan generation and atomic batch saving','project-derived categories without fixed directory','grouped sidebar, category search and custom category persistence','independent reverse-order plan execution','project-pinned batch persistence','UI handles multi-plan generation response','complete draft plans with pending inputs','manual business logic retained and blocked','readiness blocks all requests before any side effect','typed values and assertion references after user fills parameters','foreign origin blocked','MCP local access','all read tools','OpenAPI MCP sync','stdio bridge','five UI views and environment dialog'],requestsToBusinessService:0,liveAiProviderTested:false};fs.writeFileSync(path.join(out,'result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{fs.writeFileSync(path.join(out,'integration-host.log'),hostLog);if(browser)await browser.close();if(host)host.kill();fixture.close();});
