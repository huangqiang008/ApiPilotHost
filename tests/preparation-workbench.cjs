const { choose, selectedText, confirmClick } = require('./element-controls.cjs')
const assert=require('node:assert/strict');

module.exports=async function preparationChecks({page,api,context,save,plan,step,status,out,path,counters}){
 const calls=counters();
 await api('environments/secondary','PUT',{name:'备用隔离环境',baseUrl:'http://127.0.0.1:1',headers:{},variables:{}});
 const parameters=()=>[
  {name:'count',description:'请求资源ID（整数）',type:'integer',value:null},
  {name:'enabled',description:'业务开关',type:'boolean',value:null},
  {name:'settings',description:'业务设置对象',type:'object',value:null},
  {name:'auth',description:'继承公共token',type:'string',value:null}
 ];
 const source=plan('集中准备来源',[step('read','GET:/Test/read',{input:{query:{id:'{{count}}'},headers:{token:'{{auth}}'}}})],parameters());source.category='集中准备测试';
 const target=structuredClone(source);target.name='集中准备目标';
 const upload=plan('集中准备文件',[step('upload','POST:/Test/upload',{input:{body:{file:'{{file}}'}}})],[{name:'file',description:'隔离文件',type:'file',value:null}]);upload.category='集中准备测试';
 const saved=await save([source,target,upload]);const [a,b,f]=saved.plans.map(p=>p.id);
 const list=await api('preparations');const item=id=>list.items.find(p=>p.planId===id);
 const request=items=>({projectId:list.projectId,environmentRevision:list.environmentRevision,items});
 const patch=(id,values)=>({planId:id,revision:item(id).revision,environmentId:'local',values});
 await api('preparations','PUT',request([patch(a,{count:3}),patch(b,{count:'bad'})]),400);
 assert.equal((await context({plan_id:a})).plan.parameters[0].value,null);
 await api('preparations','PUT',{...request([patch(a,{count:3})]),steps:[]},400);
 await api('preparations','PUT',request([patch(a,{unknown:1})]),400);
 await page.reload();await page.locator('.metric-grid').waitFor();
 await page.locator('nav [data-view="plans"]').click();await page.locator('#prepare-inputs').click();await page.locator('#input-preparation').waitFor();
 await choose(page.locator('#input-category'),'集中准备测试');
 const card=name=>page.locator('.input-preparation-card').filter({has:page.locator('.el-collapse-item__title b').getByText(name,{exact:true})});
 const first=card('集中准备来源'),second=card('集中准备目标'),file=card('集中准备文件');
 assert.ok((await first.locator('.inherited-input').innerText()).includes('无需重复填写'));
 await first.locator('[data-param="0"]').fill('0');await choose(first.locator('[data-param="1"]'),'否');await first.locator('[data-param="2"]').fill('{"mode":"isolated","flags":[1,2]}');
 assert.equal(await second.locator('[data-param="0"]').inputValue(),'');
 await page.locator('label:has(#input-only-blocked)').click();assert.equal(await first.locator('[data-param="0"]').inputValue(),'0');
 await first.locator('[data-reuse-input="0"]').click();await page.locator('#apply-input-reuse').click();assert.ok((await page.locator('#reuse-input-error').innerText()).includes('明确选择'));
 const row=page.locator('.reuse-target').filter({has:page.getByText('集中准备目标',{exact:true})});
 await row.locator('[data-reuse-target]').click();await page.locator('#apply-input-reuse').click();assert.ok((await page.locator('#reuse-input-error').innerText()).includes('接收参数'));
 await choose(row.locator('[data-reuse-parameter]'),/^count — /);await page.locator('#apply-input-reuse').click();
 assert.equal(await second.locator('[data-param="0"]').inputValue(),'0');
 assert.equal(await selectedText(second.locator('[data-param="1"]')),'待填写');
 await choose(second.locator('[data-param="1"]'),'否');
 await choose(second.locator('[data-param="1"]'),'待填写');
 assert.equal(await selectedText(second.locator('[data-param="1"]')),'待填写');
 await choose(second.locator('[data-param="1"]'),'是');await second.locator('[data-param="2"]').fill('{"mode":"second"}');
 await file.locator('input[type="file"]').setInputFiles({name:'shared.txt',mimeType:'text/plain',buffer:Buffer.from('prepared-file')});await file.getByText(/shared\.txt · 单文件/).waitFor();
 await page.screenshot({path:path.join(out,'central-preparation-draft.png'),fullPage:true});
 await page.locator('#save-all-preparations').click();await page.getByText('已保存 3 条计划并重新检查，尚未执行测试',{exact:true}).waitFor();
 const persisted=(await context({plan_id:a})).plan;assert.equal(persisted.parameters[0].value,0);assert.equal(persisted.parameters[1].value,false);assert.deepEqual(persisted.parameters[2].value,{mode:'isolated',flags:[1,2]});assert.equal(persisted.parameters[3].value,null);
 assert.equal((await context({plan_id:b})).plan.parameters[1].value,true);
 const verifyReference=async()=>{
  const reference=(await context({plan_id:f})).plan.parameters[0].value;
  assert.equal(reference.storedFile,true);assert.equal(reference.fileName,'shared.txt');assert.equal(reference.base64,undefined);
  assert.equal((await api('plans/'+f+'/validate','POST')).valid,true);
 };
 await verifyReference();
 const metadata=await api('preparations');assert.equal(metadata.items.find(i=>i.planId===f).parameters[0].value.base64,undefined);
 await page.locator('label:has(#input-only-blocked)').click();assert.ok((await first.locator('[data-input-status]').innerText()).includes('已就绪'));
 // Existing file bytes must survive an environment-only edit without being returned by overview.
 await first.locator('.el-collapse-item__header').first().click();
 await first.locator('[data-param="0"]').fill('1e');
 await first.getByText('请输入合法的 integer 值',{exact:true}).waitFor();
 await first.locator('.el-collapse-item__header').first().click();
 await file.locator('.el-collapse-item__header').first().click();await choose(file.locator('[data-input-environment]'),/^备用隔离环境 · /);await choose(file.locator('[data-input-environment]'),/^隔离测试环境 · /);await page.locator('#save-all-preparations').click();
 await first.getByText('请输入合法的 integer 值',{exact:true}).waitFor();
 assert.equal((await context({plan_id:a})).plan.parameters[0].value,0);
 await file.locator('[data-save-one]').click();await page.getByText('已保存 1 条计划并重新检查，尚未执行测试',{exact:true}).waitFor();
 await verifyReference();
 assert.equal(await first.locator('[data-param="0"]').inputValue(),'1e');
 await first.locator('[data-param="0"]').fill('9');
 const edited=await context({plan_id:a});edited.plan.description='智能体并发修改';await save([edited.plan],edited);
 await page.locator('#save-all-preparations').click();await page.getByText(/未保存任何修改：计划已被智能体/).waitFor();assert.equal((await context({plan_id:a})).plan.parameters[0].value,0);
 assert.equal(await first.locator('[data-param="0"]').inputValue(),'9');
 await confirmClick(page,'#reload-preparations',true);await choose(page.locator('#input-category'),'集中准备测试');
 await first.locator('.el-collapse-item__header').first().click();await first.locator('[data-param="0"]').fill('5');
 const ws=await api('workspace');const env=ws.environments.find(e=>e.id==='local');await api('environments/local','PUT',{...env,name:env.name+' updated'});
 await page.locator('#save-all-preparations').click();await page.getByText(/未保存任何修改：环境配置已变化/).waitFor();assert.equal((await context({plan_id:a})).plan.parameters[0].value,0);
 await confirmClick(page,'#reload-preparations',true);
 await page.locator('#input-preparation').waitFor();
 await page.locator('#main').evaluate(el=>el.scrollTop=0);
 await page.screenshot({path:path.join(out,'central-preparation-saved.png'),fullPage:true});
 // Another page saves after workspace load, then once more while the editor is open.
 const route='plans/'+a+'/preparation';
 async function saveCount(count){
  const snapshot=await api(route);
  assert.ok(!JSON.stringify(snapshot.environments).includes('CHANGED'));
  return api(route,'PUT',{projectId:snapshot.projectId,revision:snapshot.revision,environmentRevision:snapshot.environmentRevision,environmentId:'local',values:{count}});
 }
 await saveCount(17);
 await page.locator('#expand-groups').click();await page.locator(`[data-plan="${a}"]`).click();await page.locator('#save-inputs').waitFor();
 const single=i=>page.locator(`#parameter-fields [data-param="${i}"]`);
 assert.equal(await single(0).inputValue(),'17');
 await single(2).fill('[]');await page.getByText('请输入合法的 object 值',{exact:true}).waitFor();
 await single(2).fill('{"mode":"edited"}');await choose(single(1),'是');
 await page.locator('#save-inputs').click();await page.getByText('执行输入已保存',{exact:true}).waitFor();
 const fresh=(await api(route)).plan.parameters;
 assert.equal(fresh[0].value,17);assert.equal(fresh[1].value,true);assert.deepEqual(fresh[2].value,{mode:'edited'});
 await saveCount(23);await single(0).fill('42');await page.locator('#save-inputs').click();
 await page.getByText(/计划已被智能体或其他页面修改/).waitFor();
 assert.equal((await api(route)).plan.parameters[0].value,23);assert.equal(await single(0).inputValue(),'42');
 // Publishing keeps plans pinned. Preview, cancel, then explicitly upgrade both from the preparation page.
 const reuse=async request=>{
  const body={projectId:list.projectId,environmentId:'local',planIds:[],...request};
  const preview=await api('reuse','POST',body);
  assert.ok((await api('reuse','POST',{...body,previewRevision:preview.revision})).saved);
 };
 const catalog=()=>api('reuse?projectId='+encodeURIComponent(list.projectId));
 const draft={name:'准备公共配置',variables:{amount:2},headers:{}};
 await reuse({action:'publish',draft});
 const {id}=(await catalog()).profiles.find(p=>p.name===draft.name);
 await reuse({action:'bind',id,version:1,planIds:[a,b],parameters:{count:'amount'}});
 await reuse({action:'publish',id,version:1,draft:{...draft,variables:{amount:3}}});
 await page.reload();await page.locator('.metric-grid').waitFor();
 await page.locator('nav [data-view="plans"]').click();await page.locator('#prepare-inputs').click();
 const panel=page.locator('#input-preparation .reuse');
 await panel.locator('summary').first().click();
 for(const name of [source.name,target.name]){
  const row=panel.locator('.reuse-row').filter({hasText:name});
  await row.getByText(/有可用更新 v2/).waitFor();
  await row.locator('.el-checkbox').click();
 }
 const upgrade=panel.getByRole('button',{name:/预览升级至 准备公共配置 v2/});
 const dialog=page.getByRole('dialog',{name:'核对变更'});
 await upgrade.click();await dialog.getByRole('button',{name:'取消'}).click();
 await dialog.waitFor({state:'hidden'});
 const bindings=async()=> (await catalog()).plans.filter(p=>[a,b].includes(p.id)).map(p=>[p.profile.version,p.profile.parameters.count]);
 assert.deepEqual(await bindings(),[[1,'amount'],[1,'amount']]);
 await upgrade.click();await dialog.getByRole('button',{name:'确认保存'}).click();
 await dialog.waitFor({state:'hidden'});
 assert.deepEqual(await bindings(),[[2,'amount'],[2,'amount']]);
 console.log('PASS: shared configuration update hint, cancel, batch confirmation and preserved mappings.');
 const sample=plan('自动准备样本',[step('read','GET:/Test/read',{input:{query:{id:'{{drawingId}}'}}})],
  [{name:'drawingId',type:'integer',description:'测试图纸',value:42}]);
 sample.environmentId='secondary';
 const blank=structuredClone(sample);blank.name='自动准备接收';blank.parameters[0].value=null;
 blank.steps.push(step('receive','GET:/public/catalog',{authRole:'recipient'}));
 const prepared=(await save([sample,blank])).plans[1].id;
 await page.locator('#reload-preparations').click();
 const panelAuto=page.locator('.project-preparation').filter({hasText:'recipient'});
 await panelAuto.locator('[data-auto-prepare]').click();
 const confirm=page.locator('.el-message-box');
 await confirm.getByText(/自动准备接收.*drawingId.*自动准备样本/).waitFor();
 assert.equal((await context({plan_id:prepared})).plan.parameters[0].value,null);
 await confirm.getByRole('button',{name:'确认补齐并检查'}).click();
 await page.getByText('已保存并重新检查，尚未执行测试',{exact:true}).waitFor();
 assert.equal((await context({plan_id:prepared})).plan.parameters[0].value,42);
 await panelAuto.getByText('一次配置缺失角色').click();
 const recipient=page.locator('.role-credential').last();
 assert.equal(await recipient.locator('[data-role="role"]').inputValue(),'recipient');
 await recipient.locator('[data-role="token"]').fill('fixture-recipient');
 await page.locator('#save-environment').click();
 await page.locator('#input-preparation').waitFor();
 assert.deepEqual((await api('preparations')).items.find(i=>i.planId===prepared).errors,[]);
 const autoPlan=structuredClone(blank);autoPlan.name='智能体自动准备';
 const autoContext=await context(), proposal=await save([autoPlan],autoContext,{auto_prepare:true,preview_only:true});
 assert.equal(proposal.saved,0);assert.ok(proposal.preparedInputs[0].includes('drawingId'));
 assert.deepEqual(proposal.changes[0].pendingInputs,[]);
 const confirmed=await save([autoPlan],autoContext,{auto_prepare:true,preview_revision:proposal.previewRevision});
 assert.equal(confirmed.plans[0].parameters[0].value,42);
 console.log('PASS: project autofill preview, save, missing role setup and readiness.');
 // A project switch invalidates the overview's environment and plan revisions.
 const old=await api('preparations');const otherProject=await api('projects','POST',{name:'集中准备隔离'});
 await api('preparations','PUT',{projectId:otherProject.id,environmentRevision:old.environmentRevision,items:[{planId:a,revision:old.items.find(i=>i.planId===a).revision,environmentId:'local',values:{count:77}}]},409);
 assert.equal((await api('preparations')).projectId,old.projectId);
 await page.reload();await page.locator('.metric-grid').waitFor();assert.deepEqual(counters(),calls);
 console.log('PASS: centralized preparation UI, explicit target/parameter reuse, typed inputs and files, no implicit same-name/auth sharing, atomic HTTP validation, plan/environment conflicts, project isolation, no business requests.');
};
