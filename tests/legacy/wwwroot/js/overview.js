'use strict';

// 筛选条件按项目隔离。保存的是页面展示偏好，重新读取执行结果时可复用。
const resultFilters=new Map();
const resultStatuses=[['all','全部'],['passed','通过'],['failed','失败'],['running','执行中'],['cancelled','已取消'],['interrupted','已中断'],['not_run','未执行']];
let resultOverviewTimer;

// 统计由服务端按计划ID计算，网页筛选不改变整体统计的分母。
async function renderOverview(){
 clearTimeout(resultOverviewTimer);
 const version=++renderVersion,projectId=workspace.projectId;
 $('#main').innerHTML='<h1>当前自测结果</h1><p class="muted">正在汇总每条计划的最近执行结果…</p>';
 const result=await request('results/overview');
 if(version!==renderVersion||currentView!=='overview'||workspace.projectId!==projectId)return;
 if(result.projectId!==projectId)throw Error('当前项目已切换，请刷新查看');
 drawResultOverview(result,version);
}
function drawResultOverview(result,version){
 const filter=resultFilters.get(result.projectId)||{status:'all',category:'',keyword:''};
 // 刷新、切换项目或离开总览后，旧的异步回调和定时器都应停止更新当前页面。
 const active=()=>version===renderVersion&&currentView==='overview'&&workspace.projectId===result.projectId;
 if(!active())return;
 // 分组列表按筛选条件缩小，顶部总数和各分类的统计仍按该项目完整结果计算。
 const groups=new Map();
 for(const item of result.items.filter(i=>(filter.status==='all'||i.status===filter.status)&&(!filter.category||i.category===filter.category)&&(i.name+' '+i.category).toLowerCase().includes(filter.keyword.toLowerCase()))){
  if(!groups.has(item.category))groups.set(item.category,[]);groups.get(item.category).push(item);
 }
 const label=status=>resultStatuses.find(s=>s[0]===status)?.[1]||status;
 $('#main').innerHTML=`<h1>当前自测结果</h1><p class="subline">${esc(projects.find(p=>p.id===result.projectId)?.name)} · 每条计划只统计最新一次执行，历史记录仍可查看</p><div class="metric-grid result-metrics"><div class="card"><strong>${result.total}</strong><p>测试计划</p></div>${resultStatuses.slice(1).map(([key,text])=>`<button class="card" data-result-filter="${key}"><strong>${result.counts[key]||0}</strong><p>${text}</p></button>`).join('')}</div><p class="muted">结果不按计划修改时间或被测版本失效。未就绪是当前执行条件，不等同于执行失败；列表展示最近一次的实际结果。已取消/中断不会回退显示更早的通过。</p><div class="result-toolbar"><label>结果<select id="result-status">${resultStatuses.map(([key,text])=>`<option value="${key}" ${key===filter.status?'selected':''}>${text}</option>`).join('')}</select></label><label>分类<select id="result-category"><option value="">全部分类</option>${[...new Set(result.items.map(i=>i.category))].map(c=>`<option value="${esc(c)}" ${c===filter.category?'selected':''}>${esc(c)}</option>`).join('')}</select></label><label>搜索<input id="result-keyword" value="${esc(filter.keyword)}" placeholder="计划或分类名称"></label><button id="refresh-results">刷新结果</button></div><div class="result-toolbar"><button id="select-result-visible">选择当前列表中可执行的计划</button><button id="clear-result-selection">清空选择</button><button id="retry-result-failures">选择当前范围内失败项</button><span id="result-selection-count" role="status"></span><button id="execute-result-selection" class="primary" disabled>执行所选计划…</button></div><p class="muted">执行前会进入现有批量页面重新检查条件并确认，不会直接发送请求。每批最多100条。</p>${[...groups].map(([category,items])=>{const all=result.items.filter(i=>i.category===category);return `<section class="card result-category"><h2>${esc(category)} <span class="badge">分类共 ${all.length} 条 · 通过 ${all.filter(i=>i.status==='passed').length} · 失败 ${all.filter(i=>i.status==='failed').length} · 未执行 ${all.filter(i=>i.status==='not_run').length}</span></h2><div class="result-table-scroll"><table><thead><tr><th>选择</th><th>计划</th><th>最新结果</th><th>时间 / 环境</th><th>详情</th></tr></thead><tbody>${items.map(i=>`<tr data-result-plan="${esc(i.planId)}"><td><input type="checkbox" data-result-select="${esc(i.planId)}" aria-label="选择${esc(i.name)}" ${i.errors.length||i.status==='running'?'disabled':''}></td><td>${esc(i.name)}${i.errors.length?`<details><summary class="fail">当前未就绪</summary><ul>${i.errors.map(e=>`<li>${esc(e)}</li>`).join('')}</ul></details>`:''}</td><td class="${i.status==='passed'?'pass':i.status==='failed'?'fail':'muted'}">${esc(label(i.status))}</td><td>${i.startedAt?new Date(i.startedAt).toLocaleString():'—'}<br><small>${esc(i.environmentName||i.environmentId||(i.startedAt?'历史环境未记录':''))}</small></td><td><button data-open-plan="${esc(i.planId)}">计划</button> ${i.reportAvailable?`<button data-open-run="${esc(i.runId)}">最新报告</button>`:i.status==='running'?'<span class="muted">执行中</span>':i.startedAt?'<span class="muted">无保留报告</span>':''}</td></tr>`).join('')}</tbody></table></div></section>`;}).join('')||'<p class="empty">没有符合条件的计划。</p>'}`;
 document.querySelectorAll('[data-open-plan]').forEach(b=>b.onclick=()=>guard(async()=>{
  const id=b.dataset.openPlan;await load();if(!active())return;
  selectedGeneration=null;selectedPlan=id;switchView('plans');
 }));
 document.querySelectorAll('[data-open-run]').forEach(b=>b.onclick=()=>guard(()=>openRun(b.dataset.openRun),b));
 const updateFilter=()=>{resultFilters.set(result.projectId,{status:$('#result-status').value,category:$('#result-category').value,keyword:$('#result-keyword').value});drawResultOverview(result,version);};
 $('#result-status').onchange=updateFilter;$('#result-category').onchange=updateFilter;
 $('#result-keyword').oninput=()=>{const start=$('#result-keyword').selectionStart;updateFilter();$('#result-keyword').focus();$('#result-keyword').setSelectionRange(start,start);};
 document.querySelectorAll('[data-result-filter]').forEach(b=>b.onclick=()=>{$('#result-status').value=b.dataset.resultFilter;updateFilter();});
 button('refresh-results',renderOverview);
 const choices=()=>[...document.querySelectorAll('[data-result-select]:checked')].map(el=>el.dataset.resultSelect);
 const update=()=>{const count=choices().length;$('#result-selection-count').textContent=`已选 ${count} 条`;$('#execute-result-selection').disabled=count===0||count>100;};
 document.querySelectorAll('[data-result-select]').forEach(el=>el.onchange=update);
 button('select-result-visible',()=>{document.querySelectorAll('[data-result-select]:not(:disabled)').forEach(el=>el.checked=true);update();});
 button('clear-result-selection',()=>{document.querySelectorAll('[data-result-select]').forEach(el=>el.checked=false);update();});
 button('retry-result-failures',()=>{document.querySelectorAll('[data-result-select]').forEach(el=>el.checked=!el.disabled&&result.items.find(i=>i.planId===el.dataset.resultSelect)?.status==='failed');update();});
 // 选择结果只决定下一页的预选范围。执行环境、就绪条件和版本由批量准备页再次确认。
 button('execute-result-selection',async()=>{
  const ids=choices();if(!active())return;if(!ids.length||ids.length>100)throw Error('每批请选择1–100条计划');
  currentView='plans';selectedGeneration=null;renderVersion++;$('#search').value='';
  document.querySelectorAll('nav [data-view]').forEach(b=>b.classList.toggle('active',b.dataset.view==='plans'));
  renderSidebar();await renderBatchPreparation(ids);
 });update();
 // 执行中的总览自动刷新，用户正在选择重跑范围时保留选择。
 if(result.counts.running){clearTimeout(resultOverviewTimer);resultOverviewTimer=setTimeout(()=>{if(active()&&!choices().length)guard(renderOverview);},2000);}
}
