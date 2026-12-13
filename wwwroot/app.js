'use strict';
const $ = s => document.querySelector(s);
const esc = s => String(s ?? '').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const json = value => JSON.stringify(value,null,2);
const part = encodeURIComponent;
const statusText = value => ({running:'执行中',passed:'通过',failed:'失败',cancelled:'已取消',interrupted:'服务重启中断',queued:'等待',completed:'已完成'}[value] || value);
let workspace, projects=[], mcpConfig, currentView='overview', selectedApi, selectedPlan, selectedRun, selectedGeneration, preparation, draft, toastTimer, monitorTimer, monitoredExecution, batchPreparation;
let renderVersion=0, pendingFiles=0, cleanupKind=null;
const planCategoryOpen=new Map();
const apiGroupOpen=new Map();
const runCategoryOpen=new Map(),runFilters=new Map();

async function request(path,method='GET',body){
 const response=await fetch('/api/apiverify/'+path,{method,headers:body===undefined?{}:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});
 const text=await response.text();let result;try{result=text?JSON.parse(text):null;}catch{throw Error('服务返回异常，请检查工作台是否仍在运行');}
 if(!response.ok)throw Error(result?.error||result?.detail||(result?.errors?json(result.errors):'HTTP '+response.status));return result;
}
function toast(text){$('#toast').textContent=text;$('#toast').style.display='block';clearTimeout(toastTimer);toastTimer=setTimeout(()=>$('#toast').style.display='none',7000);}
async function guard(action,button){if(button)button.disabled=true;try{await action();}catch(e){toast(e.message);}finally{if(button?.isConnected)button.disabled=false;}}
function button(id,action){const el=$('#'+id);if(el)el.onclick=()=>guard(action,el);}
async function load(){
 [workspace,projects,mcpConfig]=await Promise.all([request('workspace'),request('projects'),request('mcp/config')]);
 $('#project-picker').innerHTML=projects.map(p=>`<option value="${esc(p.id)}" ${p.id===workspace.projectId?'selected':''}>${esc(p.name)}</option>`).join('');
 $('#mcp-status').textContent=mcpConfig.enabled?'● MCP 已启用':'● MCP 未启用';renderSidebar();
}
async function refresh(){cleanupKind=null;selectedApi=selectedPlan=selectedRun=selectedGeneration=draft=preparation=batchPreparation=null;await load();await renderMain();}
function switchView(view){cleanupKind=null;currentView=view;renderVersion++;draft=preparation=batchPreparation=null;$('#search').value='';document.querySelectorAll('nav [data-view]').forEach(b=>b.classList.toggle('active',b.dataset.view===view));renderSidebar();guard(renderMain);}
function planNeedsRestructure(p){return !!p.dataRows?.length||p.steps.some(s=>s.kind==='manual'||s.preScript||s.postScript)||new Set(p.steps.map(s=>s.scenario||'')).size>1;}
function apiControllerGroup(api){
 const group=api.group?.trim()||'未分组';
 // 旧扫描器以目录覆盖控制器名；标准路由可直接恢复显示，自定义路由需重新扫描元数据。
 if(/(^|[\\/])controllers$/i.test(group)||group==='根目录')return api.path.match(/^\/api\/(?:v\d+(?:\.\d+)?\/)?([^/{}]+)(?:\/|$)/i)?.[1]||group;
 return group;
}
function filteredApis(){const q=$('#search').value.toLowerCase();return workspace.apis.filter(a=>(a.name+a.path+a.description+apiControllerGroup(a)).toLowerCase().includes(q));}
function runCategory(run){
 if(run.planCategory!=null)return run.planCategory.trim()||'未分类';
 const plan=workspace.plans.find(p=>p.id===run.planId);
 return plan?(plan.category?.trim()||'未分类'):'历史未分类';
}
function runStatus(run){return !run.status||run.status==='completed'?(run.passed?'passed':'failed'):run.status;}
function runEnvironment(run){return run.environmentName||run.environmentId||'历史环境未记录';}
function filteredRuns(now=new Date()){
 const q=$('#search').value.trim().toLowerCase(),filter=runFilters.get(workspace.projectId)||{status:'all',time:'all'};
 const start=new Date(now);start.setHours(0,0,0,0);if(filter.time!=='all')start.setDate(start.getDate()-(Number(filter.time)-1));
 const end=new Date(now);end.setHours(24,0,0,0);
 return workspace.runs.filter(r=>(r.planName+' '+runCategory(r)).toLowerCase().includes(q)&&(filter.status==='all'||runStatus(r)===filter.status)&&(filter.time==='all'||Date.parse(r.startedAt)>=start.getTime()&&Date.parse(r.startedAt)<end.getTime())).sort((a,b)=>Date.parse(b.startedAt)-Date.parse(a.startedAt));
}
function openRun(id){runFilters.delete(workspace.projectId);selectedRun=id;switchView('runs');}
function setSidebarGroupsOpen(open){
 const apis=currentView==='apis',runs=currentView==='runs',state=apis?apiGroupOpen:runs?runCategoryOpen:planCategoryOpen;
 const names=apis?workspace.apis.map(apiControllerGroup):runs?workspace.runs.map(runCategory):workspace.plans.map(p=>p.category?.trim()||'未分类');
 for(const name of names)state.set(JSON.stringify([workspace.projectId,name]),open);
 document.querySelectorAll(apis?'.api-controller-group':runs?'.run-category-group':'.plan-category-group').forEach(group=>group.open=open);
}
function renderSidebar(){
 const q=$('#search').value.toLowerCase(),titles={overview:'项目总览',apis:'接口目录',plans:'AI计划',runs:'执行记录',mcp:'MCP连接',settings:'设置'};
 const hasSidebar=['apis','plans','runs'].includes(currentView);
 $('aside').hidden=!hasSidebar;$('.shell').classList.toggle('no-sidebar',!hasSidebar);
 $('#sidebar-title').textContent=titles[currentView];$('#search').hidden=!['apis','plans','runs'].includes(currentView);$('#counts').textContent=`${workspace.apis.length} 个接口 · ${workspace.plans.length} 条计划`;
 $('#group-controls').hidden=!hasSidebar;$('#run-filters').hidden=currentView!=='runs';
 $('#plan-actions').hidden=!hasSidebar;
 button('expand-groups',()=>setSidebarGroupsOpen(true));button('collapse-groups',()=>setSidebarGroupsOpen(false));
 if(currentView==='apis'){
  $('#plan-actions').innerHTML='<button id="cleanup-apis">清理接口</button>';
  button('cleanup-apis',()=>renderCleanup('apis'));
  const groups=new Map();for(const a of filteredApis()){const name=apiControllerGroup(a);if(!groups.has(name))groups.set(name,[]);groups.get(name).push(a);}
  $('#sidebar').innerHTML=[...groups].map(([name,apis])=>{const key=JSON.stringify([workspace.projectId,name]);return `<details class="api-controller-group" data-group-key="${esc(key)}" ${q||apiGroupOpen.get(key)===true?'open':''}><summary>${esc(name)} (${apis.length})</summary>${apis.map(a=>`<button class="api-item ${a.id===selectedApi?'selected':''}" data-api="${esc(a.id)}" title="${esc(a.name)}"><span class="method ${esc(a.method.toLowerCase())}">${esc(a.method)}</span>${esc(a.name)}</button>`).join('')}</details>`;}).join('')||`<p class="muted">${q?'没有匹配的接口。':'让智能体通过MCP扫描接口。'}</p>`;
  document.querySelectorAll('.api-controller-group').forEach(group=>group.querySelector('summary').onclick=()=>{if(!q)apiGroupOpen.set(group.dataset.groupKey,!group.open);});
  document.querySelectorAll('[data-api]').forEach(b=>b.onclick=()=>{cleanupKind=null;selectedApi=b.dataset.api;renderSidebar();renderApi();});
 }else if(currentView==='plans'){
  const groups=new Map();
  for(const p of workspace.plans.filter(p=>(p.name+(p.category||'未分类')+p.description).toLowerCase().includes(q))){const category=p.category?.trim()||'未分类';if(!groups.has(category))groups.set(category,[]);groups.get(category).push(p);}
  $('#sidebar').innerHTML=[...groups].map(([category,plans])=>{
   const key=JSON.stringify([workspace.projectId,category]);
   return `<details class="plan-category-group" data-category-key="${esc(key)}" ${q||planCategoryOpen.get(key)===true?'open':''}><summary><span>${esc(category)}</span><small>${plans.length} 条</small></summary>${plans.map(p=>`<button class="list-item ${p.id===selectedPlan?'selected':''}" data-plan="${esc(p.id)}" title="${esc(p.name)}">${esc(p.name)}<small>${p.steps.length} 步${planNeedsRestructure(p)?' · 待整理':''}</small></button>`).join('')}</details>`;
  }).join('')||`<p class="muted">${q?'没有匹配的计划。':'告诉智能体测试目标，由其生成并保存计划。'}</p>`;
  document.querySelectorAll('.plan-category-group').forEach(group=>group.querySelector('summary').onclick=()=>{if(!q)planCategoryOpen.set(group.dataset.categoryKey,!group.open);});
  $('#plan-actions').innerHTML='<button id="prepare-generation" class="primary">准备生成计划</button><button id="prepare-inputs">集中准备输入</button><button id="prepare-batch">批量执行</button><button id="cleanup-plans">清理计划</button>';
  button('cleanup-plans',()=>renderCleanup('plans'));
  $('#sidebar').insertAdjacentHTML('beforeend',`<h3>生成记录与待补项</h3>${(workspace.generations||[]).filter(g=>(g.goal+g.summary).toLowerCase().includes(q)).map(g=>`<button class="list-item" data-generation="${esc(g.id)}">${esc(g.goal)}<small>${generationModeText(g.mode)} · ${g.gaps.length} 项缺口</small></button>`).join('')}`);
  button('prepare-generation',()=>{cleanupKind=null;selectedPlan=selectedGeneration=null;renderGenerationStart();});
  button('prepare-batch',()=>{cleanupKind=null;return renderBatchPreparation();});
  button('prepare-inputs',()=>{cleanupKind=null;return renderInputPreparation();});
  document.querySelectorAll('[data-plan]').forEach(b=>b.onclick=()=>guard(async()=>{cleanupKind=null;batchPreparation=selectedGeneration=null;selectedPlan=b.dataset.plan;renderSidebar();await renderPlan();}));
  document.querySelectorAll('[data-generation]').forEach(b=>b.onclick=()=>{cleanupKind=null;selectedGeneration=b.dataset.generation;renderGeneration();});
 }else if(currentView==='runs'){
  $('#plan-actions').innerHTML='<button id="cleanup-runs">清理执行记录</button>';
  button('cleanup-runs',()=>renderCleanup('runs'));
  const filter=runFilters.get(workspace.projectId)||{status:'all',time:'all'};
  $('#run-status-filter').value=filter.status;$('#run-time-filter').value=filter.time;
  const changeFilters=()=>{runFilters.set(workspace.projectId,{status:$('#run-status-filter').value,time:$('#run-time-filter').value});renderSidebar();renderRun();};
  $('#run-status-filter').onchange=$('#run-time-filter').onchange=changeFilters;
  const records=filteredRuns(),groups=new Map();
  if(!records.some(r=>r.id===selectedRun))selectedRun=records[0]?.id;
  for(const run of records){const category=runCategory(run);if(!groups.has(category))groups.set(category,[]);groups.get(category).push(run);}
  $('#counts').textContent=`${records.length} / ${workspace.runs.length} 次执行 · ${records.filter(r=>runStatus(r)==='failed').length} 次失败`;
  $('#sidebar').innerHTML=[...groups].map(([category,runs])=>{
   const key=JSON.stringify([workspace.projectId,category]);
   return `<details class="run-category-group" data-group-key="${esc(key)}" ${q||runCategoryOpen.get(key)===true?'open':''}><summary><span>${esc(category)}</span><small>${runs.length} 次 · ${runs.filter(r=>runStatus(r)==='failed').length} 失败</small></summary>${runs.map(r=>{const status=runStatus(r);return `<button class="list-item ${r.id===selectedRun?'selected':''}" data-run="${esc(r.id)}" title="${esc(r.planName)}"><span class="${status==='passed'?'pass':status==='failed'?'fail':'muted'}">${status==='passed'?'✓':status==='failed'?'×':'–'}</span> ${esc(r.planName)}<small>${new Date(r.startedAt).toLocaleString()} · ${esc(statusText(status))} · ${(r.elapsedMs/1000).toFixed(1)}秒</small></button>`;}).join('')}</details>`;
  }).join('')||`<p class="muted">${workspace.runs.length?'没有符合搜索或筛选条件的执行记录。':'执行后在这里查看报告。'}</p>`;
  document.querySelectorAll('.run-category-group').forEach(group=>group.querySelector('summary').onclick=()=>{if(!q)runCategoryOpen.set(group.dataset.groupKey,!group.open);});
  document.querySelectorAll('[data-run]').forEach(b=>b.onclick=()=>{cleanupKind=null;selectedRun=b.dataset.run;renderSidebar();renderRun();});
 }else $('#sidebar').innerHTML='';
}
async function renderMain(){return ({overview:renderOverview,apis:renderApi,plans:renderPlan,runs:renderRun,mcp:renderMcp,settings:renderSettings}[currentView])();}
function bindOpenLinks(){document.querySelectorAll('[data-open-run]').forEach(b=>b.onclick=()=>{openRun(b.dataset.openRun);});document.querySelectorAll('[data-open-plan]').forEach(b=>b.onclick=()=>{selectedPlan=b.dataset.openPlan;switchView('plans');});}
function renderApi(){
 if(cleanupKind==='apis'){renderCleanup('apis');return;}
 const api=workspace.apis.find(a=>a.id===selectedApi)||workspace.apis[0];if(!api){$('#main').innerHTML='<h1>APIs</h1><p class="empty">让智能体通过MCP扫描项目并补充说明，接口会显示在这里。</p>';return;}
 selectedApi=api.id;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(api.name)}</h1><button id="delete-api" class="danger">删除接口</button></div><div class="route"><span class="method">${esc(api.method)}</span><code>${esc(api.path)}</code></div><h3>接口说明</h3><p class="desc">${esc(api.description||'暂无说明，可让智能体根据源码补充。')}</p><h3>请求参数</h3>${parameterTree(api.parameters)}<h3>请求体</h3>${api.requestSchema?schemaTree(api.requestSchema):'<p class="muted">无请求体定义。</p>'}<h3>响应结构</h3>${responseTree(api.responses)}${api.notes?`<h3>业务说明</h3><p class="desc">${esc(api.notes)}</p>`:''}`;
 button('delete-api',()=>deleteWorkspaceItems('apis',[api.id]));
}
function parameterType(p,plan=draft){
 if(p.type&&p.type!=='auto')return p.type;
 if(p.value?.fileName!==undefined&&(p.value?.base64!==undefined||p.value?.storedFile))return 'file';
 if(p.value!=null)return Array.isArray(p.value)?'array':typeof p.value;
 const find=(node,schema)=>{schema=schemaFor(schema);if(node===`{{${p.name}}}`)return schema?.format==='binary'?'file':schema?.type;if(!node||typeof node!=='object')return null;for(const [key,value] of Object.entries(node)){const t=find(value,Array.isArray(node)?schema?.items:schema?.properties?.[key]);if(t)return t;}return null;};
 for(const step of plan?.steps||[]){const api=step.apiSnapshot||workspace.apis.find(a=>a.id===step.apiId);const type=find(step.input?.body,api?.requestSchema);if(type)return type;}return 'string';
}
function parameterField(p,i,plan=draft,prep=preparation){
 const type=parameterType(p,plan);let input;
 if(p.choices?.length)input=`<select data-param="${i}"><option value="">待填写</option>${p.choices.map((v,n)=>`<option value="${n}" ${JSON.stringify(v)===JSON.stringify(p.value)?'selected':''}>${esc(typeof v==='string'?v:json(v))}</option>`).join('')}</select>`;
 else if(type==='boolean')input=`<select data-param="${i}"><option value="">待填写</option><option value="true" ${p.value===true?'selected':''}>是</option><option value="false" ${p.value===false?'selected':''}>否</option></select>`;
 else if(type==='file')input=`<input type="file" data-param="${i}"><small>${esc(p.value?.fileName||'未选择文件')} · 单文件最多${fileLimitMB()}MB</small>`;
 else if(['object','array'].includes(type))input=`<textarea data-param="${i}" rows="3" placeholder="${type==='array'?'[]':'{}'}">${p.value==null?'':esc(json(p.value))}</textarea>`;
 else input=`<input data-param="${i}" type="${['number','integer'].includes(type)?'number':/token|password|secret/i.test(p.name)?'password':'text'}" ${type==='integer'?'step="1"':type==='number'?'step="any"':''} value="${p.value==null?'':esc(p.value)}" autocomplete="off">`;
 const inherited=prep?.inheritedHeaders?.[p.name];
 if(inherited)return `<div class="inherited-input"><p class="pass">${esc(p.name)}：已使用环境公共请求头 ${esc(inherited)}，无需重复填写。</p><details><summary>为本计划单独指定值（可选）</summary><label>${esc(p.name)}${input}<small class="muted">填写后覆盖环境值；留空继续使用公共配置。</small></label></details></div>`;
 return `<label>${esc(p.name)}${input}<small class="muted">${esc(p.description)}</small></label>`;
}
async function renderPlan(){
 if(cleanupKind==='plans'){renderCleanup('plans');return;}
 if(selectedGeneration){renderGeneration();return;}
 const version=++renderVersion,id=selectedPlan||workspace.plans[0]?.id;
 if(!id){renderGenerationStart();return;}
 selectedPlan=id;const projectId=workspace.projectId;
 const result=await request('plans/'+part(id)+'/preparation');
 if(version!==renderVersion||currentView!=='plans'||projectId!==workspace.projectId)return;
 preparation=result;draft=structuredClone(workspace.plans.find(p=>p.id===id));
 if(!draft)return;const unsupported=result.unsupported.length>0;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(draft.name)}</h1><span class="badge">${draft.steps.length} 步</span></div><details class="plan-description"><summary>计划说明<span class="muted">（点击展开）</span></summary><p class="desc">${esc(draft.description||'此计划由智能体生成。')}</p></details><div id="readiness" class="${result.errors.length?'notice':'pass'}">${readinessText(result.errors)}</div>${unsupported?'<p class="notice">当前计划需要整理后才能运行，下面已列出原因。原步骤和数据完整保留，不会跳过必要检查。</p>':''}<section class="card"><h2>执行准备</h2><label>执行环境<select id="plan-environment">${environmentOptions(draft.environmentId)}</select></label><div id="parameter-fields">${draft.parameters.map((p,i)=>parameterField(p,i)).join('')||'<p class="muted">没有需要填写的参数。</p>'}</div><div class="actions"><button id="save-inputs" ${unsupported?'disabled':''}>保存输入</button><button id="execute-plan" class="primary" ${unsupported?'disabled':''}>${unsupported?'需整理后执行':'执行测试'}</button></div><p class="muted">这里只填写输入；步骤和检查项由智能体维护。执行前自动检查，不会跳过缺失条件。</p></section><h3>执行步骤</h3>${draft.steps.map((step,i)=>{const api=step.apiSnapshot||workspace.apis.find(a=>a.id===step.apiId);return `<details class="card plan-step"><summary><b>${i+1}. ${esc(step.name)}</b> <span class="badge">${esc(api?.method||'')} ${esc(api?.path||step.apiId)}</span>${step.alwaysRun?' <span class="badge">失败后清理</span>':''}${step.poll?' <span class="badge">等待完成</span>':''}${step.kind==='download'?' <span class="badge">下载校验</span>':''}</summary>${step.kind==='manual'?`<p class="notice">${esc(step.instructions)}</p>`:''}<h4>请求参数</h4>${readOnlyInput(step.input)}${step.extract.length?`<h4>传递给后续步骤</h4><ul>${step.extract.map(x=>`<li>从 <code>${esc(x.jsonPath)}</code> 提取 <b>${esc(x.name)}</b></li>`).join('')}</ul>`:''}<h4>检查项</h4><ul>${step.assertions.map(a=>`<li>${esc(a.message||assertionText(a))}</li>`).join('')||'<li>无检查项，请让智能体补充</li>'}</ul></details>`;}).join('')}`;
 $('#readiness').insertAdjacentHTML('beforebegin',designSummary(draft));
 $('#main .section-head').insertAdjacentHTML('beforeend','<button id="delete-plan" class="danger">删除计划</button>');
 const deletePlanId=draft.id;button('delete-plan',()=>deleteWorkspaceItems('plans',[deletePlanId]));
 button('view-generation',()=>{selectedGeneration=draft.generationId;renderGeneration();});
 if(unsupported){document.querySelectorAll('#plan-environment,[data-param]').forEach(field=>field.disabled=true);return;}
 $('#plan-environment').onchange=()=>{
  $('#readiness').className='notice';$('#readiness').textContent='环境已切换，保存输入或执行时会按新环境重新检查。';
  document.querySelectorAll('.inherited-input > p').forEach(el=>{el.className='muted';el.textContent='环境已切换，保存时重新检查公共请求头；无需复制凭据。';});
 };
 document.querySelectorAll('[data-param]').forEach(field=>{
  const p=draft.parameters[+field.dataset.param],type=parameterType(p);
  if(type==='file'){field.onchange=()=>guard(()=>readFile(field,p));return;}
  field.oninput=()=>{field.setCustomValidity('');try{let value=field.value===''?null:p.choices?.length?p.choices[+field.value]:['boolean','number','integer','object','array'].includes(type)?JSON.parse(field.value):field.value;
   if(value!==null&&(type==='integer'&&!Number.isInteger(value)||type==='number'&&typeof value!=='number'||type==='array'&&!Array.isArray(value)||type==='object'&&(Array.isArray(value)||typeof value!=='object')))throw Error();p.value=value;
  }catch{field.setCustomValidity('请输入合法的 '+type+' 值');}};
 });
 button('save-inputs',async()=>{await saveInputs();toast('执行输入已保存');});
 button('execute-plan',async()=>{const id=draft.id,projectId=workspace.projectId;const errors=await saveInputs();if(errors.length){$('#readiness')?.scrollIntoView({block:'center'});toast('尚未开始执行，请补齐上方列出的执行条件');return;}if(currentView!=='plans'||selectedPlan!==id||workspace.projectId!==projectId)throw Error('当前计划已切换，请在目标计划重新执行');const env=workspace.environments.find(e=>e.id===draft.environmentId);if(!confirm(`向 ${env?.baseUrl} 执行“${draft.name}”？\n可能创建、修改或删除测试数据。`))return;const execution=await request('executions','POST',{kind:'plan',targetId:id});monitorExecution(execution.id);});
}
function generationModeText(mode){return mode==='testCases'?'已有用例自动化':'开发自测';}
async function renderBatchPreparation(preselectedIds=[]){
 const version=++renderVersion,projectId=workspace.projectId;
 let result;try{result=await request('executions/batch-preparation');}catch(e){if(e.message==='HTTP 404')throw Error('请先重启本地工作台，再刷新页面以启用批量执行');throw e;}
 if(version!==renderVersion||currentView!=='plans'||workspace.projectId!==projectId)return;
 if(result.projectId!==projectId)throw Error('当前项目已切换，请刷新后重试');draft=preparation=selectedGeneration=null;batchPreparation=result;
 const groups=new Map();for(const item of result.items){const category=item.category?.trim()||'未分类';if(!groups.has(category))groups.set(category,[]);groups.get(category).push(item);}
 $('#main').innerHTML=`<h1>批量执行计划</h1><p class="desc">使用各计划已保存的输入和环境，按下方顺序逐条执行。一条失败后继续下一条；停止后不再启动后续计划。关闭页面不会停止后台任务。</p><p class="muted">尚未保存的输入请先在单条计划中保存。缺参数、文件、待确认项或需整理的计划须补齐条件后重新检查。</p><div class="batch-toolbar"><button id="batch-select-ready">全选已就绪</button><button id="batch-clear">清空选择</button><button id="batch-recheck">重新检查</button><span id="batch-count" role="status"></span><button id="start-batch" class="primary" disabled>执行所选计划</button></div>${[...groups].map(([category,items])=>`<section class="card batch-category"><h2><label class="batch-category-select"><input type="checkbox" data-batch-category aria-label="选择${esc(category)}中已就绪的计划" ${items.every(i=>i.errors.length)?'disabled':''}>${esc(category)} <span class="badge">${items.length} 条</span></label></h2>${items.map(item=>`<div class="batch-plan"><input type="checkbox" data-batch-plan="${esc(item.planId)}" aria-label="选择${esc(item.name)}" ${item.errors.length?'disabled':''}><div><button class="batch-plan-name" data-open-plan="${esc(item.planId)}">${esc(item.name)}</button><p class="muted">${item.steps} 步 · ${esc(item.environment)}</p>${item.errors.length?`<p class="fail">未就绪：${item.errors.map(esc).join('；')}</p>`:'<p class="pass">已就绪</p>'}</div></div>`).join('')}</section>`).join('')||'<p class="muted">当前项目没有计划。</p>'}`;
 const choices=()=>[...document.querySelectorAll('[data-batch-plan]:checked')].map(el=>el.dataset.batchPlan);
 const update=()=>{const count=choices().length;$('#batch-count').textContent=`已选 ${count} 条 · 每批最多 50 条`;$('#start-batch').disabled=count===0||count>50;document.querySelectorAll('.batch-category').forEach(group=>{const fields=[...group.querySelectorAll('[data-batch-plan]:not(:disabled)')],selected=fields.filter(el=>el.checked).length,box=group.querySelector('[data-batch-category]');box.checked=fields.length>0&&selected===fields.length;box.indeterminate=selected>0&&selected<fields.length;});};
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
  if(!planIds.length||planIds.length>50)throw Error('每批请选择1–50条计划');
  if(!confirm(`确认按顺序执行以下 ${items.length} 条计划？\n${items.map((item,i)=>`${i+1}. ${item.name}\n   ${item.environment}`).join('\n')}\n可能创建、修改或删除测试数据。一条失败后继续下一条。`))return;
  const execution=await request('executions','POST',{kind:'batch',projectId,revision:result.revision,planIds});
  if(workspace.projectId!==projectId)return;batchPreparation=null;
  $('#main').innerHTML='<h1>批次已启动</h1><p class="desc">查看右下方的逐条进度和报告。需要中断时点击“停止执行”。收起进度后，可在设置的“最近执行任务”中重新打开。</p><button id="show-batch-progress">查看批次进度</button>';
  button('show-batch-progress',()=>monitorExecution(execution.id));monitorExecution(execution.id);
 });
}
function renderGenerationStart(){
 renderVersion++;draft=preparation=batchPreparation=null;
 $('#main').innerHTML=`<h1>AI 辅助生成测试计划</h1><p class="desc">仅生成通过HTTP接口执行的集成测试，不生成单元测试。没有正式用例也可以做开发自测；已有用例时先筛选集成场景。将下面的任务描述交给已连接 MCP 的智能体，生成后点击顶部“刷新”。</p><section class="card"><label>生成方式<select id="generation-mode"><option value="selfTest">开发自测（无需正式用例）</option><option value="testCases">根据已有测试用例生成</option></select></label><label>测试目标<textarea id="generation-goal" rows="3" placeholder="例如：订单取消功能开发完成，检查主流程、状态限制、权限和重复操作"></textarea></label><label>资料位置或说明（可选）<textarea id="generation-material" rows="3" placeholder="需求/设计、源码变更范围；已有用例可提供文件位置或管理平台链接"></textarea></label><label>执行环境<select id="generation-environment">${environmentOptions(workspace.environments[0]?.id)}</select></label><button id="build-generation-prompt" class="primary">生成给智能体的任务描述</button><div id="generation-prompt-output" hidden><label>任务描述<textarea id="generation-prompt" rows="9" readonly></textarea></label><button id="copy-generation-prompt">复制任务描述</button></div><p class="muted">此处准备任务描述。智能体使用自身模型阅读资料、分析源码并通过 MCP 保存计划；无需另配 AI 服务。这里只生成和保存，不启动业务测试。</p></section>`;
 button('build-generation-prompt',()=>{
  const goal=$('#generation-goal').value.trim(),mode=$('#generation-mode').value,environmentId=$('#generation-environment').value;
  if(!goal)throw Error('请填写简短测试目标');if(!environmentId)throw Error('请先在设置中配置执行环境');
  const material=$('#generation-material').value.trim();
  $('#generation-prompt').value=`为 ApiVerify 项目“${projects.find(p=>p.id===workspace.projectId)?.name}”（projectId=${workspace.projectId}）生成${generationModeText(mode)}集成测试计划。目标：${goal}。\n能力边界：只设计公开HTTP接口的集成测试，验证业务流程及鉴权、数据库、存储、队列或外部服务交互；不生成纯函数、内部方法、mock隔离逻辑或简单字段空值/长度/类型穷举等单元测试。接口数量不是判断标准，单接口有明确集成价值也可纳入；保留有依据的代表性HTTP契约/权限/数据保护负例，不铺开简单参数组合。已有测例中的纯单元测试在generation.summary说明排除理由，不改原预期、不列为待补集成测试；全部不适用时保存plans=[]和范围摘要，不编造缺口。\n${material?'资料与范围：'+material+'。\n':''}先确认当前 MCP 项目匹配，调用 apiverify_get_plan_context，generation_mode=${mode}，environment_id=${environmentId}，goal 使用上述目标。${mode==='selfTest'?'没有正式测例也继续，根据目标、需求/设计和相关源码推导场景。':'先阅读已有测试用例，将带编号、版本及出处的内容通过 test_cases 或 test_case_files 传入；无法读取时明确告知，不猜测用例。'}\n阅读资料后将需求/设计摘录作为 reference_material，变更范围作为 changes 获取上下文。完整保留准备、业务操作、验证与必要清理，未知预期保留待确认，缺真实输入留 null。保存 generation 范围、来源及缺口，每条计划保存 design 场景摘要和依据；使用 apiverify_save_plans 的 project_id/revision 原子保存，修改已有计划保留 ID。先保存不要执行，最后汇总场景、待补条件及未自动覆盖项。`;
  $('#generation-prompt-output').hidden=false;
 });
 button('copy-generation-prompt',async()=>{await navigator.clipboard.writeText($('#generation-prompt').value);toast('任务描述已复制，交给已连接 MCP 的智能体');});
}
function designSummary(plan){
 const d=plan.design;if(!d)return '';
 const generation=(workspace.generations||[]).find(g=>g.id===plan.generationId);
 return `<section id="plan-design" class="card"><h2>测试场景与依据 <span class="badge">${generationModeText(generation?.mode)}</span></h2>${[['场景',d.scenario],['前置条件',d.preconditions],['关键业务操作',d.operations],['预期结果',d.expectedResult]].map(([name,text])=>`<h4>${name}</h4><p class="desc">${esc(text)}</p>`).join('')}<p class="${d.basis==='implementation'?'notice':'muted'}">预期依据：${esc(({requirement:'需求规则',design:'设计约束',testCase:'已有测试用例',contract:'明确接口契约',implementation:'当前实现，仅证明流程/契约/一致性，不证明业务规则正确'})[d.basis]||d.basis)}</p>${d.pendingConfirmations.length?`<div class="notice">以下业务规则待确认，暂不能执行：<ul>${d.pendingConfirmations.map(x=>`<li>${esc(x)}</li>`).join('')}</ul></div>`:''}${generation?'<button id="view-generation">查看生成来源及未覆盖项</button>':''}<p class="muted">需调整场景或预期时，将修改要求交给智能体维护此计划。</p></section>`;
}
function renderGeneration(){
 renderVersion++;draft=preparation=null;
 const g=(workspace.generations||[]).find(g=>g.id===selectedGeneration);if(!g){selectedGeneration=null;guard(renderPlan);return;}
 const plans=workspace.plans.filter(p=>p.generationId===g.id);
 $('#main').innerHTML=`<h1>${esc(g.goal)}</h1><p class="muted">${generationModeText(g.mode)} · ${new Date(g.createdAt).toLocaleString()} · 本页为生成记录，不是执行结果</p><h3>处理范围与局限</h3><p class="desc">${esc(g.summary)}</p><h3>已关联计划（${plans.length}）</h3>${plans.map(p=>`<p><button data-open-plan="${esc(p.id)}">${esc(p.name)}</button></p>`).join('')||'<p class="muted">本轮暂无可执行计划，见下方缺口。</p>'}<h3>未自动覆盖 / 待补测试项（${g.gaps.length}）</h3>${g.gaps.map(x=>`<section class="card"><b>${esc(x.scenario)}</b><p class="desc">原因：${esc(x.reason)}\n影响：${esc(x.impact)}</p></section>`).join('')||'<p class="muted">本轮未报告缺口，不代表完整需求覆盖或测试已通过。</p>'}<h3>来源依据</h3>${g.sources.map(s=>`<details class="card"><summary>${esc(s.id)} · ${esc(s.location)} · ${esc(s.version||'版本未记录')}</summary><p class="muted">${esc(s.kind)}</p><p class="desc">${esc(s.excerpt)}</p></details>`).join('')}`;
 $('#main h1').insertAdjacentHTML('afterend','<button id="delete-generation" class="danger">删除本轮生成记录及关联计划</button>');
 button('delete-generation',()=>deleteWorkspaceItems('plans',plans.map(p=>p.id),[g.id]));
 document.querySelectorAll('[data-open-plan]').forEach(b=>b.onclick=()=>{selectedGeneration=null;selectedPlan=b.dataset.openPlan;renderSidebar();guard(renderPlan);});
}
function assertionText(a){return `${a.kind==='httpStatus'?'HTTP状态':a.path||'响应内容'} ${a.operator} ${json(a.expected)}`;}
function readinessText(errors){return errors.length?'<b>执行前需处理</b><ul>'+errors.map(e=>`<li>${esc(e)}</li>`).join('')+'</ul>':'执行条件已就绪';}
function readOnlyInput(input){
 const rows=[];function walk(node,path){if(node&&typeof node==='object'&&!Array.isArray(node)&&!Object.hasOwn(node,'base64')){for(const [key,value]of Object.entries(node))walk(value,path?path+'.'+key:key);}else{const sensitive=/token|password|secret|authorization|cookie|base64/i.test(path);const display=node?.base64!==undefined?node.fileName:sensitive&&!(typeof node==='string'&&node.includes('{{'))?'••••••':typeof node==='string'?node:json(node);rows.push(`<tr><td>${esc(path)}</td><td><code>${esc(display)}</code></td></tr>`);}}walk(input,'');return rows.length?`<table><tbody>${rows.join('')}</tbody></table>`:'<p class="muted">无额外参数，使用执行环境的公共配置。</p>';
}
async function readFile(field,p,limits=preparation){
 const file=field.files[0];if(!file){p.value=null;field.setCustomValidity('');return;}
 field.setCustomValidity('正在读取文件，请稍候');pendingFiles++;
 try{if(file.size>(limits?.maxFileBytes??50000000))throw Error(`单文件最多${(limits?.maxFileBytes??50000000)/1000000}MB，请重新选择`);const base64=await new Promise((resolve,reject)=>{const reader=new FileReader();reader.onload=()=>resolve(reader.result.split(',')[1]);reader.onerror=()=>reject(Error('文件读取失败'));reader.onabort=()=>reject(Error('文件读取取消'));reader.readAsDataURL(file);});
  if(!field.isConnected||field.files[0]!==file)return;p.type='file';p.value={fileName:file.name,contentType:file.type||'application/octet-stream',base64};field.setCustomValidity('');field.nextElementSibling.textContent=file.name+` · 单文件最多${fileLimitMB()}MB`;
 }catch(e){if(field.isConnected&&field.files[0]===file)field.setCustomValidity(e.message);throw e;}finally{pendingFiles--;}
}
function fileLimitMB(){return (preparation?.maxFileBytes??50000000)/1000000;}
async function saveInputs(){
 if(pendingFiles)throw Error('文件仍在读取，请稍候');for(const field of document.querySelectorAll('[data-param]'))if(!field.reportValidity())throw Error('请修正执行参数');
 const id=draft.id,projectId=workspace.projectId;draft.environmentId=$('#plan-environment').value;
 const payload={projectId,revision:preparation.revision,environmentId:draft.environmentId,values:Object.fromEntries(draft.parameters.map(p=>[p.name,p.value]))};
 if(new Blob([JSON.stringify(payload)]).size>(preparation.maxPreparationBytes??100000000))throw Error('本次输入总量超过100MB，请减少文件数量或大小');
 const result=await request('plans/'+part(id)+'/preparation','PUT',payload);
 if(projectId!==workspace.projectId||selectedPlan!==id)throw Error('当前项目或计划已切换，请刷新查看保存结果');
 preparation.revision=result.revision;draft=result.plan;workspace.plans[workspace.plans.findIndex(p=>p.id===id)]=result.plan;$('#readiness').innerHTML=readinessText(result.errors);$('#readiness').className=result.errors.length?'notice':'pass';
 // 重新绑定参数控件，避免保存后第二次修改写进旧对象。
 await renderPlanAfterSave(id,result);return result.errors;
}
async function renderPlanAfterSave(id,result){await load();if(currentView==='plans'&&selectedPlan===id)await renderPlan();}
function monitorExecution(id){monitoredExecution=id;clearTimeout(monitorTimer);guard(pollExecution);}
async function pollExecution(){
 const id=monitoredExecution;if(!id)return;const value=await request('executions/'+part(id));if(monitoredExecution!==id)return;
 let panel=$('#execution-progress');if(!panel){panel=document.createElement('section');panel.id='execution-progress';panel.setAttribute('aria-live','polite');document.body.append(panel);}
 const run=value.run,batch=value.suiteRun;panel.innerHTML=`<div class="section-head"><h2>${esc(value.name)} · ${esc(statusText(value.status))}</h2><button id="close-progress">收起</button></div>${batch?`<p>${batch.items.filter(i=>i.status==='passed').length} 条通过 · ${batch.items.filter(i=>i.status==='failed').length} 条失败 · ${batch.items.filter(i=>i.status==='queued').length} 条等待 · ${batch.items.filter(i=>i.status==='cancelled').length} 条取消</p><table><thead><tr><th>计划</th><th>结果</th></tr></thead><tbody>${batch.items.map(item=>`<tr><td>${esc(item.name)}</td><td class="${item.status==='passed'?'pass':item.status==='failed'?'fail':''}">${esc(statusText(item.status))}${item.runId?` <button data-execution-run="${esc(item.runId)}">报告</button>`:''}</td></tr>`).join('')}</tbody></table>`:''}<p>${run?`${run.steps.length} / ${run.totalSteps} 步 · ${esc(run.currentStepName||'')}`:batch?'等待启动下一条计划…':'准备执行…'}</p>${value.error?`<p class="fail">${esc(value.error)}</p>`:''}<div class="actions">${value.status==='running'?'<button id="stop-execution" class="danger">停止执行</button>':run&&!batch?`<button id="open-execution-report">查看报告</button>`:''}</div>`;
 button('close-progress',()=>{panel.remove();monitoredExecution=null;});button('stop-execution',()=>request('executions/'+part(id)+'/stop','POST'));
 button('open-execution-report',()=>{openRun(run.id);panel.remove();});
 document.querySelectorAll('[data-execution-run]').forEach(el=>el.onclick=()=>guard(async()=>{const projectId=workspace.projectId;await load();if(projectId!==workspace.projectId)return;openRun(el.dataset.executionRun);}));
 if(value.status==='running')monitorTimer=setTimeout(()=>guard(pollExecution),600);else{monitoredExecution=null;await load();if(['overview','runs'].includes(currentView))await renderMain();}
}
function renderRun(){
 if(cleanupKind==='runs'){renderCleanup('runs');return;}
 const records=filteredRuns(),r=records.find(r=>r.id===selectedRun)||records[0];if(!r){$('#main').innerHTML=`<h1>执行记录</h1><p class="empty">${workspace.runs.length?'没有符合搜索或筛选条件的执行记录。':'暂无报告。'}</p>`;return;}selectedRun=r.id;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(r.planName)}</h1><span class="${r.passed?'pass':'fail'}">${esc(statusText(r.status))}</span><a class="report-link" href="/api/apiverify/runs/${part(r.id)}/report?format=html" download>导出HTML报告</a></div><p class="subline">${new Date(r.startedAt).toLocaleString()} · ${r.elapsedMs} ms · ${r.steps.filter(s=>s.passed).length} 步通过 · ${r.steps.filter(s=>!s.passed&&!s.skipped).length} 步失败</p>${r.steps.map((s,i)=>`<details class="card" open><summary><b class="${s.passed?'pass':'fail'}">${s.skipped?'跳过':s.passed?'通过':'失败'}</b> ${i+1}. ${esc(s.name)} ${s.dataRowName?` · ${esc(s.dataRowName)}`:''}<span class="badge">HTTP ${s.statusCode??'—'} · ${s.elapsedMs} ms</span></summary><p class="muted">${esc(s.method+' '+s.url)}</p>${s.error?`<p class="fail">${esc(s.error)}</p>`:''}${s.assertions.map(a=>`<p class="${a.passed?'pass':'fail'}">${a.passed?'✓':'×'} ${esc(a.message||'响应检查')} · ${a.error?esc(a.error):'实际值：'+esc(json(a.actual))}</p>`).join('')}<pre>${esc(json(s.responseBody))}</pre></details>`).join('')}`;
 $('#main .section-head').insertAdjacentHTML('afterend',`<p id="run-context" class="desc">分类：${esc(runCategory(r))}${r.planCategory==null?(workspace.plans.some(p=>p.id===r.planId)?'（旧记录，按当前计划归类）':'（旧记录，无法确认原分类）'):''} · 环境：${esc(runEnvironment(r))}</p>`);
 const result=$('#main .section-head > span'),status=runStatus(r);result.textContent=statusText(status);result.className=status==='passed'?'pass':status==='failed'?'fail':'muted';
 $('#main .section-head').insertAdjacentHTML('beforeend','<button id="delete-run" class="danger">删除记录</button>');
 button('delete-run',()=>deleteWorkspaceItems('runs',[r.id]));
}
function renderMcp(){
 const tools=[['scan_apis','扫描、预览和应用接口'],['get_apis','搜索及读取接口'],['complete_descriptions','根据源码补充并保存说明'],['get_plan_context','读取计划、接口及设计上下文'],['save_plans','创建或更新计划'],['validate_plan','检查执行条件'],['execute_plan','明确启动测试'],['execution','查询进度、报告或停止']];
 $('#main').innerHTML=`<h1>MCP</h1><p class="subline">使用当前智能体维护接口与计划，无需另配AI服务。</p><section class="card"><h2>${mcpConfig.enabled?'连接服务已启用':'连接服务未启用'}</h2><p class="muted">${esc(location.origin+'/api/apiverify/mcp')}</p><div class="actions"><button id="disable-mcp">关闭</button><button id="enable-mcp" class="primary">启用并生成配置</button></div><div id="connection-config"></div></section><table><thead><tr><th>工具</th><th>作用</th></tr></thead><tbody>${tools.map(([name,desc])=>`<tr><td><code>apiverify_${name}</code></td><td>${desc}</td></tr>`).join('')}</tbody></table><p class="muted">启用后本机进程均可访问；执行必须明确触发。连接配置不代表客户端已连接。</p>`;
 button('enable-mcp',async()=>{const config=await request('mcp/config','PUT',{enabled:true,baseUrl:location.origin});mcpConfig=config;$('#mcp-status').textContent='● MCP 已启用';$('#connection-config').innerHTML='<label>客户端<select id="mcp-format"><option value="codex">Codex</option><option value="claude">Claude Desktop</option><option value="cursor">Cursor</option></select></label><textarea id="mcp-config" class="code" rows="8" readonly></textarea><button id="copy-mcp">复制配置</button>';const update=()=>$('#mcp-config').value=config.configuration[$('#mcp-format').value];$('#mcp-format').onchange=update;update();button('copy-mcp',async()=>{await navigator.clipboard.writeText($('#mcp-config').value);toast('配置已复制');});});
 button('disable-mcp',async()=>{await request('mcp/config','PUT',{enabled:false});await load();renderMcp();});
}
function environmentOptions(id){return workspace.environments.map(e=>`<option value="${esc(e.id)}" ${e.id===id?'selected':''}>${esc(e.name+' · '+e.baseUrl)}</option>`).join('');}
function renderSettings(){
 const p=projects.find(p=>p.id===workspace.projectId);
 $('#main').innerHTML=`<h1>设置</h1><section class="card"><h2>项目</h2><label>名称<input id="project-name" value="${esc(p.name)}"></label><label>源码目录或Web项目文件<input id="project-source" value="${esc(p.sourcePath||'')}" placeholder="供智能体扫描和读取源码"></label><div class="actions"><button id="new-project">新建项目</button><button id="save-project">保存项目设置</button></div></section><section class="card"><h2>执行环境</h2><label>选择环境<select id="environment-picker">${environmentOptions(workspace.environments[0]?.id)}</select></label><div id="environment-fields"></div><div class="actions"><button id="new-environment">新建环境</button><button id="save-environment" class="primary">保存环境</button></div></section><h3>最近执行任务</h3>${(workspace.executions||[]).slice(0,6).map(e=>`<p>${esc(e.name)} · ${esc(statusText(e.status))} <button data-monitor="${esc(e.id)}">查看进度或结果</button></p>`).join('')||'<p class="muted">暂无任务。</p>'}`;
 let newEnvironmentId=null;
 const fill=()=>{newEnvironmentId=null;const e=workspace.environments.find(x=>x.id===$('#environment-picker').value);showEnvironment(e);};
 function showEnvironment(e){const headers={...e.headers},key=Object.keys(headers).find(k=>k.toLowerCase()==='token'),token=key?headers[key]:'';if(key)delete headers[key];$('#environment-fields').innerHTML=`<label>名称<input id="env-name" value="${esc(e.name)}"></label><label>服务地址<input id="env-url" type="url" value="${esc(e.baseUrl)}"></label><label>公共token<input id="env-token" type="password" value="${esc(token)}" autocomplete="off"></label><label>其他公共请求头<textarea id="env-headers" class="code" rows="3">${esc(json(headers))}</textarea></label><label>环境变量<textarea id="env-vars" class="code" rows="3">${esc(json(e.variables))}</textarea></label>`;}
 fill();$('#environment-picker').onchange=fill;
 button('new-environment',()=>{newEnvironmentId='env_'+crypto.randomUUID().replaceAll('-','');showEnvironment({name:'测试环境',baseUrl:'http://localhost:8001',headers:{},variables:{}});});
 button('save-environment',async()=>{const headers=JSON.parse($('#env-headers').value),variables=JSON.parse($('#env-vars').value);if(!headers||Array.isArray(headers)||typeof headers!=='object'||!variables||Array.isArray(variables)||typeof variables!=='object')throw Error('请求头和变量须为JSON对象');if(Object.keys(headers).some(k=>k.toLowerCase()==='token'))throw Error('请在公共token栏填写token');if($('#env-token').value)headers.token=$('#env-token').value;const id=newEnvironmentId||$('#environment-picker').value;await request('environments/'+part(id),'PUT',{name:$('#env-name').value,baseUrl:$('#env-url').value,headers,variables});await load();renderSettings();toast('环境已保存');});
 button('save-project',async()=>{await request('projects/'+part(p.id),'PUT',{name:$('#project-name').value.trim(),sourcePath:$('#project-source').value.trim()||null});await load();renderSettings();toast('项目已保存');});
 button('new-project',async()=>{const name=prompt('项目名称');if(!name?.trim())return;await request('projects','POST',{name:name.trim()});await refresh();});
 document.querySelectorAll('[data-monitor]').forEach(b=>b.onclick=()=>monitorExecution(b.dataset.monitor));
}
document.querySelectorAll('nav [data-view]').forEach(b=>{b.disabled=true;b.onclick=()=>switchView(b.dataset.view);});
$('#project-picker').onchange=()=>guard(async()=>{monitoredExecution=null;clearTimeout(monitorTimer);$('#execution-progress')?.remove();await request('projects/'+part($('#project-picker').value)+'/activate','PUT');await refresh();});
$('#search').oninput=()=>{renderSidebar();if(cleanupKind)renderCleanup(cleanupKind);else if(currentView==='runs')renderRun();};button('refresh',refresh);
guard(async()=>{await load();document.querySelectorAll('nav [data-view]').forEach(b=>b.disabled=false);await renderMain();});
