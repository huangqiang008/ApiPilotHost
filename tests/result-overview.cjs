const assert=require('node:assert/strict');

module.exports=async function resultOverviewChecks({page,api,rpc,context,save,plan,step,status,finished,out,path}){
 const make=name=>({...plan(name,[step('read','GET:/public/catalog',{assertions:[status(200),{kind:'jsonPath',path:'$.ok',operator:'equals',expected:true}]})]),category:'结果总览测试'});
 const fail=make('失败后修复 <A>');fail.steps[0].assertions[1].expected=false;
 const saved=await save([fail,make('尚未执行'),make('仍然失败')]);const [fixedId,newId,failedId]=saved.plans.map(p=>p.id);
 const execute=async id=>finished((await rpc('apiverify_execute_plan',{plan_id:id})).executionId);
 assert.equal((await execute(fixedId)).status,'failed');
 let overview=await api('results/overview');assert.equal(overview.items.find(i=>i.planId===fixedId).status,'failed');
 const changed=await context({plan_id:fixedId});changed.plan.steps[0].assertions[1].expected=true;await save([changed.plan],changed);
 const passed=await execute(fixedId);assert.equal(passed.status,'passed');
 await execute(failedId); // A passing record changed to a failing definition below, testing latest failure.
 const failedContext=await context({plan_id:failedId});failedContext.plan.steps[0].assertions[1].expected=false;await save([failedContext.plan],failedContext);await execute(failedId);
 const after=await context({plan_id:fixedId});after.plan.name='已改名称但保留最近结果 <A>';after.plan.description='执行后修改说明也不清除结果';await save([after.plan],after);
 overview=await api('results/overview');const fixed=overview.items.find(i=>i.planId===fixedId);
 assert.equal(fixed.status,'passed');assert.equal(fixed.runId,passed.run.id);assert.equal(overview.items.find(i=>i.planId===failedId).status,'failed');assert.equal(overview.items.find(i=>i.planId===newId).status,'not_run');
 assert.equal(Object.values(overview.counts).reduce((a,b)=>a+b,0),overview.total);assert.equal(overview.items.filter(i=>i.planId===fixedId).length,1);
 // Simulate a recent-history window that excludes the retained report. Detail still goes to the host.
 const recent=await api('workspace');
 recent.runs=recent.runs.filter(r=>r.id!==passed.run.id);
 await page.route('**/api/apiverify/workspace',route=>route.fulfill({json:recent}));
 await page.reload();await page.locator('#result-category').selectOption('结果总览测试');
 assert.equal(await page.locator('[data-result-plan]').count(),3);
 const fixedRow=page.locator(`[data-result-plan="${fixedId}"]`);
 assert.ok((await fixedRow.innerText()).includes('通过'));assert.ok((await fixedRow.innerText()).includes('<A>'));assert.equal(await page.locator('#main a').count(),0);
 await page.locator('#retry-result-failures').click();assert.equal(await page.locator(`[data-result-select="${failedId}"]`).isChecked(),true);assert.equal(await page.locator(`[data-result-select="${fixedId}"]`).isChecked(),false);
 await page.locator('#execute-result-selection').click();await page.locator('#start-batch').waitFor();assert.equal(await page.locator('[data-batch-plan]:checked').count(),1);assert.equal(await page.locator(`[data-batch-plan="${failedId}"]`).isChecked(),true);
 page.once('dialog',d=>d.dismiss());await page.locator('#start-batch').click();assert.ok(await page.locator('#start-batch').isVisible());
 await page.locator('nav [data-view="overview"]').click();await page.locator('#result-status').selectOption('failed');assert.equal(await page.locator('[data-result-plan]').count(),1);
 await page.locator('#result-status').selectOption('not_run');assert.equal(await page.locator('[data-result-plan]').count(),1);assert.ok((await page.locator('#main').innerText()).includes('尚未执行'));
 await page.locator('#result-status').selectOption('all');await page.locator('#result-keyword').fill('不存在的场景');await page.getByText('没有符合条件的计划。',{exact:true}).waitFor();
 await page.locator('#result-keyword').fill('');await page.locator('#main').evaluate(el=>el.scrollTop=0);await page.screenshot({path:path.join(out,'latest-result-overview.png'),fullPage:true});
 const detailPath='**/runs/'+passed.run.id+'*';
 await page.route(detailPath,route=>route.fulfill({status:404,json:{}}),{times:1});
 await fixedRow.locator('[data-open-run]').click();await page.getByText('当前项目未找到该报告，请刷新结果',{exact:true}).waitFor();
 assert.equal(await page.locator('.report-link').count(),0);
 const detail=page.waitForResponse(r=>new URL(r.url()).pathname==='/api/apiverify/runs/'+passed.run.id);
 await fixedRow.locator('[data-open-run]').click();assert.equal((await detail).status(),200);
 await page.unroute('**/api/apiverify/workspace');
 await page.locator('.report-link').waitFor();
 assert.equal(await page.locator(`[data-run="${passed.run.id}"].selected`).count(),1);
 assert.ok((await page.locator('.report-link').getAttribute('href')).includes(passed.run.id));
 const count=recent.runs.length+1;
 assert.ok((await page.locator('#counts').innerText()).startsWith(`${count} / ${count} 次执行`));
 await page.getByRole('link',{name:'导出HTML报告'}).waitFor();assert.ok((await page.locator('#main').innerText()).includes('失败后修复 <A>'));
 // Running and cancellation replace an older result; stopping queued plans does not invent executions.
 const slow=await save([{...plan('总览取消测试',[step('slow','GET:/Test/slow')]),category:'结果总览测试'}]);const slowId=slow.plans[0].id;
 const running=await rpc('apiverify_execute_plan',{plan_id:slowId});
 assert.equal((await api('results/overview')).items.find(i=>i.planId===slowId).status,'running');
 await rpc('apiverify_execution',{action:'stop',execution_id:running.executionId});assert.equal((await finished(running.executionId)).status,'cancelled');
 assert.equal((await api('results/overview')).items.find(i=>i.planId===slowId).status,'cancelled');
 await page.locator('nav [data-view="overview"]').click();await page.locator('#result-status').selectOption('cancelled');assert.equal(await page.locator('[data-result-plan]').count(),1);
 const projectId=overview.projectId;await api('projects','POST',{name:'总览项目隔离'});const other=await api('results/overview');assert.equal(other.total,0);assert.equal(other.items.length,0);
 await api('projects/'+projectId+'/activate','PUT',undefined,204);await page.reload();await page.locator('#result-status').waitFor();
 console.log('PASS: latest-result overview API/UI, failure-to-pass, latest failure/cancellation/running, plan edits, category/status/search, selected retry handoff and report navigation, project isolation.');
};
