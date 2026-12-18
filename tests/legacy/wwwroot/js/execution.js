'use strict';
// 批量预检、任务进度、停止操作及报告跳转。
// 从结果总览带来的 ID 只用于预选。重新获取预检结果后过滤掉不再就绪的计划，避免沿用旧状态。
async function renderBatchPreparation(preselectedIds=[]){
 const version=++renderVersion,projectId=workspace.projectId;
 let result;try{result=await request('executions/batch-preparation');}catch(e){if(e.message==='HTTP 404')throw Error('请先重启本地工作台，再刷新页面以启用批量执行');throw e;}
 if(version!==renderVersion||currentView!=='plans'||workspace.projectId!==projectId)return;
 if(result.projectId!==projectId)throw Error('当前项目已切换，请刷新后重试');draft=preparation=selectedGeneration=null;batchPreparation=result;
 const groups=new Map();for(const item of result.items){const category=item.category?.trim()||'未分类';if(!groups.has(category))groups.set(category,[]);groups.get(category).push(item);}
 $('#main').innerHTML=`<h1>批量执行计划</h1><p class="desc">使用各计划已保存的输入和环境，按下方顺序逐条执行。一条失败后继续下一条；停止后不再启动后续计划。关闭页面不会停止后台任务。</p><p class="muted">尚未保存的输入请先在单条计划中保存。缺参数、文件、待确认项或需整理的计划须补齐条件后重新检查。</p><div class="batch-toolbar"><button id="batch-select-ready">全选已就绪</button><button id="batch-clear">清空选择</button><button id="batch-recheck">重新检查</button><span id="batch-count" role="status"></span><button id="start-batch" class="primary" disabled>执行所选计划</button></div>${[...groups].map(([category,items])=>`<section class="card batch-category"><h2><label class="batch-category-select"><input type="checkbox" data-batch-category aria-label="选择${esc(category)}中已就绪的计划" ${items.every(i=>i.errors.length)?'disabled':''}>${esc(category)} <span class="badge">${items.length} 条</span></label></h2>${items.map(item=>`<div class="batch-plan"><input type="checkbox" data-batch-plan="${esc(item.planId)}" aria-label="选择${esc(item.name)}" ${item.errors.length?'disabled':''}><div><button class="batch-plan-name" data-open-plan="${esc(item.planId)}">${esc(item.name)}</button><p class="muted">${item.steps} 步 · ${esc(item.environment)}</p>${item.errors.length?`<p class="fail">未就绪：${item.errors.map(esc).join('；')}</p>`:'<p class="pass">已就绪</p>'}</div></div>`).join('')}</section>`).join('')||'<p class="muted">当前项目没有计划。</p>'}`;
 // 读取 DOM 顺序作为执行顺序。确认框和启动请求共用同一份 ID 列表，不能按勾选时间重新排序。
 const choices=()=>[...document.querySelectorAll('[data-batch-plan]:checked')].map(el=>el.dataset.batchPlan);
 const update=()=>{const count=choices().length;$('#batch-count').textContent=`已选 ${count} 条 · 每批最多 100 条`;$('#start-batch').disabled=count===0||count>100;document.querySelectorAll('.batch-category').forEach(group=>{const fields=[...group.querySelectorAll('[data-batch-plan]:not(:disabled)')],selected=fields.filter(el=>el.checked).length,box=group.querySelector('[data-batch-category]');box.checked=fields.length>0&&selected===fields.length;box.indeterminate=selected>0&&selected<fields.length;});};
 document.querySelectorAll('[data-batch-plan]').forEach(el=>el.onchange=update);
 document.querySelectorAll('[data-batch-category]').forEach(el=>el.onchange=()=>{el.closest('.batch-category').querySelectorAll('[data-batch-plan]:not(:disabled)').forEach(box=>box.checked=el.checked);update();});
 button('batch-select-ready',()=>{document.querySelectorAll('[data-batch-plan]:not(:disabled)').forEach(el=>el.checked=true);update();});
 button('batch-clear',()=>{document.querySelectorAll('[data-batch-plan]').forEach(el=>el.checked=false);update();});
 button('batch-recheck',()=>renderBatchPreparation());bindOpenLinks();
 if(preselectedIds.length){document.querySelectorAll('[data-batch-plan]').forEach(el=>{el.checked=!el.disabled&&preselectedIds.includes(el.dataset.batchPlan);});const blocked=result.items.filter(i=>preselectedIds.includes(i.planId)&&i.errors.length);if(blocked.length)toast(`${blocked.length} 条所选计划未就绪，未勾选；请查看对应原因。`);}
 update();
 button('start-batch',async()=>{
  if(batchPreparation!==result||workspace.projectId!==projectId)throw Error('当前项目或页面已切换，请重新检查');
  const planIds=choices(),items=planIds.map(id=>result.items.find(item=>item.planId===id));
  if(!planIds.length||planIds.length>100)throw Error('每批请选择1–100条计划');
  if(!confirm(`确认按顺序执行以下 ${items.length} 条计划？\n${items.map((item,i)=>`${i+1}. ${item.name}\n   ${item.environment}`).join('\n')}\n可能创建、修改或删除测试数据。一条失败后继续下一条。`))return;
  // 提交确认框使用的顺序和预检版本，服务端据此检查确认期间计划或环境是否发生变化。
  const execution=await request('executions','POST',{kind:'batch',projectId,revision:result.revision,planIds});
  if(workspace.projectId!==projectId)return;batchPreparation=null;
  $('#main').innerHTML='<h1>批次已启动</h1><p class="desc">查看右下方的逐条进度和报告。需要中断时点击“停止执行”。收起进度后，可在设置的“最近执行任务”中重新打开。</p><button id="show-batch-progress">查看批次进度</button>';
  button('show-batch-progress',()=>monitorExecution(execution.id));monitorExecution(execution.id);
 });
}

