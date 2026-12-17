'use strict';

// 将当前项目 ID 和删除范围一起提交。若请求途中切换项目，旧响应不能清空新项目的选择状态。
async function deleteWorkspaceItems(kind,ids,generationIds=[],all=false){
 const projectId=workspace.projectId,project=projects.find(p=>p.id===projectId)?.name||'当前项目';
 const scope=kind==='apis'?(all?'全部接口':`${ids.length} 个接口`):kind==='plans'?(all?'全部计划及生成记录':`${ids.length} 条计划${generationIds.length?`及 ${generationIds.length} 条生成记录`:''}`):(all?'全部执行记录及结果摘要':`${ids.length} 条执行记录`);
 const effects=kind==='apis'?'已保存计划的接口快照和执行报告会保留。重新扫描项目会重新导入源码中仍存在的接口。':kind==='plans'?'历史执行报告会保留。':'相关报告和结果摘要会同步清理；若还有较早记录，总览会显示剩余记录的最近结果。';
 if(!confirm(`删除项目“${project}”的${scope}？\n${effects}\n删除后无法恢复。`))return;
 const result=await request('maintenance/delete','POST',{projectId,kind,ids,generationIds,all});
 if(workspace.projectId!==projectId)return;
 renderVersion++;selectedApi=selectedPlan=selectedRun=selectedGeneration=draft=preparation=batchPreparation=null;
 await load();await renderMain();
 toast(`已删除 ${result.deleted}${kind==='apis'?' 个接口':kind==='plans'?' 条计划':' 条执行记录'}${result.deletedGenerations?`及 ${result.deletedGenerations} 条生成记录`:''}`);
}

function renderCleanup(kind){
 renderVersion++;draft=preparation=batchPreparation=null;
 cleanupKind=kind;
 const isApis=kind==='apis',isPlans=kind==='plans',projectId=workspace.projectId,q=$('#search').value.toLowerCase();
 const items=isApis?filteredApis():isPlans?workspace.plans.filter(p=>(p.name+(p.category||'未分类')+p.description).toLowerCase().includes(q)):filteredRuns();
 // 先在完整项目中判断生成记录是否还有关联计划，再应用搜索条件。筛选隐藏的计划仍然占用其生成记录。
 const orphans=isPlans?(workspace.generations||[]).filter(g=>!workspace.plans.some(p=>p.generationId===g.id)&&(g.goal+g.summary).toLowerCase().includes(q)):[];
 const title=isApis?'清理接口':isPlans?'清理 AI 计划':'清理执行记录';
 const description=isApis?'按左侧搜索筛选接口，再勾选删除。已保存计划的接口快照和执行报告会保留；重新扫描会导入源码中仍存在的接口。':isPlans?'删除计划后保留历史执行报告；无关联计划的生成记录可单独勾选删除。':'按左侧搜索、结果和时间筛选记录，再勾选删除。正在执行的任务需先停止或等待完成。';
 const clearLabel=isApis?'清空全部接口':isPlans?'清空全部计划及生成记录':'清空全部执行记录';
 $('#main').innerHTML=`<div class="section-head"><h1>${title}</h1><button id="close-cleanup">返回</button></div><p class="desc">${description}</p><div class="cleanup-toolbar"><button id="select-cleanup">全选当前列表</button><button id="clear-cleanup">取消选择</button><span id="cleanup-count" class="muted">已选 0 条</span><button id="delete-cleanup" class="danger" disabled>删除所选</button><button id="delete-all-cleanup" class="danger">${clearLabel}</button></div><div class="cleanup-list">${items.map(item=>`<label class="cleanup-item"><input type="checkbox" data-cleanup-id="${esc(item.id)}"><span><b>${esc(isApis||isPlans?item.name:item.planName)}</b><small>${isApis?`${esc(item.method)} ${esc(item.path)} · ${esc(apiControllerGroup(item))}`:isPlans?`${esc(item.category||'未分类')} · ${item.steps.length} 步`:`${esc(runCategory(item))} · ${esc(statusText(runStatus(item)))} · ${new Date(item.startedAt).toLocaleString()}`}</small></span></label>`).join('')||'<p class="muted">当前列表没有可删除的条目。</p>'}${orphans.length?`<h3>无关联计划的生成记录</h3>${orphans.map(g=>`<label class="cleanup-item"><input type="checkbox" data-cleanup-generation="${esc(g.id)}"><span><b>${esc(g.goal)}</b><small>${new Date(g.createdAt).toLocaleString()} · ${g.gaps.length} 项待补</small></span></label>`).join('')}`:''}</div>`;
 const selected=()=>({ids:[...document.querySelectorAll('[data-cleanup-id]:checked')].map(el=>el.dataset.cleanupId),generations:[...document.querySelectorAll('[data-cleanup-generation]:checked')].map(el=>el.dataset.cleanupGeneration)});
 const update=()=>{const value=selected(),count=value.ids.length+value.generations.length;$('#cleanup-count').textContent=`已选 ${count} 条`;$('#delete-cleanup').disabled=count===0;};
 document.querySelectorAll('[data-cleanup-id],[data-cleanup-generation]').forEach(el=>el.onchange=update);
 // “全选”只勾选当前筛选出的条目。“清空全部”单独提交 all 标记，范围是当前项目的该类数据。
 button('select-cleanup',()=>{document.querySelectorAll('[data-cleanup-id],[data-cleanup-generation]').forEach(el=>el.checked=true);update();});
 button('clear-cleanup',()=>{document.querySelectorAll('[data-cleanup-id],[data-cleanup-generation]').forEach(el=>el.checked=false);update();});
 button('delete-cleanup',async()=>{if(workspace.projectId!==projectId)throw Error('当前项目已切换，请重新选择');const value=selected();if(value.ids.length+value.generations.length)await deleteWorkspaceItems(kind,value.ids,value.generations);});
 button('delete-all-cleanup',()=>deleteWorkspaceItems(kind,[],[],true));
 button('close-cleanup',()=>{cleanupKind=null;return renderMain();});
}
