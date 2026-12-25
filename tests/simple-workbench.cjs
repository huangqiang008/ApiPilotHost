const { choose, selectedText, confirmClick } = require('./element-controls.cjs')
const checkLayout = require('./responsive-layout.cjs')
// Current product contract: six menus, nine tools; all network calls target local fixtures.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),http=require('node:http'),net=require('node:net');
const {spawn,spawnSync}=require('node:child_process');
const root=path.resolve(__dirname,'..'),out=path.join(root,'test-output');
// Keep screenshots and logs under test-output even when the fixture workspace is on a different volume.
const state=fs.mkdtempSync(path.join(process.env.TESTPILOT_TEST_STATE_ROOT||out,'simple-state-'));
const source=fs.mkdtempSync(path.join(require('node:os').tmpdir(),'testpilot-simple-source-'));
let selectedProject='local';
let host,browser,base,log='',cookie='';let writes=0,uploads=0,reads=0,largeUploadBytes=0;const roleRequests=[];
let createdSeed=false, removedSeeds=0;
const fixture=http.createServer(async(req,res)=>{let body='';for await(const chunk of req)body+=chunk;res.setHeader('content-type','application/json');
 const url=new URL(req.url,'http://fixture');if(url.pathname==='/Test/create'){assert.equal(req.headers.token,'SECRET-TOKEN');writes++;const input=JSON.parse(body);assert.equal(typeof input.count,'number');assert.equal(typeof input.enabled,'boolean');res.end(JSON.stringify({id:42,count:input.count}));}
 else if(url.pathname==='/Seed/fixture' && req.method==='POST'){assert.equal(createdSeed,false);createdSeed=true;res.end('{"id":87}');}
 else if(url.pathname==='/Seed/fixture' && req.method==='DELETE'){assert.ok(createdSeed);assert.equal(url.search,'?id=87');removedSeeds++;createdSeed=false;res.end('{"ok":true}');}
 else if(url.pathname==='/Test/read'){reads++;assert.equal(url.searchParams.get('id'),'42');res.end('{"id":42}');}
 else if(url.pathname==='/Test/upload'){uploads++;assert.ok(req.headers['content-type'].includes('multipart/form-data'));assert.ok(body.includes('sample.txt'));assert.ok(body.includes('file-fixture'));largeUploadBytes=Buffer.byteLength(body);res.end('{"uploaded":true}');}
 else if(url.pathname==='/Test/slow'){setTimeout(()=>res.end('{"ok":true}'),2000);}
 else if(url.pathname==='/Test/download'){res.setHeader('content-type','application/octet-stream');res.end('fixture file');}
 else{if(url.pathname==='/public/catalog')roleRequests.push({token:req.headers.token??null,authorization:req.headers.authorization??null,cookie:req.headers.cookie??null});res.end('{"ok":true}');}});
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function freePort(){const s=net.createServer();await new Promise(r=>s.listen(0,'127.0.0.1',r));const p=s.address().port;await new Promise(r=>s.close(r));return p;}
async function api(p,method='GET',body,status=200){
 if((method==='GET'||p.endsWith('/validate')||p.endsWith('/stop')) && /^(workspace|results|overview|preparations|plans|runs|executions)([/?]|$)/.test(p)&&!p.includes('projectId='))p+=(p.includes('?')?'&':'?')+'projectId='+encodeURIComponent(selectedProject);
 if(method==='PUT'&&p.startsWith('environments/')&&!p.includes('?')){
  const w=await api('workspace');
  p+='?projectId='+encodeURIComponent(w.projectId)+'&revision='+encodeURIComponent(w.environmentRevision);
 }
 const r=await fetch(base+'/api/testpilot/'+p,{method,headers:{Cookie:cookie,...(body===undefined?{}:{'content-type':'application/json'})},body:body===undefined?undefined:JSON.stringify(body)});const text=await r.text();assert.equal(r.status,status,p+': '+text);return text?JSON.parse(text):null;}
async function rpc(name,args={},error=false){
 if(name!=='testpilot_list_projects'&&(name!=='testpilot_scan_apis'||(!args.source_path&&args.action==='preview')))args={project_id:selectedProject,...args};
 if(name==='testpilot_execute_plan'&&!args.revision){
  const check=(await rpc('testpilot_validate_plan',{plan_id:args.plan_id}));
  args={...args,project_id:check.projectId,revision:check.revision};
 }
 const r=await api('mcp','POST',{jsonrpc:'2.0',id:1,method:'tools/call',params:{name,arguments:args}});assert.equal(r.result.isError,error,JSON.stringify(r));return r.result.structuredContent;}
