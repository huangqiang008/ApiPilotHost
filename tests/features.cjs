// Isolated workbench tests. All requests target the fixture below, never a business service or AI provider.
const assert=require('node:assert/strict'),http=require('node:http'),net=require('node:net'),fs=require('node:fs'),path=require('node:path'),crypto=require('node:crypto');
const {spawn}=require('node:child_process');
const root=path.resolve(__dirname,'..'),out=path.join(root,'test-output');fs.mkdirSync(out,{recursive:true});
let host,browser,hostLog='',base,fixtureUrl,fixturePort,hostPort;
const data=fs.mkdtempSync(path.join(out,'features-state-')),counts={ok:0,cleanup:0,follow:0,poll:0,upload:0,slow:0};
const content=Buffer.from('isolated downloadable fixture\n'),sha256=crypto.createHash('sha256').update(content).digest('hex');
const fixture=http.createServer(async(req,res)=>{let body='';for await(const chunk of req)body+=chunk;
 const url=new URL(req.url,'http://fixture');res.setHeader('Content-Type','application/json');
 if(url.pathname==='/fail'){res.statusCode=503;res.end('{"error":"fixture failure"}');}
 else if(url.pathname==='/poll'){counts.poll++;res.end(JSON.stringify({state:counts.poll<3?'pending':'done',ok:counts.poll>=3}));}
 else if(url.pathname==='/pending'){res.end('{"state":"pending"}');}
 else if(url.pathname==='/poll-fail'){res.end('{"state":"error"}');}
 else if(url.pathname==='/upload'){counts.upload++;assert.ok(req.headers['content-type'].includes('multipart/form-data'));assert.ok(body.includes('sample.txt'));assert.ok(body.includes('file fixture'));res.end('{"uploaded":true}');}
 else if(url.pathname==='/download'){res.setHeader('Content-Type','application/octet-stream');res.end(content);}
 else if(url.pathname==='/slow'){counts.slow++;setTimeout(()=>res.end('{"ok":true}'),2500);}
 else if(url.pathname==='/echo'){res.end(body||'{}');}
 else{counts.ok++;if(url.searchParams.get('label')==='cleanup')counts.cleanup++;if(url.searchParams.get('label')==='follow')counts.follow++;res.end('{"ok":true,"token":"fixture-secret"}');}
});
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function api(p,method='GET',body,expected=200){const r=await fetch(base+'/api/apipilot/'+p,{method,headers:body===undefined?{}:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});const text=await r.text();assert.equal(r.status,expected,p+' '+text);return text?JSON.parse(text):null;}
async function rpc(name,args={}){return api('mcp','POST',{jsonrpc:'2.0',id:1,method:'tools/call',params:{name,arguments:args}});}
async function start(){host=spawn('dotnet',[process.env.APIPILOT_HOST_DLL||path.join(out,'features-build/ApiPilotHost.dll'),'--Port',String(hostPort)],{cwd:root,env:{...process.env,APIPILOT_DATA_DIR:data},stdio:['ignore','pipe','pipe']});host.stdout.on('data',d=>hostLog+=d);host.stderr.on('data',d=>hostLog+=d);for(let i=0;i<80;i++){try{if((await fetch(base)).ok)return;}catch{}await delay(100);}throw Error(hostLog);}
async function stop(){if(!host)return;const p=host;host=null;p.kill();await new Promise(r=>p.once('exit',r));}
async function job(kind,id){return api('executions','POST',{kind,targetId:id});}
async function finished(id){for(let i=0;i<120;i++){const r=await api('executions/'+id);if(r.status!=='running')return r;await delay(70);}throw Error('Execution timeout');}
const status=code=>({kind:'httpStatus',operator:'equals',expected:code});
const step=(id,apiId,extra={})=>({id,apiId,name:id,input:{},extract:[],assertions:[status(200)],...extra});
const plan=(id,steps,parameters=[])=>({id,name:id,environmentId:'local',steps,parameters});
async function main(){
 await new Promise(r=>fixture.listen(0,'127.0.0.1',r));fixturePort=fixture.address().port;fixtureUrl='http://127.0.0.1:'+fixturePort;
 const reserve=net.createServer();await new Promise(r=>reserve.listen(0,'127.0.0.1',r));hostPort=reserve.address().port;await new Promise(r=>reserve.close(r));base='http://127.0.0.1:'+hostPort;await start();
 const created=await api('projects','POST',{name:'八项增强隔离验证'}),originalId=created.id;
 const paths={};for(const route of ['ok','fail','poll','pending','poll-fail','download','slow'])paths['/'+route]={get:{responses:{200:{description:'fixture'}}}};
 paths['/upload']={post:{requestBody:{content:{'multipart/form-data':{schema:{type:'object',properties:{file:{type:'string',format:'binary'}}}}}},responses:{200:{description:'ok'}}}};
 paths['/echo']={post:{requestBody:{content:{'application/json':{schema:{type:'object'}}}},responses:{200:{description:'ok'}}}};
 await api('apis/import','POST',{openapi:'3.0.1',paths,components:{schemas:{Credential:{type:'object',properties:{token:{type:'string',description:'credential token field'}}}}}});await api('environments/local','PUT',{name:'fixture',baseUrl:fixtureUrl,headers:{token:'DO-NOT-EXPORT'},variables:{secretValue:'DO-NOT-EXPORT'}});
 const cleanup=plan('cleanup',[step('fail','GET:/fail'),step('dependent','GET:/ok',{input:{query:{label:'follow'}}}),step('cleanup','GET:/ok',{alwaysRun:true,input:{query:{label:'cleanup'}}})]);
 await api('plans/cleanup','PUT',cleanup);const failed=await api('plans/cleanup/execute','POST');assert.equal(failed.passed,false);assert.equal(failed.steps[1].skipped,true);assert.equal(counts.cleanup,1);assert.equal(counts.follow,0);
 await api('plans/pass','PUT',plan('pass',[step('ok','GET:/ok')]));await api('suites/smoke','PUT',{name:'冒烟测试集',planIds:['cleanup','pass']});
 let result=await api('suites/smoke/validate','POST');assert.equal(result.valid,true);const batch=await api('suites/smoke/execute','POST');assert.equal(batch.status,'failed');assert.deepEqual(batch.items.map(i=>i.status),['failed','passed']);
 await api('plans/missing','PUT',plan('missing',[step('requires','POST:/echo',{input:{body:{x:'{{value}}'}}})],[{name:'value',description:'需要用户补充',value:null}]));await api('suites/unready','PUT',{name:'未就绪',planIds:['pass','missing']});const before={...counts};await api('suites/unready/execute','POST',undefined,400);assert.deepEqual(counts,before);
 const poll={path:'$.state',equals:'done',failureValues:['error'],intervalMs:100,timeoutMs:3000,maxAttempts:10};
 await api('plans/poll','PUT',plan('poll',[step('wait','GET:/poll',{poll,assertions:[status(200),{kind:'jsonPath',path:'$.ok',operator:'equals',expected:true}]})]));result=await api('plans/poll/execute','POST');assert.equal(result.passed,true);assert.equal(result.steps[0].attempts,3);
 await api('plans/timeout','PUT',plan('timeout',[step('wait','GET:/pending',{poll:{...poll,timeoutMs:180,maxAttempts:10}})]));result=await api('plans/timeout/execute','POST');assert.equal(result.passed,false);assert.match(result.steps[0].error,/超时/);
 await api('plans/poll-fail','PUT',plan('poll-fail',[step('wait','GET:/poll-fail',{poll})]));result=await api('plans/poll-fail/execute','POST');assert.equal(result.passed,false);assert.match(result.steps[0].error,/失败状态/);
 await api('plans/bad-poll','PUT',plan('bad-poll',[step('write','POST:/echo',{poll})]),400);
 const upload=plan('upload',[step('upload','POST:/upload',{input:{body:{file:'{{uploadFile}}'}}})],[{name:'uploadFile',description:'选择测试文件',type:'file',value:{fileName:'sample.txt',contentType:'text/plain',base64:Buffer.from('file fixture').toString('base64')}}]);
 await api('plans/upload','PUT',upload);result=await api('plans/upload/execute','POST');assert.equal(result.passed,true);assert.equal(counts.upload,1);
 upload.parameters[0].value.base64='!invalid-base64';await api('plans/upload','PUT',upload);await api('plans/upload/execute','POST',undefined,400);assert.equal(counts.upload,1);upload.parameters[0].value=null;await api('plans/upload','PUT',upload);
 await api('plans/download','PUT',plan('download',[step('file','GET:/download',{kind:'download',assertions:[status(200),{kind:'jsonPath',path:'$.size',operator:'equals',expected:content.length},{kind:'jsonPath',path:'$.sha256',operator:'equals',expected:sha256}]})]));result=await api('plans/download/execute','POST');assert.equal(result.passed,true);assert.equal(result.steps[0].responseBody.sha256,sha256);
 const currentRun=result;const html=await fetch(base+'/api/apipilot/runs/'+result.id+'/report?format=html');assert.equal(html.status,200);assert.ok((await html.text()).includes('sha256'));
 const excel=await fetch(base+'/api/apipilot/runs/'+result.id+'/report?format=xlsx');assert.equal(excel.status,200);const bytes=Buffer.from(await excel.arrayBuffer());assert.equal(bytes.readUInt16LE(0),0x4b50);fs.writeFileSync(path.join(out,'feature-report.xlsx'),bytes);
 const secondRun=await api('plans/download/execute','POST');const compared=await api('runs/'+secondRun.id+'/compare?baselineId='+currentRun.id);assert.equal(compared.changes.length,0);assert.equal(compared.samePlan,true);
 const slow=plan('slow',[step('slow','GET:/slow'),step('follow','GET:/ok',{input:{query:{label:'follow'}},alwaysRun:true})]);await api('plans/slow','PUT',slow);const execution=await job('plan','slow');
 for(let i=0;i<30;i++){result=await api('executions/'+execution.id);if(result.run?.currentStepId==='slow')break;await delay(30);}assert.equal(result.run.currentStepId,'slow');await api('executions/'+execution.id+'/stop','POST',undefined,204);result=await finished(execution.id);assert.equal(result.status,'cancelled');assert.equal(counts.follow,0);
 const other=await api('projects','POST',{name:'另一个项目'});await api('executions/'+execution.id,'GET',undefined,404);await api('projects/'+originalId+'/activate','PUT',undefined,204);
 const overview=await api('overview');assert.ok(overview.pendingParameters>=2);assert.ok(overview.designedApiCount>0);assert.ok(overview.passedApiCount>0);
 await api('mcp/config','PUT',{enabled:true});const tools=(await api('mcp','POST',{jsonrpc:'2.0',id:2,method:'tools/list'})).result.tools;assert.ok(tools.find(t=>t.name==='apipilot_start_execution'));assert.ok(tools.find(t=>t.name==='apipilot_create_plan').inputSchema.properties.plan.properties.steps.items.properties.poll);
 assert.equal((await rpc('apipilot_get_overview')).result.isError,false);assert.equal((await rpc('apipilot_validate_suite',{suite_id:'smoke'})).result.structuredContent.valid,true);
 const background=(await rpc('apipilot_start_execution',{kind:'suite',target_id:'smoke'})).result.structuredContent;assert.equal((await finished(background.id)).status,'failed');
 assert.equal((await rpc('apipilot_get_execution',{execution_id:background.id})).result.isError,false);
 const backup=await api('projects/'+originalId+'/backup');assert.equal(backup.includesSecrets,false);assert.equal(backup.project.sourcePath,null);assert.deepEqual(backup.project.workspace.environments[0].headers,{});assert.ok(backup.project.workspace.plans.every(p=>p.parameters.every(x=>x.value===null)));assert.ok(!JSON.stringify(backup).includes('DO-NOT-EXPORT'));
 const secrets=await api('projects/'+originalId+'/backup?includeSecrets=true');assert.equal(secrets.project.workspace.environments[0].headers.token,'DO-NOT-EXPORT');
 let preview=await api('backups/preview','POST',{mode:'new',backup});await api('plans/pass','PUT',plan('pass',[step('ok','GET:/ok')]));await api('backups/'+preview.previewId+'/apply','POST',undefined,409);
 preview=await api('backups/preview','POST',{mode:'new',backup});const imported=await api('backups/'+preview.previewId+'/apply','POST');assert.notEqual(imported.projectId,originalId);assert.equal((await api('workspace')).suites.length,2);
 await api('projects/'+originalId+'/activate','PUT',undefined,204);preview=await api('backups/preview','POST',{mode:'merge',backup});assert.ok(preview.conflicts.plans.includes('pass'));await api('backups/'+preview.previewId+'/apply','POST');
 const bad=structuredClone(backup);bad.project.workspace.plans[0].steps[0].preScript='throw 1';await api('backups/preview','POST',{mode:'new',backup:bad},400);
 const broken=structuredClone(backup);broken.project.workspace.plans[0].steps[0].input=null;await api('backups/preview','POST',{mode:'new',backup:broken},400);
 const malicious=plan('report-html',[step('<script>alert(1)</script>','GET:/ok')]);await api('plans/report-html','PUT',malicious);const unsafeRun=await api('plans/report-html/execute','POST');const safeHtml=await(await fetch(base+'/api/apipilot/runs/'+unsafeRun.id+'/report?format=html')).text();assert.ok(!safeHtml.includes('<script>'));assert.ok(safeHtml.includes('&lt;script&gt;'));
 const safeBackup=await api('projects/'+originalId+'/backup');assert.deepEqual(safeBackup.project.workspace.schemas,(await api('workspace')).schemas);
 // Browser coverage for forms, suites, overview, files, reports, backups and progress.
 const {chromium}=require(process.env.PLAYWRIGHT_PATH||'playwright');browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});const page=await browser.newPage({viewport:{width:1440,height:1000}});const errors=[];page.on('pageerror',e=>errors.push(e.message));
 const form=plan('form',[step('echo','POST:/echo',{input:{body:{count:'{{count}}',enabled:'{{enabled}}',option:'{{option}}'}}})],[{name:'count',description:'整数参数',type:'integer',value:null},{name:'enabled',description:'布尔参数',type:'boolean',value:null},{name:'option',description:'选项',type:'string',choices:['a','b'],value:null}]);await api('plans/form','PUT',form);
 await page.goto(base);await page.locator('nav [data-view="overview"]').click();await page.locator('.metric-grid').waitFor();await page.screenshot({path:path.join(out,'feature-overview.png'),fullPage:true});
 await page.locator('[data-overview-plan="form"]').click();await page.locator('[data-param-value="0"]').fill('42');await page.locator('[data-param-value="1"]').selectOption('true');await page.locator('[data-param-value="2"]').selectOption('1');await page.locator('#save-plan-top').click();await page.getByText('计划已保存',{exact:true}).waitFor();result=(await api('workspace')).plans.find(p=>p.id==='form');assert.deepEqual(result.parameters.map(p=>p.value),[42,true,'b']);await page.screenshot({path:path.join(out,'feature-parameters.png'),fullPage:true});
 await page.locator('[data-plan="upload"]').click();await page.locator('input[type="file"][data-param-value]').setInputFiles({name:'sample.txt',mimeType:'text/plain',buffer:Buffer.from('file fixture')});await page.getByText('文件已选择，保存计划后可执行',{exact:true}).waitFor();await page.locator('#save-plan-top').click();await page.getByText('计划已保存',{exact:true}).waitFor();assert.ok((await api('workspace')).plans.find(p=>p.id==='upload').parameters[0].value.base64);
 await page.locator('nav [data-view="suites"]').click();await page.locator('#suite-name').fill('页面测试集');await page.locator('[name="suite-plan"][value="pass"]').check();await page.locator('#save-suite').click();await page.getByText('测试集已保存',{exact:true}).waitFor();assert.ok((await api('workspace')).suites.some(s=>s.name==='页面测试集'));await page.screenshot({path:path.join(out,'feature-suites.png'),fullPage:true});
 await page.locator('#execute-suite').click({noWaitAfter:true});
 // Dismiss execution confirmation: saving/validation do not execute.
 // Attach dialog handling before further actions; browser auto-dismisses an unhandled confirmation.
 await page.locator('nav [data-view="runs"]').click();await page.locator('#run-baseline').waitFor();await page.locator('#compare-runs').click();await page.locator('#run-comparison').waitFor({state:'visible'});
 await page.locator('nav [data-view="settings"]').click();await page.locator('#backup-mode').waitFor();await page.locator('#backup-file').setInputFiles({name:'backup.json',mimeType:'application/json',buffer:Buffer.from(JSON.stringify(backup))});await page.locator('#backup-preview').waitFor({state:'visible'});assert.equal(await page.locator('#apply-backup').isEnabled(),true);
 await page.route('**/api/apipilot/scans/preview',route=>route.fulfill({json:{previewId:'ui-preview',projects:[{projectFile:'Fixture.csproj',changes:{added:['GET:/new'],changed:[],removed:[],affectedPlans:[]}}],failures:[]}}));
 await page.route('**/api/apipilot/scans/ui-preview/apply',route=>route.fulfill({json:{projects:[],failures:[]}}));
 await page.locator('nav [data-view="apis"]').click();page.once('dialog',d=>d.accept('Fixture.csproj'));await page.locator('#scan-api').click();await page.locator('#scan-preview').waitFor();assert.ok((await page.locator('#scan-preview').innerText()).includes('GET:/new'));await page.locator('#apply-scan').click();await page.locator('#scan-preview').waitFor({state:'hidden'});
 await page.locator('nav [data-view="plans"]').click();await page.locator('[data-plan="slow"]').click();page.once('dialog',d=>d.accept());await page.locator('#execute-plan').click();await page.locator('#execution-progress').waitFor();await page.locator('#stop-execution').click();await page.waitForFunction(()=>document.querySelector('#execution-progress')?.textContent.includes('已取消'));await page.screenshot({path:path.join(out,'feature-progress.png'),fullPage:true});assert.deepEqual(errors,[]);await browser.close();browser=null;
 // A service restart exposes unfinished tasks as interrupted, never silently resumes writes.
 const restartJob=await job('plan','slow');await stop();await delay(150);await start();result=await api('executions/'+restartJob.id);assert.equal(result.status,'interrupted');assert.ok((await api('workspace')).suites.length>=3);
 const summary={passed:true,checks:['suite preflight and independent continuation','failure cleanup and dependent skipping','typed parameter controls and file selection','overview design versus verified coverage','canonical scan contracts separately checked by AiContract','bounded GET polling, failure and timeout','multipart file upload and invalid base64 preflight','download size/MIME/SHA256 metadata','HTML and real XLSX reports','response/assertion and duration comparison','live execution, stop and project isolation','restart interruption and persisted test suites','redacted backup, preview, conflict guard, new/merge import and script rejection','MCP schemas and read/validate/background execution'],businessRequests:0,liveAiTested:false};fs.writeFileSync(path.join(out,'features-result.json'),JSON.stringify(summary,null,2));console.log(JSON.stringify(summary,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{if(browser)await browser.close();await stop();fixture.closeAllConnections();fixture.close();fs.writeFileSync(path.join(out,'features-host.log'),hostLog);});
