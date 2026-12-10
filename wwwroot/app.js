'use strict';
const $ = s => document.querySelector(s);
const esc = s => String(s ?? '').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const json = value => JSON.stringify(value,null,2);
const part = encodeURIComponent;
const statusText = value => ({running:'执行中',passed:'通过',failed:'失败',cancelled:'已取消',interrupted:'服务重启中断',queued:'等待',completed:'已完成'}[value] || value);
let workspace, projects=[], mcpConfig, currentView='overview', selectedApi, selectedPlan, selectedRun, preparation, draft, toastTimer, monitorTimer, monitoredExecution;
let renderVersion=0, pendingFiles=0;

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
async function refresh(){selectedApi=selectedPlan=selectedRun=draft=preparation=null;await load();await renderMain();}
function switchView(view){currentView=view;renderVersion++;draft=preparation=null;$('#search').value='';document.querySelectorAll('nav [data-view]').forEach(b=>b.classList.toggle('active',b.dataset.view===view));renderSidebar();guard(renderMain);}
function planNeedsRestructure(p){return !!p.dataRows?.length||p.steps.some(s=>s.kind==='manual'||s.preScript||s.postScript)||new Set(p.steps.map(s=>s.scenario||'')).size>1;}
function renderSidebar(){
 const q=$('#search').value.toLowerCase(),titles={overview:'项目总览',apis:'接口目录',plans:'AI计划',runs:'执行记录',mcp:'MCP连接',settings:'设置'};
 $('#sidebar-title').textContent=titles[currentView];$('#search').hidden=!['apis','plans','runs'].includes(currentView);$('#counts').textContent=`${workspace.apis.length} 个接口 · ${workspace.plans.length} 条计划`;
 if(currentView==='apis'){
  const groups=new Map();for(const a of workspace.apis.filter(a=>(a.name+a.path+a.description).toLowerCase().includes(q))){if(!groups.has(a.group))groups.set(a.group,[]);groups.get(a.group).push(a);}
  $('#sidebar').innerHTML=[...groups].map(([name,apis])=>`<details open><summary>${esc(name)} (${apis.length})</summary>${apis.map(a=>`<button class="api-item ${a.id===selectedApi?'selected':''}" data-api="${esc(a.id)}"><span class="method ${esc(a.method.toLowerCase())}">${esc(a.method)}</span>${esc(a.name)}</button>`).join('')}</details>`).join('')||'<p class="muted">让智能体通过MCP扫描接口。</p>';
  document.querySelectorAll('[data-api]').forEach(b=>b.onclick=()=>{selectedApi=b.dataset.api;renderSidebar();renderApi();});
 }else if(currentView==='plans'){
  $('#sidebar').innerHTML=workspace.plans.filter(p=>(p.name+p.category+p.description).toLowerCase().includes(q)).map(p=>`<button class="list-item ${p.id===selectedPlan?'selected':''}" data-plan="${esc(p.id)}">${esc(p.name)}<small>${esc(p.category||'测试计划')} · ${p.steps.length} 步${planNeedsRestructure(p)?' · 待整理':''}</small></button>`).join('')||'<p class="muted">告诉智能体测试目标，由其生成并保存计划。</p>';
  document.querySelectorAll('[data-plan]').forEach(b=>b.onclick=()=>guard(async()=>{selectedPlan=b.dataset.plan;renderSidebar();await renderPlan();}));
 }else if(currentView==='runs'){
  $('#sidebar').innerHTML=workspace.runs.filter(r=>r.planName.toLowerCase().includes(q)).map(r=>`<button class="list-item ${r.id===selectedRun?'selected':''}" data-run="${esc(r.id)}"><span class="${r.passed?'pass':'fail'}">${r.passed?'✓':'×'}</span> ${esc(r.planName)}<small>${new Date(r.startedAt).toLocaleString()}</small></button>`).join('')||'<p class="muted">执行后在这里查看报告。</p>';
  document.querySelectorAll('[data-run]').forEach(b=>b.onclick=()=>{selectedRun=b.dataset.run;renderSidebar();renderRun();});
 }else $('#sidebar').innerHTML='<p class="muted">接口与计划由智能体通过MCP维护，网页负责查看和执行。</p>';
}
async function renderMain(){return ({overview:renderOverview,apis:renderApi,plans:renderPlan,runs:renderRun,mcp:renderMcp,settings:renderSettings}[currentView])();}
function renderOverview(){
 const valid=workspace.runs.filter(r=>{const p=workspace.plans.find(p=>p.id===r.planId);return p&&!p.needsReview&&Date.parse(r.startedAt)>=Date.parse(p.updatedAt);});
 const latest=workspace.plans.map(p=>valid.find(r=>r.planId===p.id)).filter(Boolean);
 $('#main').innerHTML=`<h1>项目总览</h1><p class="subline">${esc(projects.find(p=>p.id===workspace.projectId)?.name)} · 查看接口，准备参数，执行计划，查看报告</p><div class="metric-grid">${[['API接口',workspace.apis.length],['测试计划',workspace.plans.length],['当前计划已通过',latest.filter(r=>r.passed).length],['需复查接口',workspace.plans.filter(p=>p.needsReview).length]].map(([label,n])=>`<div class="card"><strong>${n}</strong><p>${label}</p></div>`).join('')}</div><h3>最近执行</h3>${workspace.runs.slice(0,6).map(r=>`<p><button data-open-run="${esc(r.id)}">${esc(r.planName)}</button> <span class="${r.passed?'pass':'fail'}">${esc(statusText(r.status))}</span> · ${new Date(r.startedAt).toLocaleString()}</p>`).join('')||'<p class="muted">暂无执行记录。</p>'}<h3>待处理事项</h3>${workspace.plans.filter(p=>p.needsReview||p.parameters.some(x=>x.value==null)||p.steps.some(s=>s.kind==='manual')||p.dataRows?.length).map(p=>`<p><button data-open-plan="${esc(p.id)}">${esc(p.name)}</button> · ${p.needsReview?'接口变化，需智能体复查':'查看执行条件'}</p>`).join('')||'<p class="muted">打开计划可检查具体执行条件。</p>'}`;
 bindOpenLinks();
}
function bindOpenLinks(){document.querySelectorAll('[data-open-run]').forEach(b=>b.onclick=()=>{selectedRun=b.dataset.openRun;switchView('runs');});document.querySelectorAll('[data-open-plan]').forEach(b=>b.onclick=()=>{selectedPlan=b.dataset.openPlan;switchView('plans');});}
function renderApi(){
 const api=workspace.apis.find(a=>a.id===selectedApi)||workspace.apis[0];if(!api){$('#main').innerHTML='<h1>APIs</h1><p class="empty">让智能体通过MCP扫描项目并补充说明，接口会显示在这里。</p>';return;}
 selectedApi=api.id;
 $('#main').innerHTML=`<h1>${esc(api.name)}</h1><div class="route"><span class="method">${esc(api.method)}</span><code>${esc(api.path)}</code></div><h3>接口说明</h3><p class="desc">${esc(api.description||'暂无说明，可让智能体根据源码补充。')}</p><h3>请求参数</h3>${parameterTree(api.parameters)}<h3>请求体</h3>${api.requestSchema?schemaTree(api.requestSchema):'<p class="muted">无请求体定义。</p>'}<h3>响应结构</h3>${responseTree(api.responses)}${api.notes?`<h3>业务说明</h3><p class="desc">${esc(api.notes)}</p>`:''}`;
}
function parameterType(p){
 if(p.type&&p.type!=='auto')return p.type;
 if(p.value?.fileName!==undefined&&p.value?.base64!==undefined)return 'file';
 if(p.value!=null)return Array.isArray(p.value)?'array':typeof p.value;
 const find=(node,schema)=>{schema=schemaFor(schema);if(node===`{{${p.name}}}`)return schema?.format==='binary'?'file':schema?.type;if(!node||typeof node!=='object')return null;for(const [key,value] of Object.entries(node)){const t=find(value,Array.isArray(node)?schema?.items:schema?.properties?.[key]);if(t)return t;}return null;};
 for(const step of draft.steps){const api=step.apiSnapshot||workspace.apis.find(a=>a.id===step.apiId);const type=find(step.input?.body,api?.requestSchema);if(type)return type;}return 'string';
}
function parameterField(p,i){
 const type=parameterType(p);let input;
 if(p.choices?.length)input=`<select data-param="${i}"><option value="">待填写</option>${p.choices.map((v,n)=>`<option value="${n}" ${JSON.stringify(v)===JSON.stringify(p.value)?'selected':''}>${esc(typeof v==='string'?v:json(v))}</option>`).join('')}</select>`;
 else if(type==='boolean')input=`<select data-param="${i}"><option value="">待填写</option><option value="true" ${p.value===true?'selected':''}>是</option><option value="false" ${p.value===false?'selected':''}>否</option></select>`;
 else if(type==='file')input=`<input type="file" data-param="${i}"><small>${esc(p.value?.fileName||'未选择文件')} · 单文件最多${fileLimitMB()}MB</small>`;
 else if(['object','array'].includes(type))input=`<textarea data-param="${i}" rows="3" placeholder="${type==='array'?'[]':'{}'}">${p.value==null?'':esc(json(p.value))}</textarea>`;
 else input=`<input data-param="${i}" type="${['number','integer'].includes(type)?'number':/token|password|secret/i.test(p.name)?'password':'text'}" ${type==='integer'?'step="1"':type==='number'?'step="any"':''} value="${p.value==null?'':esc(p.value)}" autocomplete="off">`;
 const inherited=preparation?.inheritedHeaders?.[p.name];
 if(inherited)return `<div class="inherited-input"><p class="pass">${esc(p.name)}：已使用环境公共请求头 ${esc(inherited)}，无需重复填写。</p><details><summary>为本计划单独指定值（可选）</summary><label>${esc(p.name)}${input}<small class="muted">填写后覆盖环境值；留空继续使用公共配置。</small></label></details></div>`;
 return `<label>${esc(p.name)}${input}<small class="muted">${esc(p.description)}</small></label>`;
}
async function renderPlan(){
 const version=++renderVersion,id=selectedPlan||workspace.plans[0]?.id;
 if(!id){$('#main').innerHTML='<h1>AI计划</h1><p class="empty">向智能体提供源码、需求和设计资料，让它通过MCP生成计划。生成后点击顶部“刷新”。</p>';return;}
 selectedPlan=id;const projectId=workspace.projectId;
 const result=await request('plans/'+part(id)+'/preparation');
 if(version!==renderVersion||currentView!=='plans'||projectId!==workspace.projectId)return;
 preparation=result;draft=structuredClone(workspace.plans.find(p=>p.id===id));
 if(!draft)return;const unsupported=result.unsupported.length>0;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(draft.name)}</h1><span class="badge">${draft.steps.length} 步</span></div><p class="desc">${esc(draft.description||'此计划由智能体生成。')}</p><div id="readiness" class="${result.errors.length?'notice':'pass'}">${readinessText(result.errors)}</div>${unsupported?'<p class="notice">当前计划需要整理后才能运行，下面已列出原因。原步骤和数据完整保留，不会跳过必要检查。</p>':''}<section class="card"><h2>执行准备</h2><label>执行环境<select id="plan-environment">${environmentOptions(draft.environmentId)}</select></label><div id="parameter-fields">${draft.parameters.map(parameterField).join('')||'<p class="muted">没有需要填写的参数。</p>'}</div><div class="actions"><button id="save-inputs" ${unsupported?'disabled':''}>保存输入</button><button id="execute-plan" class="primary" ${unsupported?'disabled':''}>${unsupported?'需整理后执行':'执行测试'}</button></div><p class="muted">这里只填写输入；步骤和检查项由智能体维护。执行前自动检查，不会跳过缺失条件。</p></section><h3>执行步骤</h3>${draft.steps.map((step,i)=>{const api=step.apiSnapshot||workspace.apis.find(a=>a.id===step.apiId);return `<details class="card plan-step"><summary><b>${i+1}. ${esc(step.name)}</b> <span class="badge">${esc(api?.method||'')} ${esc(api?.path||step.apiId)}</span>${step.alwaysRun?' <span class="badge">失败后清理</span>':''}${step.poll?' <span class="badge">等待完成</span>':''}${step.kind==='download'?' <span class="badge">下载校验</span>':''}</summary>${step.kind==='manual'?`<p class="notice">${esc(step.instructions)}</p>`:''}<h4>请求参数</h4>${readOnlyInput(step.input)}${step.extract.length?`<h4>传递给后续步骤</h4><ul>${step.extract.map(x=>`<li>从 <code>${esc(x.jsonPath)}</code> 提取 <b>${esc(x.name)}</b></li>`).join('')}</ul>`:''}<h4>检查项</h4><ul>${step.assertions.map(a=>`<li>${esc(a.message||assertionText(a))}</li>`).join('')||'<li>无检查项，请让智能体补充</li>'}</ul></details>`;}).join('')}`;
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
function assertionText(a){return `${a.kind==='httpStatus'?'HTTP状态':a.path||'响应内容'} ${a.operator} ${json(a.expected)}`;}
function readinessText(errors){return errors.length?'<b>执行前需处理</b><ul>'+errors.map(e=>`<li>${esc(e)}</li>`).join('')+'</ul>':'执行条件已就绪';}
function readOnlyInput(input){
 const rows=[];function walk(node,path){if(node&&typeof node==='object'&&!Array.isArray(node)&&!Object.hasOwn(node,'base64')){for(const [key,value]of Object.entries(node))walk(value,path?path+'.'+key:key);}else{const sensitive=/token|password|secret|authorization|cookie|base64/i.test(path);const display=node?.base64!==undefined?node.fileName:sensitive&&!(typeof node==='string'&&node.includes('{{'))?'••••••':typeof node==='string'?node:json(node);rows.push(`<tr><td>${esc(path)}</td><td><code>${esc(display)}</code></td></tr>`);}}walk(input,'');return rows.length?`<table><tbody>${rows.join('')}</tbody></table>`:'<p class="muted">无额外参数，使用执行环境的公共配置。</p>';
}
async function readFile(field,p){
 const file=field.files[0];if(!file){p.value=null;field.setCustomValidity('');return;}
 field.setCustomValidity('正在读取文件，请稍候');pendingFiles++;
 try{if(file.size>(preparation?.maxFileBytes??50000000))throw Error(`单文件最多${fileLimitMB()}MB，请重新选择`);const base64=await new Promise((resolve,reject)=>{const reader=new FileReader();reader.onload=()=>resolve(reader.result.split(',')[1]);reader.onerror=()=>reject(Error('文件读取失败'));reader.onabort=()=>reject(Error('文件读取取消'));reader.readAsDataURL(file);});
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
 const run=value.run;panel.innerHTML=`<div class="section-head"><h2>${esc(value.name)} · ${esc(statusText(value.status))}</h2><button id="close-progress">收起</button></div><p>${run?`${run.steps.length} / ${run.totalSteps} 步 · ${esc(run.currentStepName||'')}`:'准备执行…'}</p>${value.error?`<p class="fail">${esc(value.error)}</p>`:''}<div class="actions">${value.status==='running'?'<button id="stop-execution" class="danger">停止执行</button>':run?`<button id="open-execution-report">查看报告</button>`:''}</div>`;
 button('close-progress',()=>{panel.remove();monitoredExecution=null;});button('stop-execution',()=>request('executions/'+part(id)+'/stop','POST'));
 button('open-execution-report',()=>{selectedRun=run.id;switchView('runs');panel.remove();});
 if(value.status==='running')monitorTimer=setTimeout(()=>guard(pollExecution),600);else{monitoredExecution=null;await load();if(['overview','runs'].includes(currentView))await renderMain();}
}
function renderRun(){
 const r=workspace.runs.find(r=>r.id===selectedRun)||workspace.runs[0];if(!r){$('#main').innerHTML='<h1>执行记录</h1><p class="empty">暂无报告。</p>';return;}selectedRun=r.id;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(r.planName)}</h1><span class="${r.passed?'pass':'fail'}">${esc(statusText(r.status))}</span><a class="report-link" href="/api/apiverify/runs/${part(r.id)}/report?format=html" download>导出HTML报告</a></div><p class="subline">${new Date(r.startedAt).toLocaleString()} · ${r.elapsedMs} ms · ${r.steps.filter(s=>s.passed).length} 步通过 · ${r.steps.filter(s=>!s.passed&&!s.skipped).length} 步失败</p>${r.steps.map((s,i)=>`<details class="card" open><summary><b class="${s.passed?'pass':'fail'}">${s.skipped?'跳过':s.passed?'通过':'失败'}</b> ${i+1}. ${esc(s.name)} ${s.dataRowName?` · ${esc(s.dataRowName)}`:''}<span class="badge">HTTP ${s.statusCode??'—'} · ${s.elapsedMs} ms</span></summary><p class="muted">${esc(s.method+' '+s.url)}</p>${s.error?`<p class="fail">${esc(s.error)}</p>`:''}${s.assertions.map(a=>`<p class="${a.passed?'pass':'fail'}">${a.passed?'✓':'×'} ${esc(a.message||'响应检查')} · ${a.error?esc(a.error):'实际值：'+esc(json(a.actual))}</p>`).join('')}<pre>${esc(json(s.responseBody))}</pre></details>`).join('')}`;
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
document.querySelectorAll('nav [data-view]').forEach(b=>b.onclick=()=>switchView(b.dataset.view));
$('#project-picker').onchange=()=>guard(async()=>{monitoredExecution=null;clearTimeout(monitorTimer);$('#execution-progress')?.remove();await request('projects/'+part($('#project-picker').value)+'/activate','PUT');await refresh();});
$('#search').oninput=renderSidebar;button('refresh',refresh);
guard(async()=>{await load();await renderMain();});