// 切换监控目标或关闭进度面板只影响网页轮询，后台任务由单独的停止操作取消。
function monitorExecution(id){monitoredExecution=id;clearTimeout(monitorTimer);guard(pollExecution);}
// 每次请求完成后再安排下一次轮询。请求返回时核对任务 ID，防止旧任务的响应重新打开已关闭的面板。
async function pollExecution(){
 const id=monitoredExecution;if(!id)return;const value=await request('executions/'+part(id));if(monitoredExecution!==id)return;
 let panel=$('#execution-progress');if(!panel){panel=document.createElement('section');panel.id='execution-progress';panel.setAttribute('aria-live','polite');document.body.append(panel);}
 const run=value.run,batch=value.suiteRun;panel.innerHTML=`<div class="section-head"><h2>${esc(value.name)} · ${esc(statusText(value.status))}</h2><button id="close-progress">收起</button></div>${batch?`<p>${batch.items.filter(i=>i.status==='passed').length} 条通过 · ${batch.items.filter(i=>i.status==='failed').length} 条失败 · ${batch.items.filter(i=>i.status==='queued').length} 条等待 · ${batch.items.filter(i=>i.status==='cancelled').length} 条取消</p><table><thead><tr><th>计划</th><th>结果</th></tr></thead><tbody>${batch.items.map(item=>`<tr><td>${esc(item.name)}</td><td class="${item.status==='passed'?'pass':item.status==='failed'?'fail':''}">${esc(statusText(item.status))}${item.runId?` <button data-execution-run="${esc(item.runId)}">报告</button>`:''}</td></tr>`).join('')}</tbody></table>`:''}<p>${run?`${run.steps.length} / ${run.totalSteps} 步 · ${esc(run.currentStepName||'')}`:batch?'等待启动下一条计划…':'准备执行…'}</p>${value.persistencePending?'<p class="fail">报告暂未保存，正在重试写入。</p>':''}${value.error?`<p class="fail">${esc(value.error)}</p>`:''}<div class="actions">${value.status==='running'?'<button id="stop-execution" class="danger">停止执行</button>':run&&!batch&&!value.persistencePending?`<button id="open-execution-report">查看报告</button>`:''}</div>`;
 button('close-progress',()=>{panel.remove();monitoredExecution=null;});button('stop-execution',()=>request('executions/'+part(id)+'/stop','POST'));
 button('open-execution-report',async()=>{if(await openRun(run.id))panel.remove();});
 document.querySelectorAll('[data-execution-run]').forEach(el=>el.onclick=()=>guard(()=>openRun(el.dataset.executionRun),el));
 if(value.status==='running'||value.persistencePending)monitorTimer=setTimeout(()=>guard(pollExecution),600);else{monitoredExecution=null;await load();if(['overview','runs'].includes(currentView))await renderMain();}
}
