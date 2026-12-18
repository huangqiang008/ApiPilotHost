'use strict';
// 按执行时的分类和环境显示记录，按 ID 打开历史报告。
// 空字符串说明执行时确实未分类，只有 null 或缺失才回退到当前计划。删除计划前后端会为旧报告补记分类。
function runCategory(run){
 if(run.planCategory!=null)return run.planCategory.trim()||'未分类';
 const plan=workspace.plans.find(p=>p.id===run.planId);
 return plan?(plan.category?.trim()||'未分类'):'历史未分类';
}
function runStatus(run){return !run.status||run.status==='completed'?(run.passed?'passed':'failed'):run.status;}
function runEnvironment(run){return run.environmentName||run.environmentId||'历史环境未记录';}
// 按 ID 打开的报告可能早于最近 50 条。筛选、计数和渲染共用这份列表。
function reportRecords(){
 if(!openedReport||openedReport.projectId!==workspace.projectId||openedReport.run.id!==selectedRun)return workspace.runs;
 const detail=openedReport.run;
 return [detail,...workspace.runs.filter(r=>r.id!==detail.id)];
}
// 按浏览器本地自然日计算起止时间，包含首日零点、排除明日零点。使用报告开始时间排序。
function filteredRuns(now=new Date(),runs=reportRecords()){
 const q=$('#search').value.trim().toLowerCase(),filter=runFilters.get(workspace.projectId)||{status:'all',time:'all'};
 const start=new Date(now);start.setHours(0,0,0,0);if(filter.time!=='all')start.setDate(start.getDate()-(Number(filter.time)-1));
 const end=new Date(now);end.setHours(24,0,0,0);
 return runs.filter(r=>(r.planName+' '+runCategory(r)).toLowerCase().includes(q)&&(filter.status==='all'||runStatus(r)===filter.status)&&(filter.time==='all'||Date.parse(r.startedAt)>=start.getTime()&&Date.parse(r.startedAt)<end.getTime())).sort((a,b)=>Date.parse(b.startedAt)-Date.parse(a.startedAt));
}

let openedReport,reportRequest=0;
async function openRun(id){
 const projectId=workspace.projectId,version=renderVersion,requestId=++reportRequest;
 const active=()=>version===renderVersion&&projectId===workspace.projectId&&requestId===reportRequest;
 let run;
 try{run=await request('runs/'+part(id)+'?projectId='+part(projectId));}
 catch(e){
  if(!active())return;
  if(e.status===404)throw Error('当前项目未找到该报告，请刷新结果');
  throw e;
 }
 if(!active())return;
 if(run.id!==id)throw Error('报告编号不匹配，请刷新后重试');
 openedReport={projectId,run};runFilters.delete(projectId);selectedRun=id;switchView('runs');
 return true;
}

function renderRunSidebar(q){
 $('#plan-actions').innerHTML='<button id="cleanup-runs">清理执行记录</button>';
 button('cleanup-runs',()=>renderCleanup('runs'));
 const filter=runFilters.get(workspace.projectId)||{status:'all',time:'all'};
 $('#run-status-filter').value=filter.status;$('#run-time-filter').value=filter.time;
 const changeFilters=()=>{runFilters.set(workspace.projectId,{status:$('#run-status-filter').value,time:$('#run-time-filter').value});renderSidebar();renderRun();};
 $('#run-status-filter').onchange=$('#run-time-filter').onchange=changeFilters;
 const all=reportRecords(),records=filteredRuns(new Date(),all),groups=new Map();
 if(!records.some(r=>r.id===selectedRun))selectedRun=records[0]?.id;
 for(const run of records){const category=runCategory(run);if(!groups.has(category))groups.set(category,[]);groups.get(category).push(run);}
 $('#counts').textContent=`${records.length} / ${all.length} 次执行 · ${records.filter(r=>runStatus(r)==='failed').length} 次失败`;
 $('#sidebar').innerHTML=[...groups].map(([category,runs])=>{
  const key=JSON.stringify([workspace.projectId,category]);
  return `<details class="run-category-group" data-group-key="${esc(key)}" ${q||runCategoryOpen.get(key)===true?'open':''}><summary><span>${esc(category)}</span><small>${runs.length} 次 · ${runs.filter(r=>runStatus(r)==='failed').length} 失败</small></summary>${runs.map(r=>{const status=runStatus(r);return `<button class="list-item ${r.id===selectedRun?'selected':''}" data-run="${esc(r.id)}" title="${esc(r.planName)}"><span class="${status==='passed'?'pass':status==='failed'?'fail':'muted'}">${status==='passed'?'✓':status==='failed'?'×':'–'}</span> ${esc(r.planName)}<small>${new Date(r.startedAt).toLocaleString()} · ${esc(statusText(status))} · ${(r.elapsedMs/1000).toFixed(1)}秒</small></button>`;}).join('')}</details>`;
 }).join('')||`<p class="muted">${workspace.runs.length?'没有符合搜索或筛选条件的执行记录。':'执行后在这里查看报告。'}</p>`;
 document.querySelectorAll('.run-category-group').forEach(group=>group.querySelector('summary').onclick=()=>{if(!q)runCategoryOpen.set(group.dataset.groupKey,!group.open);});
 document.querySelectorAll('[data-run]').forEach(b=>b.onclick=()=>{cleanupKind=null;selectedRun=b.dataset.run;renderSidebar();renderRun();});
}