async function context(args={}){return rpc('testpilot_get_plan_context',args);}
const status=n=>({kind:'httpStatus',operator:'equals',expected:n});
const step=(id,apiId,extra={})=>({id,apiId,name:id,input:{},extract:[],assertions:[status(200)],...extra});
const plan=(name,steps,parameters=[])=>({name,category:'核心业务',description:'需求：完整创建查询链路；前序ID传递，检查业务结果。',environmentId:'local',parameters,steps});
async function save(plans,ctx,extra={}){ctx??=await context();return rpc('testpilot_save_plans',{project_id:ctx.projectId,revision:ctx.revision,plans,...extra});}
async function finished(id){for(let i=0;i<100;i++){const e=await rpc('testpilot_execution',{action:'get',execution_id:id});if(e.status!=='running')return e;await delay(50);}throw Error('execution timeout');}
async function pageLayoutChecks(page){
 for(const width of [1440,900,640]){
  await page.setViewportSize({width,height:1000});
  for(const view of ['overview','mcp','settings','apis','plans','runs']){
   await page.locator(`nav [data-view="${view}"]`).click();
   const sidebar=['apis','plans','runs'].includes(view);assert.equal(await page.locator('aside').isVisible(),sidebar);
   const boxes=await page.evaluate(()=>Object.fromEntries(['nav','aside','main'].map(selector=>{const box=document.querySelector(selector==='main'?'#main':selector).getBoundingClientRect();return [selector,{left:box.left,right:box.right}];})));
   assert.ok(Math.abs(boxes.main.left-(sidebar?boxes.aside.right:boxes.nav.right))<1,view+' retains an empty sidebar column');
   assert.ok(Math.abs(boxes.main.right-width)<1,view+' does not fill available width');
   if(width===1440&&!sidebar)await page.screenshot({path:path.join(out,'wide-'+view+'.png'),fullPage:true});
  }
 }
 await page.setViewportSize({width:1440,height:1000});
 console.log('PASS: overview/MCP/settings use full content width; APIs/plans/runs retain sidebar at desktop/tablet/narrow sizes.');
}
async function groupControlsChecks(page,view,selector,query){
 await page.locator(`nav [data-view="${view}"]`).click();await page.locator(selector).first().waitFor();assert.equal(await page.locator(selector+':has(> .el-collapse-item.is-active)').count(),0);
 await page.locator('#expand-groups').click();assert.equal(await page.locator(selector+':has(> .el-collapse-item.is-active)').count(),await page.locator(selector).count());
 await page.locator('#collapse-groups').click();assert.equal(await page.locator(selector+':has(> .el-collapse-item.is-active)').count(),0);
 await page.locator('#search').fill(query);await page.locator(selector+':has(> .el-collapse-item.is-active)').first().waitFor();await page.locator('#search').fill('');await page.locator(selector).first().waitFor();assert.equal(await page.locator(selector+':has(> .el-collapse-item.is-active)').count(),0);
 await page.locator(selector+' > .el-collapse-item > .el-collapse-item__header').first().press('Enter');assert.equal(await page.locator(selector+':has(> .el-collapse-item.is-active)').count(),1);
 await page.locator('#search').fill(query);await page.locator('#search').fill('');await page.locator(selector).first().waitFor();assert.equal(await page.locator(selector+':has(> .el-collapse-item.is-active)').count(),1);
 await page.locator('#expand-groups').click();
 console.log('PASS: '+view+' defaults collapsed; expand/collapse all, search restoration and keyboard toggle.');
}
async function runHistoryChecks(page){
 const before={writes,reads,uploads},history=(await api('workspace')).runs;
 assert.ok(history.every(r=>r.planCategory!=null&&r.environmentId==='local'&&r.environmentName==='隔离测试环境'));
 await groupControlsChecks(page,'runs','.run-category-group','核心业务');
 await page.locator('#toggle-run-filters').click();await choose(page.locator('#run-status-filter'),'失败');const failed=history.filter(r=>r.status==='failed');await page.waitForFunction(n=>document.querySelectorAll('[data-run]').length===n,failed.length);
 await choose(page.locator('#run-time-filter'),'今天');await page.locator('#toggle-run-filters').click();await page.waitForFunction(n=>document.querySelectorAll('[data-run]').length===n,failed.length);
 await page.locator('[data-run]').first().click();await page.locator('#run-context').getByText(/批量验证 <结果>/).waitFor();assert.ok((await page.locator('#run-context').innerText()).includes('隔离测试环境'));assert.equal(await page.locator('#run-context script').count(),0);
 await page.screenshot({path:path.join(out,'run-categories.png'),fullPage:true});
 await page.locator('#toggle-run-filters').click();await choose(page.locator('#run-status-filter'),'已取消');await page.locator('#toggle-run-filters').click();await page.waitForFunction(n=>document.querySelectorAll('[data-run]').length===n,history.filter(r=>r.status==='cancelled').length);await page.locator('[data-run]').first().click();assert.equal(await page.locator('[data-run] .fail').count(),0);assert.ok((await page.locator('#counts').innerText()).includes('0 次失败'));assert.equal(await page.locator('#main .section-head > span').innerText(),'已取消');
 await page.locator('#search').fill('不存在的执行记录');await page.locator('#main').getByText(/没有符合搜索或筛选条件/).waitFor();assert.equal(await page.locator('[data-run]').count(),0);assert.ok((await page.locator('#main').innerText()).includes('没有符合搜索或筛选条件'));assert.equal(await page.locator('.report-link').count(),0);
 await page.locator('#search').fill('');await page.locator('#toggle-run-filters').click();await choose(page.locator('#run-status-filter'),'全部结果');await choose(page.locator('#run-time-filter'),'全部时间');await page.locator('#toggle-run-filters').click();
 const savedFailure=failed[0],c=await context({plan_id:savedFailure.planId});c.plan.category='修改后的分类';await save([c.plan],c);
 await page.locator('#refresh').click();await page.locator('#refresh:not([disabled])').waitFor();assert.equal((await api('workspace')).runs.find(r=>r.id===savedFailure.id).planCategory,savedFailure.planCategory);
 await page.locator('#search').fill(savedFailure.planCategory);await page.locator('[data-run]').first().waitFor();await page.locator(`[data-run="${savedFailure.id}"]`).click();assert.ok((await page.locator('#run-context').innerText()).includes(savedFailure.planCategory));
 const html=await (await fetch(base+'/api/testpilot/runs/'+savedFailure.id+'/report?format=html&projectId='+selectedProject,{headers:{Cookie:cookie}})).text();assert.ok(html.includes('批量验证 &lt;结果&gt;'));assert.ok(html.includes('隔离测试环境'));assert.ok(!html.includes('修改后的分类'));
 // Opening a known report from the overview resets incompatible history filters.
 await page.locator('#search').fill('');await page.locator('#toggle-run-filters').click();await choose(page.locator('#run-status-filter'),'已取消');await page.locator('#toggle-run-filters').click();await page.locator('nav [data-view="overview"]').click();await page.locator('[data-open-run]').first().click();await page.locator('.report-link').waitFor();await page.locator('#toggle-run-filters').click();assert.equal(await selectedText(page.locator('#run-status-filter')),'全部结果');
 await page.reload();await page.locator('nav [data-view="runs"]').click();assert.equal(await page.locator('.run-category-group:has(> .el-collapse-item.is-active)').count(),0);await page.locator('#toggle-run-filters').click();assert.equal(await selectedText(page.locator('#run-status-filter')),'全部结果');
 assert.deepEqual({writes,reads,uploads},before);
 console.log('PASS: run category snapshots, grouped filters/counts, cancelled styling, empty state, escaped report metadata, plan rename, report navigation and reload.');
}
async function batchChecks(page,id,uploadId){
 const bad=plan('批次失败仍继续',[step('read','GET:/Test/read',{input:{query:{id:42}},assertions:[status(418)]})]);
 bad.category='批量验证 <结果>';const failureId=(await save([bad])).plans[0].id;
 const prep=await api('executions/batch-preparation');const before={writes,reads,uploads};
 assert.ok(prep.items.find(i=>i.planId===uploadId).errors.length);
 await api('executions','POST',{kind:'batch',projectId:prep.projectId,revision:prep.revision,planIds:[id,uploadId]},400);
 assert.deepEqual({writes,reads,uploads},before);
 await page.locator('nav [data-view="plans"]').click();await page.locator('#prepare-batch').click();await page.locator('#start-batch').waitFor();
 assert.equal(await page.locator('#start-batch').isDisabled(),true);assert.equal(await page.locator(`[data-batch-plan="${uploadId}"]`).locator('input').isDisabled(),true);
 assert.equal(await page.locator('.batch-category').filter({hasText:'批量验证 <结果>'}).count(),1);assert.equal(await page.locator('.batch-category script').count(),0);
 await page.locator('.batch-category').filter({hasText:'核心业务'}).locator('[data-batch-category]').click();assert.equal(await page.locator('[data-batch-plan] input:checked').count(),2);assert.equal(await page.locator(`[data-batch-plan="${uploadId}"]`).locator('input').isChecked(),false);await page.locator('#batch-clear').click();
 await page.locator('#batch-select-ready').click();assert.ok(await page.locator('[data-batch-plan] input:checked').count()>0);await page.locator('#batch-clear').click();assert.equal(await page.locator('[data-batch-plan] input:checked').count(),0);
 await page.locator(`[data-batch-plan="${id}"]`).click();await page.locator(`[data-batch-plan="${failureId}"]`).click();
 assert.ok((await page.locator('#batch-count').innerText()).includes('已选 2 条'));
 await page.screenshot({path:path.join(out,'batch-preparation.png'),fullPage:true});
 await checkLayout(page,'batch');
 await confirmClick(page,'#start-batch',false);assert.deepEqual({writes,reads,uploads},before);
 await confirmClick(page,'#start-batch',true,'2 条计划','127.0.0.1');
 await page.waitForFunction(()=>document.querySelector('#execution-progress h2')?.textContent.includes('失败'));
 assert.ok((await page.locator('#execution-progress').innerText()).includes('1 条通过 · 1 条失败'));
 assert.equal((await api('results/batches'))[0].coverage.status,'not_collected');
 assert.equal(await page.locator('[data-execution-run]').count(),2);assert.equal(writes,before.writes+1);assert.equal(reads,before.reads+2);assert.equal(uploads,before.uploads);
 await page.screenshot({path:path.join(out,'batch-plan.png'),fullPage:true});
 await checkLayout(page,'progress');
 await page.locator('[data-execution-run]').first().click();await page.getByRole('link',{name:'导出HTML报告'}).waitFor();await page.locator('#close-progress').click();
 await page.locator('nav [data-view="plans"]').click();await page.locator('#prepare-batch').click();await page.locator('#start-batch').waitFor();await page.locator(`[data-batch-plan="${id}"]`).click();
 // A plan changed after review must not run with the old confirmation context.
 const c=await context({plan_id:id});c.plan.description+=' 更新批次版本';await save([c.plan],c);
 const unchanged={writes,reads,uploads};await page.locator('#start-batch').click();await page.getByText('计划或环境已变化，请重新检查。',{exact:true}).waitFor();assert.deepEqual({writes,reads,uploads},unchanged);
 await page.locator('#batch-recheck').click();await page.locator('#batch-count').getByText('已选 0 条 · 每批最多 100 条',{exact:true}).waitFor();
 console.log('PASS: batch category selection, readiness exclusions, confirmation cancellation, sequential results/reports and stale revision rejection.');
}
async function generationChecks(page){
 const callsBefore={writes,reads,uploads};
 const ctx=await context({environment_id:'local',generation_mode:'selfTest',goal:'读取功能开发自测',reference_material:'需求 R1 v2：返回创建后的原始ID',changes:'TestController.Read'});
 assert.equal(ctx.generationMode,'selfTest');assert.ok(ctx.context.sources.length);assert.equal(ctx.context.testCases.length,0);assert.ok(ctx.referenceMaterial.includes('R1'));assert.equal(ctx.changes,'TestController.Read');
 const cases=await context({environment_id:'local',generation_mode:'testCases',test_cases:'TC-1 v3：读取已有资源返回原ID'});
 assert.equal(cases.generationMode,'testCases');assert.equal(cases.context.basis,'testCases');assert.ok(cases.context.sources.length);assert.ok(cases.context.testCases[0].text.includes('TC-1'));
 for(const result of [ctx,cases]){assert.ok(result.instruction.includes('不生成单元测试'));assert.ok(result.instruction.includes('接口数量不是判断标准'));assert.ok(result.instruction.includes('不将纯单元测试列为generation.gaps'));}
 const overview=await context(),filtered=await context({keyword:'读取'});
 assert.equal(filtered.instruction,overview.instruction);
 assert.ok(overview.instruction.includes('plan_id')&&overview.instruction.includes('environment_id'));
 assert.ok(overview.instruction.length<ctx.instruction.length/2);
 assert.equal(overview.revision,ctx.revision);
 assert.equal(overview.projectId,ctx.projectId);
 for(const result of [overview,ctx,cases])assert.ok(result.instruction.includes('用户明确要求'));
 function checkDesignGuidance(result){
  for(const field of ['sourceIds','pendingConfirmations','{{变量}}','authRole','anonymous','alwaysRun','adopt_latest_apis'])
   assert.ok(result.instruction.includes(field),'缺少计划设计指引 '+field);
 }
 checkDesignGuidance(ctx);checkDesignGuidance(cases);
 checkDesignGuidance(await context({api_ids:['GET:/Test/read']}));
 console.log('MCP instruction characters', {list:overview.instruction.length,selfTest:ctx.instruction.length,testCases:cases.instruction.length});
 await rpc('testpilot_get_plan_context',{generation_mode:'testCases',environment_id:'local'},true);
 const generation={mode:'selfTest',goal:'读取功能开发自测',summary:'仅分析读取模块；权限规则待确认，不代表完整业务覆盖',sources:[{id:'R1',kind:'requirement',location:'需求说明 R1',version:'v2',excerpt:'查询返回原始资源ID'},{id:'code',kind:'sourceCode',location:'TestController.Read',version:'工作区',excerpt:'return new { id };'}],gaps:[{scenario:'故障恢复',reason:'缺少故障构造条件',impact:'未验证存储异常后的恢复'}]};
 const generated=plan('按需求读取原资源',[step('read','GET:/Test/read',{input:{query:{id:42}},assertions:[status(200),{kind:'jsonPath',path:'$.id',operator:'equals',expected:42}]})]);
 generated.design={scenario:'读取原始资源',preconditions:'资源已准备',operations:'查询资源并核对ID',expectedResult:'返回原始资源ID',basis:'requirement',sourceIds:['R1'],pendingConfirmations:['跨组织查询权限待确认']};
 const saved=await save([generated],ctx,{generation});const p=saved.plans[0],gid=saved.generation.id;
 assert.equal(p.generationId,gid);assert.equal((await context({plan_id:p.id})).generation.sources[0].version,'v2');
 assert.ok((await rpc('testpilot_validate_plan',{plan_id:p.id})).errors.some(e=>e.includes('待确认')));
 await rpc('testpilot_execute_plan',{plan_id:p.id},true);
 const invalid=structuredClone(generated);invalid.design.sourceIds=['unknown'];
 const beforeInvalid=await context();await save([invalid],beforeInvalid,{generation}).then(()=>assert.fail('invalid source saved'),()=>{});
 assert.equal((await context()).generations.length,beforeInvalid.generations.length);
 const testCaseGeneration={...generation,mode:'testCases',goal:'正式用例转换',sources:[{id:'TC-1',kind:'testCase',location:'用例平台/TC-1',version:'v3',excerpt:'查询后返回原始资源ID'}],gaps:[]};
 const casePlan=structuredClone(generated);casePlan.name='正式用例读取';casePlan.design.basis='testCase';casePlan.design.sourceIds=['TC-1'];casePlan.design.pendingConfirmations=[];
 const caseSaved=await save([casePlan],null,{generation:testCaseGeneration});assert.equal(caseSaved.generation.mode,'testCases');
 const reopenedCase=await context({plan_id:caseSaved.plans[0].id});
 assert.equal(reopenedCase.generationMode,'testCases');checkDesignGuidance(reopenedCase);
 checkDesignGuidance(await context({generation_id:gid}));
 const foreign=structuredClone(caseSaved.plans[0]);delete foreign.id;foreign.generationId='gen_foreign';await save([foreign]).then(()=>assert.fail('foreign generation saved'),()=>{});
 const stale=await context();const gapSaved=await save([],stale,{generation:{...generation,goal:'仅保留未实现功能',gaps:[{scenario:'需求存在但接口未实现',reason:'源码未发现实现',impact:'无法生成可执行步骤，待开发核实'}]}});
 assert.equal(gapSaved.saved,0);assert.ok((await context({generation_id:gapSaved.generation.id})).generation.gaps.length);
 const plansBeforeExclusion=(await context()).plans.map(p=>p.id);
 const exclusion=await save([],undefined,{generation:{mode:'testCases',goal:'筛选已有用例的集成范围',summary:'排除 UT-1：只调用纯函数检查字符串长度，无HTTP及真实依赖交互，属于单元测试；本批无适用集成场景。',sources:[{id:'UT-1',kind:'testCase',location:'unit-cases.md#UT-1',version:'v1',excerpt:'UT-1：直接调用字符串长度函数，检查长度为3。'}],gaps:[]}});
 assert.equal(exclusion.saved,0);assert.equal(exclusion.generation.gaps.length,0);const exclusionRecord=(await context({generation_id:exclusion.generation.id})).generation;assert.ok(exclusionRecord.summary.includes('属于单元测试'));assert.equal(exclusionRecord.sources[0].id,'UT-1');assert.deepEqual((await context()).plans.map(p=>p.id),plansBeforeExclusion);
 const noGeneration=await context();await rpc('testpilot_save_plans',{project_id:noGeneration.projectId,revision:noGeneration.revision,plans:[]},true);
 await rpc('testpilot_save_plans',{project_id:stale.projectId,revision:stale.revision,plans:[casePlan],generation:testCaseGeneration},true);
 const update=await context({plan_id:p.id});delete update.plan.design;delete update.plan.generationId;update.plan.description='保留生成依据的更新';await save([update.plan],update);
 assert.equal((await context({plan_id:p.id})).plan.generationId,gid);
 assert.deepEqual({writes,reads,uploads},callsBefore);
 selectedProject=(await api('projects','POST',{name:'生成记录隔离验证'})).id;
 assert.equal((await context()).generations.length,0);await rpc('testpilot_get_plan_context',{generation_id:gid},true);
 const crossProject=structuredClone(saved.plans[0]);delete crossProject.id;await save([crossProject]).then(()=>assert.fail('cross-project generation reference saved'),()=>{});
 selectedProject=ctx.projectId;
 await page.reload();await page.locator('nav [data-view="plans"]').click();assert.equal(await page.locator('.plan-category-group:has(> .el-collapse-item.is-active)').count(),0);await page.locator('#expand-groups').click();await page.locator('#prepare-generation').click();
 await page.locator('#generation-goal').fill('读取开发自测');await page.locator('#build-generation-prompt').click();assert.ok((await page.locator('#generation-prompt').inputValue()).includes('generation_mode=selfTest'));
 await choose(page.locator('#generation-mode'),'根据已有测试用例生成');await page.locator('#build-generation-prompt').click();assert.ok((await page.locator('#generation-prompt').inputValue()).includes('generation_mode=testCases'));
 assert.ok((await page.locator('#generation-prompt').inputValue()).includes('不生成纯函数'));assert.ok((await page.locator('#generation-prompt').inputValue()).includes('单接口有明确集成价值也可纳入'));
 await page.screenshot({path:path.join(out,'generation-start.png'),fullPage:true});
 await page.locator(`[data-plan="${p.id}"]`).click();await page.locator('#toggle-design').click();await page.locator('#plan-design').waitFor();assert.ok((await page.locator('#readiness').innerText()).includes('预期待确认'));await page.locator('#view-generation').click();assert.ok((await page.locator('#main').innerText()).includes('故障恢复'));assert.ok((await page.locator('#main').innerText()).includes('需求说明 R1'));
 await page.locator('#generation-history').click();await page.locator(`[data-generation="${gapSaved.generation.id}"]`).click();assert.ok((await page.locator('#main').innerText()).includes('需求存在但接口未实现'));
 await page.screenshot({path:path.join(out,'generation-gaps.png'),fullPage:true});
 await checkLayout(page,'generation');
 await page.locator(`[data-plan="${caseSaved.plans[0].id}"]`).click();await page.locator('#toggle-design').click();await page.locator('#plan-design').waitFor();assert.ok((await page.locator('#plan-design').innerText()).includes('已有用例自动化'));assert.ok((await page.locator('#readiness').innerText()).includes('已就绪'));
 await page.screenshot({path:path.join(out,'generation-plan.png'),fullPage:true});
}
async function main(){
 await new Promise(r=>fixture.listen(0,'127.0.0.1',r));const port=await freePort();base='http://127.0.0.1:'+port;
 host=spawn('dotnet',[process.env.TESTPILOT_HOST_DLL||path.join(out,'simple-build/TestPilot.Api.dll'),'--contentRoot',path.join(root,'TestPilot.Api'),'--Port',String(port),...(process.env.TESTPILOT_TEST_WEBROOT?['--webroot',process.env.TESTPILOT_TEST_WEBROOT]:[])],{cwd:root,windowsHide:true,env:{...process.env,Database__Provider:'Sqlite',Database__ConnectionString:'Pooling=False',Database__AutoCreateTables:'true',TESTPILOT_DATA_DIR:state,TESTPILOT_ACCESS_PASSWORD:'test-workbench-only',ListenAddress:'127.0.0.1'},stdio:['ignore','pipe','pipe']});host.stdout.on('data',d=>log+=d);host.stderr.on('data',d=>log+=d);
 for(let i=0;i<100;i++){try{if((await fetch(base)).ok)break;}catch{}await delay(100);}
 const session=await fetch(base+'/access/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({username:'admin',password:'test-workbench-only'})});
 assert.equal(session.status,200);cookie=session.headers.get('set-cookie').split(';')[0];
 const connection=await api('mcp/config','PUT',{enabled:true,baseUrl:base});
 assert.deepEqual(Object.keys(JSON.parse(connection.configuration.cursor).mcpServers),['testpilot']);
 assert.ok(connection.configuration.codex.includes('[mcp_servers.testpilot.env]'));
 assert.equal((await api('mcp','POST',{jsonrpc:'2.0',id:1,method:'initialize'})).result.serverInfo.name,'testpilot');
 const legacy=await fetch(base+'/api/apiverify/mcp',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({jsonrpc:'2.0',id:2,method:'tools/call',params:{name:'apiverify_get_apis',arguments:{project_id:'local',limit:1}}})});
 assert.equal((await legacy.json()).result.isError,false);
 const bridgeConfig=JSON.parse(connection.configuration.claude).mcpServers['testpilot'];
 const bridge=spawnSync(bridgeConfig.command,bridgeConfig.args,{cwd:root,env:{...process.env,...bridgeConfig.env},input:JSON.stringify({jsonrpc:'2.0',id:1,method:'tools/list'})+'\n',encoding:'utf8',timeout:20000});
 assert.equal(bridge.status,0,bridge.stderr);assert.equal(JSON.parse(bridge.stdout).result.tools.length,9);
 const tools=(await api('mcp','POST',{jsonrpc:'2.0',id:1,method:'tools/list'})).result.tools;
 assert.deepEqual(tools.map(t=>t.name),['testpilot_list_projects','testpilot_scan_apis','testpilot_get_apis','testpilot_complete_descriptions','testpilot_get_plan_context','testpilot_save_plans','testpilot_validate_plan','testpilot_execute_plan','testpilot_execution']);
 const schema=tools.find(t=>t.name==='testpilot_save_plans').inputSchema.properties.plans.items.properties;assert.ok(schema.dataRows&&schema.dataRowsVersion&&!schema.coverage&&!schema.steps.items.properties.scenario);assert.deepEqual(schema.steps.items.properties.kind.enum,['api','download']);
 for(const name of ['testpilot_generate_plan','testpilot_create_plan','testpilot_get_plan','testpilot_get_overview','testpilot_generate_data','testpilot_compare_runs','testpilot_start_execution'])await rpc(name,{},true);
 const foreign=await fetch(base+'/api/testpilot/workspace',{headers:{Origin:'https://external.invalid'}});assert.equal(foreign.status,403);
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
 fs.writeFileSync(path.join(source,'CatalogController.cs'),'using Microsoft.AspNetCore.Mvc;using Microsoft.AspNetCore.Http;[ApiController][Route("public/catalog")][Tags("Controllers")] public class CatalogController:ControllerBase {[HttpGet] public CatalogResult List()=>CatalogResult.Success(new {total=1,rows=new[]{new {id=42}}});} public class CatalogResult {public object Data {get;set;} public static CatalogResult Success(object value)=>new(){Data=value};}');
 const restored=spawnSync('dotnet',['restore',path.join(source,'Fixture.csproj'),'-v:quiet'],{cwd:root,encoding:'utf8'});assert.equal(restored.status,0,restored.stdout+restored.stderr);
 const projectCount=(await api('projects')).length;
 const preview=await rpc('testpilot_scan_apis',{action:'preview',source_path:source});assert.equal(preview.failures.length,0,JSON.stringify(preview));assert.equal((await api('projects')).length,projectCount);assert.equal(writes,0);
 selectedProject=(await rpc('testpilot_scan_apis',{action:'apply',preview_id:preview.previewId})).projects[0].projectId;
 const catalog=await rpc('testpilot_get_apis',{limit:2});assert.equal(catalog.total,6);assert.equal(catalog.apis.length,2);assert.equal((await rpc('testpilot_get_apis',{offset:2,limit:2})).apis.length,2);
 const controllerGroups=(await api('workspace')).apis;assert.ok(controllerGroups.filter(a=>a.path.startsWith('/Test/')).every(a=>a.group==='Test'));assert.equal(controllerGroups.find(a=>a.path==='/public/catalog').group,'Catalog');
 for(const media of Object.values(controllerGroups.find(a=>a.path==='/public/catalog').responses['200'].content)){
  const data=media.schema.properties.data;assert.deepEqual(Object.keys(data.properties),['total','rows']);assert.equal(data.properties.rows.items.properties.id.type,'integer');assert.ok(data['x-apiverify-source'].length);
 }
 assert.equal((await rpc('testpilot_get_apis',{api_id:'POST:/Test/create'})).method,'POST');
 const scannedSchemas=(await api('workspace')).schemas;assert.equal(scannedSchemas.Input.properties.count.description,'创建数量，依据业务规则填写');assert.ok(!scannedSchemas.Input.properties.enabled.description);assert.ok(!JSON.stringify(scannedSchemas).includes('"description":"!:'));
 const manifest=await rpc('testpilot_complete_descriptions',{action:'context'});assert.equal(manifest.completed,false);assert.ok(manifest.instruction.includes('testpilot_complete_descriptions'));
 const desc=await rpc('testpilot_complete_descriptions',{action:'context',project_id:manifest.projectId,api_id:'POST:/Test/create'});assert.ok(desc.input.sources.length);assert.ok(!JSON.stringify(desc).includes('testpilot_save_descriptions'));
 const enriched=await rpc('testpilot_complete_descriptions',{action:'save',project_id:desc.projectId,api_id:'POST:/Test/create',revision:desc.revision,items:[{id:desc.input.targets[0].id,description:'根据源码创建隔离测试资源',evidence:'public object Create'}]});assert.equal(enriched.added,1);
 await api('environments/local','PUT',{name:'隔离测试环境',baseUrl:'http://127.0.0.1:'+fixture.address().port,headers:{token:'SECRET-TOKEN'},variables:{}});
 const ctx=await context({environment_id:'local',goal:'完整创建查询'});assert.ok(ctx.context.sources.length);assert.ok(!JSON.stringify(ctx.environments).includes('SECRET-TOKEN'));
 const flow=plan('创建并查询',[step('create','POST:/Test/create',{input:{headers:{ToKeN:'{{authToken}}'},body:{count:'{{count}}',enabled:'{{enabled}}'}},extract:[{name:'taskId',jsonPath:'$.id'}]}),step('read','GET:/Test/read',{input:{query:{id:'{{taskId}}'}},assertions:[status(200),{kind:'jsonPath',path:'$.id',operator:'equals',expected:42}]})],[{name:'count',description:'要创建的数量',type:'integer',value:null},{name:'enabled',description:'是否启用',type:'boolean',value:false},{name:'authToken',description:'旧计划管理员token',type:'string',value:null}]);
 const saved=await save([flow],ctx);const id=saved.plans[0].id;assert.equal(writes,0);assert.equal((await rpc('testpilot_validate_plan',{plan_id:id})).valid,false);
 await rpc('testpilot_execute_plan',{plan_id:id},true);assert.equal(writes,0);
 const stale=await context();const changed=structuredClone(saved.plans[0]);changed.description='更新后的测试目的';await save([changed],stale);await rpc('testpilot_save_plans',{project_id:stale.projectId,revision:stale.revision,plans:[changed]},true);assert.equal((await context({plan_id:id})).plan.description,changed.description);
 const atomic=await context();const invalid=structuredClone(changed);invalid.id='bad';invalid.steps[0].apiId='GET:/missing';await rpc('testpilot_save_plans',{project_id:atomic.projectId,revision:atomic.revision,plans:[plan('不会部分保存',[step('read','GET:/Test/read')]),invalid]},true);assert.equal((await context()).plans.length,1);
 for(const mutate of [p=>p.dataRows=[{id:'r',name:'r',evidence:'fixture',values:{}}],p=>p.steps[0].kind='manual',p=>{p.steps[0].scenario='A';p.steps[1].scenario='B';}]){const bad=structuredClone(changed);mutate(bad);const c=await context();await rpc('testpilot_save_plans',{project_id:c.projectId,revision:c.revision,plans:[bad]},true);}
 let prep=await api('plans/'+id+'/preparation');await api('plans/'+id+'/preparation','PUT',{projectId:prep.projectId,revision:prep.revision,environmentId:'local',values:{count:3},steps:[]},400);
 await api('plans/'+id+'/preparation','PUT',{projectId:prep.projectId,revision:prep.revision,environmentId:'local',values:{count:3}});await api('plans/'+id+'/preparation','PUT',{projectId:prep.projectId,revision:prep.revision,environmentId:'local',values:{count:4}},409);
 const execution=await rpc('testpilot_execute_plan',{plan_id:id});const completed=await finished(execution.executionId);assert.equal(completed.status,'passed');assert.equal(writes,1);assert.equal(reads,1);assert.equal((await rpc('testpilot_execution',{action:'get',run_id:completed.run.id})).passed,true);
 const html=await fetch(base+'/api/testpilot/runs/'+completed.run.id+'/report?format=html&projectId='+selectedProject,{headers:{Cookie:cookie}});assert.equal(html.status,200);assert.ok((await html.text()).includes('创建并查询'));await api('runs/'+completed.run.id+'/report?format=xlsx','GET',undefined,400);
 // A scan changing a consumed contract requires explicit re-review, never a silent snapshot replacement.
 const controller=path.join(source,'TestController.cs');fs.writeFileSync(controller,fs.readFileSync(controller,'utf8').replace('Read(int id)','Read(long id)'));
 const changedScan=await rpc('testpilot_scan_apis',{action:'preview',source_path:source});await rpc('testpilot_scan_apis',{action:'apply',preview_id:changedScan.previewId});let reviewed=await context({plan_id:id});assert.equal(reviewed.plan.needsReview,true);await rpc('testpilot_execute_plan',{plan_id:id},true);
 await save([reviewed.plan],reviewed);assert.equal((await context({plan_id:id})).plan.needsReview,true);reviewed=await context({plan_id:id});await save([reviewed.plan],reviewed,{adopt_latest_apis:true});assert.equal((await context({plan_id:id})).plan.needsReview,false);assert.equal((await rpc('testpilot_validate_plan',{plan_id:id})).valid,true);
 const upload=plan('文件上传',[step('upload','POST:/Test/upload',{input:{body:{file:'{{file}}'}}})],[{name:'file',description:'选择测试文件',type:'file',value:null}]);const slow=plan('停止测试',[step('wait','GET:/Test/slow')]);const savedMore=await save([upload,slow]);const uploadId=savedMore.plans[0].id,slowId=savedMore.plans[1].id;
 const slowExecution=await rpc('testpilot_execute_plan',{plan_id:slowId});await rpc('testpilot_execution',{action:'stop',execution_id:slowExecution.executionId});assert.equal((await finished(slowExecution.executionId)).status,'cancelled');
 // Browser: actual six-menu contract, read-only plan, fill/save/execute/report, file validation.
 const {chromium}=require(process.env.PLAYWRIGHT_PATH||'playwright');browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});const page=await browser.newPage({viewport:{width:1440,height:1000}});const errors=[];page.on('pageerror',e=>errors.push(e.message));await page.goto(base);
 await page.locator('#access-username').fill('admin');await page.locator('#access-password').fill('test-workbench-only');
 await page.locator('#access-login button[type="submit"]').click();
 await page.locator('.metric-grid').waitFor();assert.deepEqual(await page.locator('nav [data-view]').evaluateAll(els=>els.map(e=>e.dataset.view)),['overview','apis','plans','runs','mcp','settings']);
 await choose(page.locator('#project-picker'),(await api('projects')).find(p=>p.id===selectedProject).name);
 await page.locator('#refresh:not([disabled])').waitFor();
 await page.locator('main .metric-grid').waitFor();
 await checkLayout(page,'overview');
 await pageLayoutChecks(page);
 await require('./workspace-tabs.cjs')({page,out,path});
 await groupControlsChecks(page,'plans','.plan-category-group','核心业务');
 await groupControlsChecks(page,'apis','.api-controller-group','Catalog');
 await page.locator('nav [data-view="apis"]').click();await page.getByRole('heading',{name:/接口说明/}).waitFor();assert.equal(await page.locator('#import-api,#try-api,#scan-api,#save-notes').count(),0);
 assert.equal(await page.locator('.api-controller-group').count(),2);
 const testController=page.locator('.api-controller-group').filter({has:page.locator('.el-collapse-item__header').filter({hasText:/^\s*Test\s*\(5\)\s*$/})});await testController.locator('[data-api]').nth(4).waitFor();assert.equal(await testController.locator('[data-api]').count(),5);
 await testController.locator('.el-collapse-item__header').click();await testController.locator('[data-api]').first().waitFor({state:'hidden'});assert.equal(await testController.locator('[data-api]').first().isVisible(),false);
 await page.locator('#search').fill('Test');await testController.locator('[data-api]').first().waitFor();assert.equal(await page.locator('.api-controller-group').count(),1);assert.equal(await testController.locator('[data-api]').first().isVisible(),true);
 await page.locator('#search').fill('');await testController.locator('[data-api]').first().waitFor({state:'hidden'});assert.equal(await testController.locator('[data-api]').first().isVisible(),false);await testController.locator('.el-collapse-item__header').click();
 await page.locator('#search').fill('Catalog');await page.locator('[data-api="GET:/public/catalog"]').click();await page.locator('#main .route').getByText('/public/catalog',{exact:true}).waitFor();await page.locator('#search').fill('');
 await page.screenshot({path:path.join(out,'controller-groups.png'),fullPage:true});console.log('PASS: source-controller groups including custom routes/tags, API search, collapse restoration and detail selection.');
 await batchChecks(page,id,uploadId);
 await runHistoryChecks(page);await page.locator('nav [data-view="plans"]').click();await page.locator('#expand-groups').click();
 await page.locator('nav [data-view="plans"]').click();await page.locator(`[data-plan="${id}"]`).click();await page.locator('#execute-plan').waitFor();assert.equal(await page.locator('.step-scenario,.step-kind,.step-input,#generate-plan,#plan-data-rows,#plan-coverage,#new-plan').count(),0);assert.equal(await selectedText(page.locator('[data-param="1"]')),'否');assert.ok((await page.locator('.inherited-input').innerText()).includes('无需重复填写'));assert.ok(!(await page.locator('#readiness').innerText()).includes('待补参数 authToken'));
 const blockedRoute='**/plans/'+id+'/preparation?projectId=*',current=await api('plans/'+id+'/preparation');await page.route(blockedRoute,route=>route.fulfill({json:{...current,revision:'legacy',unsupported:['旧计划含人工步骤，需整理'],errors:['旧计划含人工步骤，需整理']}}));await page.locator(`[data-plan="${id}"]`).click();await page.getByRole('button',{name:'需整理后执行'}).waitFor();assert.equal(await page.locator('#execute-plan').isDisabled(),true);assert.equal(await page.locator('#plan-environment').isDisabled(),true);assert.ok((await page.locator('#readiness').innerText()).includes('人工步骤'));await page.unroute(blockedRoute);await page.locator(`[data-plan="${id}"]`).click();await page.getByRole('button',{name:'执行测试',exact:true}).waitFor();
 await page.locator('[data-param="0"]').fill('7');
 await page.locator('[data-view="apis"]').click();await page.locator('#search').fill('Catalog');
 await page.locator('[data-tab="plans"]').click();assert.equal(await page.locator('[data-param="0"]').inputValue(),'7');
 assert.ok((await page.locator('#readiness').innerText()).includes('尚未保存'));
 await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();await page.locator('[data-param="0"]').fill('8');await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();assert.equal((await context({plan_id:id})).plan.parameters[0].value,8);
 await checkLayout(page,'plan');
 await page.screenshot({path:path.join(out,'simple-plan.png'),fullPage:true});await confirmClick(page,'#execute-plan',true);await page.locator('#execution-progress').waitFor();await page.waitForFunction(()=>document.querySelector('#execution-progress')?.textContent.includes('通过'));await page.locator('#open-execution-report').click();await page.getByRole('link',{name:'导出HTML报告'}).waitFor();assert.equal(await page.locator('#main .el-tag').filter({hasText:/HTTP 200 · \d+ ms/}).count(),2);await page.screenshot({path:path.join(out,'simple-report.png'),fullPage:true});
 await checkLayout(page,'report');
 await page.locator('nav [data-view="plans"]').click();await page.locator(`[data-plan="${uploadId}"]`).click();await page.locator('input[type="file"]').setInputFiles({name:'sample.txt',mimeType:'text/plain',buffer:Buffer.from('file-fixture')});await page.getByText(/sample\.txt · 单文件/).waitFor();await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();await page.locator('input[type="file"]').setInputFiles({name:'too-big',mimeType:'application/octet-stream',buffer:Buffer.alloc(50000001)});await page.getByText('单文件最多50MB，请重新选择',{exact:true}).waitFor();await page.locator('#save-inputs').click();await page.getByText('请修正执行参数',{exact:true}).waitFor();assert.equal((await context({plan_id:uploadId})).plan.parameters[0].value.fileName,'sample.txt');
 const largeFile=Buffer.alloc(7000000,65);largeFile.write('file-fixture');
 await page.locator('input[type="file"]').setInputFiles({name:'sample.txt',mimeType:'text/plain',buffer:largeFile});await page.locator('.parameter-field.is-error').waitFor({state:'hidden'});await confirmClick(page,'#execute-plan',true);await page.waitForFunction(()=>document.querySelector('#execution-progress')?.textContent.includes('通过'),null,{timeout:60000});assert.equal(uploads,1);assert.ok(largeUploadBytes>7000000);assert.ok(largeUploadBytes<7001000);
 await page.locator('nav [data-view="settings"]').click();await page.locator('#env-token').waitFor();assert.equal(await page.locator('#ai-model,#backup-file,#compare-runs').count(),0);await page.locator('#env-token').fill('CHANGED');await page.locator('#save-environment').click();await page.getByText('环境已保存',{exact:true}).waitFor();assert.equal((await api('workspace')).environments[0].headers.token,'CHANGED');
 const profiles=page.locator('details.reuse:visible');
 await profiles.locator('> summary').click();
 await profiles.locator('label').filter({hasText:'配置名称'}).locator('input').fill('夹具共享配置');
 await profiles.locator('textarea').first().fill('{"format":"STEP"}');
 await profiles.getByRole('button',{name:'预览发布'}).click();
 await page.getByText(/发布 夹具共享配置 v1/).waitFor();
 await page.locator('.el-dialog:visible').getByRole('button',{name:'确认保存'}).click();
 await page.getByText('已保存，未执行任何请求',{exact:true}).waitFor();
 await profiles.locator('> summary').click();
 const modePicker=page.locator('#project-source-mode');
 const serverLabel='TestPilot 服务器读取（兼容旧项目）', clientLabel='本地智能体读取（推荐）';
 assert.equal(await selectedText(modePicker),serverLabel);
 await choose(modePicker,clientLabel);
 assert.equal(await selectedText(modePicker),clientLabel);
 await choose(modePicker,serverLabel);
 assert.equal(await selectedText(modePicker),serverLabel);
 await page.locator('nav [data-view="mcp"]').click();
 const guide=page.locator('.guide');
 const onboarding=guide.getByRole('tabpanel',{name:'新项目录入'});
 await onboarding.waitFor();
 assert.doesNotMatch(await onboarding.innerText(),/\bID\b|testpilot_|_id|revision/i);
 await page.context().grantPermissions(['clipboard-read','clipboard-write'],{origin:base});
 const prompts=onboarding.locator('.prompt');
 assert.match(await prompts.first().innerText(),/source_mode=client.*暂不导入/);
 for(const prompt of await prompts.all()){
   const expected=await prompt.locator(':scope > span').innerText();
   await prompt.getByRole('button').click();
   await page.waitForFunction(async value=>await navigator.clipboard.readText()===value,expected);
 }
 await guide.getByRole('tab',{name:'工具参考'}).click();
 await guide.locator('.el-table__row').first().waitFor();assert.equal(await guide.locator('.el-table__row').count(),9);await page.locator('#enable-mcp').click();await page.locator('#mcp-config').waitFor();assert.ok((await page.locator('#mcp-config').inputValue()).includes('--mcp-stdio'));assert.deepEqual(errors,[]);
 assert.deepEqual(await guide.locator('.tool code').allTextContents(),tools.map(t=>t.name));
 const analysisRow=guide.locator('.el-table__row').filter({hasText:'testpilot_execution'});
 await analysisRow.locator('summary').click();
 const examples=await analysisRow.innerText();
 for(const action of tools.find(t=>t.name==='testpilot_execution').inputSchema.properties.action.enum)
   assert.ok(examples.includes('action='+action),'Missing MCP guide example for '+action);
 async function checkGuideCopy(label,expected){
   await guide.getByRole('button',{name:label,exact:true}).click();
   await page.waitForFunction(async parts=>{
     const content=await navigator.clipboard.readText();
     return parts.every(value=>content.includes(value));
   },['project_id='+selectedProject,...expected]);
 }
 await checkGuideCopy('复制示例 · 有效性审查',['testpilot_execution','action=audit']);
 await guide.locator('.el-table__row').filter({hasText:'testpilot_save_plans'}).locator('summary').click();
 await checkGuideCopy('复制示例 · 审查后只追加断言',['testpilot_save_plans','append_assertions','preview_revision']);
 await checkGuideCopy('复制示例 · 执行一条计划 · 真实请求',['testpilot_validate_plan','data_row_ids','testpilot_execute_plan']);
 await guide.getByRole('tab',{name:'常用任务'}).click();
 await checkGuideCopy('复制指令 · 按未命中分支补测',['只预览','不保存','不执行']);
 await guide.getByRole('tab',{name:'新项目录入'}).click();
 await page.screenshot({path:path.join(out,'simple-mcp-guide.png'),fullPage:true});
 await generationChecks(page);
 await require('./preparation-workbench.cjs')({page,api,context,save,plan,step,status,out,path,counters:()=>({writes,reads,uploads})});
 await require('./result-overview.cjs')({page,api,rpc,context,save,plan,step,status,finished,out,path});
 await require('./cleanup-workbench.cjs')({page,api,rpc,save,plan,step,finished,out,path});
 assert.deepEqual(errors,[]);
 // Removed operations must not make the old plan unreadable to the agent repairing it.
 // Build a repository only inside the temporary scanner fixture.
 const git=(...args)=>{const cmd=spawnSync('git',['-c','user.name=fixture','-c','user.email=fixture@example.invalid','-c','commit.gpgsign=false',...args],{cwd:source,encoding:'utf8'});assert.equal(cmd.status,0,cmd.stderr)}
 git('init','-q');git('add','TestController.cs');git('commit','-qm','fixture')
 fs.appendFileSync(controller,'\n// changed controller\n')
 await require('./groups-workbench.cjs')({page,api,rpc,context,save,plan,step,finished,out,path,reads:()=>reads,removedSeeds:()=>removedSeeds,addSeed:async()=>{
   fs.appendFileSync(controller,`
[ApiController][Route("Seed")] public class SeedController:ControllerBase {
     [HttpPost("fixture")] public object Seed()=>new { id=87 };
     [HttpDelete("fixture")] public object Remove(int id)=>new { ok=true };
   }`)
   const preview=await rpc('testpilot_scan_apis',{action:'preview',source_path:source})
   await rpc('testpilot_scan_apis',{action:'apply',preview_id:preview.previewId})
 }});
 await require('./role-credentials.cjs')({page,api,rpc,context,save,plan,step,finished,out,path,roleRequests});
 assert.deepEqual(errors,[]);
 fs.writeFileSync(controller,fs.readFileSync(controller,'utf8').replace('[HttpGet("read")]','[HttpGet("renamed-read")]'));const removal=await rpc('testpilot_scan_apis',{action:'preview',source_path:source});await rpc('testpilot_scan_apis',{action:'apply',preview_id:removal.previewId});assert.equal((await context({plan_id:id})).plan.needsReview,true);
 const result={passed:true,tools:9,menus:6,checks:['diagnosis and business comparison, functional point traceability, resource panel','group save/edit, failed group retry, complete vs partial history','workspace tabs, drafts, independent searches, scrolling, closing and project isolation','source scan preview/apply and explicit plan review','stdio nine-tool schema and foreign-origin rejection','description context and evidence-backed save','atomic create/update and stale revision rejection','removed tools and HTTP entry rejection','single-plan variable transfer','typed execution preparation and concurrency','parameter-only HTTP cannot edit steps','read-only interface definitions and plan UI with local deletion','file selection/oversize guard and multipart upload','background execution/stop/report','HTML export','environment settings and MCP config','old plans readable after route removal','no-case self-test and case-first source context','atomic generation/source/gap persistence and revision conflicts','pending business expectation execution block','generation prompt and browser provenance/gaps','centralized preparation with explicit input reuse, atomic saves and no business requests','latest result per plan, grouped filters and selected retry handoff','API single/batch/search/all deletion, retained plan snapshots and rescan restoration'],businessRequests:0,liveAiTested:false};fs.writeFileSync(path.join(out,'simple-result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{if(browser)await browser.close();if(host){host.kill();await new Promise(r=>host.once('exit',r));}fixture.closeAllConnections();fixture.close();fs.writeFileSync(path.join(out,'simple-host.log'),log);});