function renderRun(){
 const version=++reportRequest;
 if(cleanupKind==='runs'){renderCleanup('runs');return;}
 const records=filteredRuns(),r=records.find(r=>r.id===selectedRun)||records[0];if(!r){$('#main').innerHTML=`<h1>执行记录</h1><p class="empty">${workspace.runs.length?'没有符合搜索或筛选条件的执行记录。':'暂无报告。'}</p>`;return;}selectedRun=r.id;
 if(r.summaryOnly){
  const projectId=workspace.projectId;
  $('#main').textContent='正在读取报告…';
  request('runs/'+part(r.id)+'?projectId='+part(projectId)).then(run=>{
   if(version!==reportRequest||projectId!==workspace.projectId||selectedRun!==r.id||currentView!=='runs'||cleanupKind)return;
   openedReport={projectId,run};renderRun();
  }).catch(e=>{if(version===reportRequest&&currentView==='runs')$('#main').textContent=e.message;});
  return;
 }
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(r.planName)}</h1><span class="${r.passed?'pass':'fail'}">${esc(statusText(r.status))}</span><a class="report-link" href="/api/testpilot/runs/${part(r.id)}/report?format=html" download>导出HTML报告</a></div><p class="subline">${new Date(r.startedAt).toLocaleString()} · ${r.elapsedMs} ms · ${r.steps.filter(s=>s.passed).length} 步通过 · ${r.steps.filter(s=>!s.passed&&!s.skipped).length} 步失败</p>${r.steps.map((s,i)=>`<details class="card" open><summary><b class="${s.passed?'pass':'fail'}">${s.skipped?'跳过':s.passed?'通过':'失败'}</b> ${i+1}. ${esc(s.name)} ${s.dataRowName?` · ${esc(s.dataRowName)}`:''}<span class="badge">HTTP ${s.statusCode??'—'} · ${s.elapsedMs} ms</span>${authRoleBadge(s.authRole)}</summary><p class="muted">${esc(s.method+' '+s.url)}</p>${s.error?`<p class="fail">${esc(s.error)}</p>`:''}${s.assertions.map(a=>`<p class="${a.passed?'pass':'fail'}">${a.passed?'✓':'×'} ${esc(a.message||'响应检查')} · ${a.error?esc(a.error):'实际值：'+esc(json(a.actual))}</p>`).join('')}<pre>${esc(json(s.responseBody))}</pre></details>`).join('')}`;
 $('#main .section-head').insertAdjacentHTML('afterend',`<p id="run-context" class="desc">分类：${esc(runCategory(r))}${r.planCategory==null?(workspace.plans.some(p=>p.id===r.planId)?'（旧记录，按当前计划归类）':'（旧记录，无法确认原分类）'):''} · 环境：${esc(runEnvironment(r))}</p>`);
 const result=$('#main .section-head > span'),status=runStatus(r);result.textContent=statusText(status);result.className=status==='passed'?'pass':status==='failed'?'fail':'muted';
 $('#main .section-head').insertAdjacentHTML('beforeend','<button id="delete-run" class="danger">删除记录</button>');
 button('delete-run',()=>deleteWorkspaceItems('runs',[r.id]));
}
