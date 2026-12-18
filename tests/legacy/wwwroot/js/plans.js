'use strict';
// 计划列表、单计划草稿、执行角色和输入保存。集中准备也复用这里的参数控件。
// 侧栏只提供兼容性提示。调整旧计划支持范围时，需同步检查服务端 TestPilotCompactPolicy.Unsupported。
function planNeedsRestructure(p){return !!p.dataRows?.length||p.steps.some(s=>s.kind==='manual'||s.preScript||s.postScript)||new Set(p.steps.map(s=>s.scenario||'')).size>1;}

function renderPlanSidebar(q){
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
}

// 单计划和集中准备共用类型推断。依次查看显式类型、已有值、请求体中完整占位符对应的模型，最后回退到文本。
function parameterType(p,plan=draft){
 if(p.type&&p.type!=='auto')return p.type;
 if(p.value?.fileName!==undefined&&(p.value?.base64!==undefined||p.value?.storedFile))return 'file';
 if(p.value!=null)return Array.isArray(p.value)?'array':typeof p.value;
 const find=(node,schema)=>{schema=schemaFor(schema);if(node===`{{${p.name}}}`)return schema?.format==='binary'?'file':schema?.type;if(!node||typeof node!=='object')return null;for(const [key,value] of Object.entries(node)){const t=find(value,Array.isArray(node)?schema?.items:schema?.properties?.[key]);if(t)return t;}return null;};
 for(const step of plan?.steps||[]){const api=step.apiSnapshot||workspace.apis.find(a=>a.id===step.apiId);const type=find(step.input?.body,api?.requestSchema);if(type)return type;}return 'string';
}
// 选项控件用数组下标作为 DOM 值，提交时取回原始 JSON 值，避免数字、布尔值和字符串被当成同一种类型。
function parameterField(p,i,plan=draft,prep=preparation,limits=preparation){
 const type=parameterType(p,plan);let input;
 if(p.choices?.length)input=`<select data-param="${i}"><option value="">待填写</option>${p.choices.map((v,n)=>`<option value="${n}" ${JSON.stringify(v)===JSON.stringify(p.value)?'selected':''}>${esc(typeof v==='string'?v:json(v))}</option>`).join('')}</select>`;
 else if(type==='boolean')input=`<select data-param="${i}"><option value="">待填写</option><option value="true" ${p.value===true?'selected':''}>是</option><option value="false" ${p.value===false?'selected':''}>否</option></select>`;
 else if(type==='file')input=`<input type="file" data-param="${i}"><small>${esc(p.value?.fileName||'未选择文件')} · 单文件最多${fileLimitMB(limits)}MB</small>`;
 else if(['object','array'].includes(type))input=`<textarea data-param="${i}" rows="3" placeholder="${type==='array'?'[]':'{}'}">${p.value==null?'':esc(json(p.value))}</textarea>`;
 else input=`<input data-param="${i}" type="${['number','integer'].includes(type)?'number':/token|password|secret/i.test(p.name)?'password':'text'}" ${type==='integer'?'step="1"':type==='number'?'step="any"':''} value="${p.value==null?'':esc(p.value)}" autocomplete="off">`;
 const inherited=prep?.inheritedHeaders?.[p.name];
 if(inherited)return `<div class="inherited-input"><p class="pass">${esc(p.name)}：已使用环境公共请求头 ${esc(inherited)}，无需重复填写。</p><details><summary>为本计划单独指定值（可选）</summary><label>${esc(p.name)}${input}<small class="muted">填写后覆盖环境值；留空继续使用公共配置。</small></label></details></div>`;
 return `<label>${esc(p.name)}${input}<small class="muted">${esc(p.description)}</small></label>`;
}

// 计划、环境选项和版本由同一次读取提供。工作区会因进度刷新而替换，不能用作编辑基线。
async function renderPlan(){
 if(cleanupKind==='plans'){renderCleanup('plans');return;}
 if(selectedGeneration){renderGeneration();return;}
 const version=++renderVersion,id=selectedPlan||workspace.plans[0]?.id;
 if(!id){renderGenerationStart();return;}
 selectedPlan=id;const projectId=workspace.projectId;
 draft=preparation=null;
 $('#main').innerHTML='<p class="muted">正在读取计划…</p>';
 const result=await request('plans/'+part(id)+'/preparation');
 if(version!==renderVersion||currentView!=='plans'||projectId!==workspace.projectId||selectedPlan!==id)return;
 drawPlan(result);
}
function drawPlan(result){
 if(result.projectId!==workspace.projectId||result.plan?.id!==selectedPlan)throw Error('项目或计划已切换，请刷新后重试');
 preparation=result;draft=structuredClone(result.plan);
 const index=workspace.plans.findIndex(p=>p.id===draft.id);
 if(index>=0)workspace.plans[index]=result.plan;
 renderSidebar();
 const unsupported=result.unsupported.length>0;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(draft.name)}</h1><span class="badge">${draft.steps.length} 步</span></div><details class="plan-description"><summary>计划说明<span class="muted">（点击展开）</span></summary><p class="desc">${esc(draft.description||'此计划由智能体生成。')}</p></details><div id="readiness" class="${result.errors.length?'notice':'pass'}">${readinessText(result.errors)}</div>${unsupported?'<p class="notice">当前计划需要整理后才能运行，下面已列出原因。原步骤和数据完整保留，不会跳过必要检查。</p>':''}<section class="card"><h2>执行准备</h2><label>执行环境<select id="plan-environment">${environmentOptions(draft.environmentId,preparation.environments)}</select></label><div id="parameter-fields">${draft.parameters.map((p,i)=>parameterField(p,i)).join('')||'<p class="muted">没有需要填写的参数。</p>'}</div><div class="actions"><button id="save-inputs" ${unsupported?'disabled':''}>保存输入</button><button id="execute-plan" class="primary" ${unsupported?'disabled':''}>${unsupported?'需整理后执行':'执行测试'}</button></div><p class="muted">可填写输入、修改每步执行角色；选择后点击“保存输入”。执行前自动检查角色token及其他条件。</p></section><h3>执行步骤</h3>${draft.steps.map((step,i)=>{const api=step.apiSnapshot||workspace.apis.find(a=>a.id===step.apiId);return `<details class="card plan-step"><summary><b>${i+1}. ${esc(step.name)}</b> <span class="badge">${esc(api?.method||'')} ${esc(api?.path||step.apiId)}</span><span data-step-role-badge="${i}">${authRoleBadge(step.authRole)}</span>${step.alwaysRun?' <span class="badge">失败后清理</span>':''}${step.poll?' <span class="badge">等待完成</span>':''}${step.kind==='download'?' <span class="badge">下载校验</span>':''}</summary>${step.kind==='manual'?`<p class="notice">${esc(step.instructions)}</p>`:''}${step.kind!=='manual'?stepRoleField(step,i):''}<h4>请求参数</h4>${readOnlyInput(step.input)}${step.extract.length?`<h4>传递给后续步骤</h4><ul>${step.extract.map(x=>`<li>从 <code>${esc(x.jsonPath)}</code> 提取 <b>${esc(x.name)}</b></li>`).join('')}</ul>`:''}<h4>检查项</h4><ul>${step.assertions.map(a=>`<li>${esc(a.message||assertionText(a))}</li>`).join('')||'<li>无检查项，请让智能体补充</li>'}</ul></details>`;}).join('')}`;
 $('#readiness').insertAdjacentHTML('beforebegin',designSummary(draft));
 $('#main .section-head').insertAdjacentHTML('beforeend','<button id="delete-plan" class="danger">删除计划</button>');
 const deletePlanId=draft.id;button('delete-plan',()=>deleteWorkspaceItems('plans',[deletePlanId]));
 button('view-generation',()=>{selectedGeneration=draft.generationId;renderGeneration();});
 if(unsupported){document.querySelectorAll('#plan-environment,[data-param],[data-step-role]').forEach(field=>field.disabled=true);return;}
 document.querySelectorAll('[data-step-role]').forEach(field=>field.onchange=()=>{
  const i=+field.dataset.stepRole;draft.steps[i].authRole=field.value;
  document.querySelector(`[data-step-role-badge="${i}"]`).innerHTML=authRoleBadge(field.value);
  $('#readiness').className='notice';$('#readiness').textContent='执行角色已修改，尚未保存。保存输入后重新检查。';
 });
 // 环境变化后重新生成角色选项，旧的继承提示也随之失效。保存时由服务端按新环境重新检查。
 $('#plan-environment').onchange=()=>{
  draft.environmentId=$('#plan-environment').value;
  document.querySelectorAll('[data-step-role]').forEach(field=>{field.innerHTML=stepRoleOptions(draft.steps[+field.dataset.stepRole].authRole);});
  $('#readiness').className='notice';$('#readiness').textContent='环境已切换，保存输入或执行时会按新环境重新检查。';
  document.querySelectorAll('.inherited-input > p').forEach(el=>{el.className='muted';el.textContent='环境已切换，保存时重新检查公共请求头；无需复制凭据。';});
 };
 document.querySelectorAll('[data-param]').forEach(field=>bindParameterField(field,draft.parameters[+field.dataset.param],draft,preparation));
 button('save-inputs',async()=>{await saveInputs();toast('执行输入已保存');});
 // 点击执行会先保存当前输入。只有预检通过、页面仍指向原计划且用户确认环境后，才创建后台任务。
 button('execute-plan',async()=>{const id=draft.id,projectId=workspace.projectId;const errors=await saveInputs();if(errors.length){$('#readiness')?.scrollIntoView({block:'center'});toast('尚未开始执行，请补齐上方列出的执行条件');return;}if(currentView!=='plans'||selectedPlan!==id||workspace.projectId!==projectId)throw Error('当前计划已切换，请在目标计划重新执行');const env=preparation.environments.find(e=>e.id===draft.environmentId);if(!confirm(`向 ${env?.baseUrl} 执行“${draft.name}”？\n可能创建、修改或删除测试数据。`))return;const execution=await request('executions','POST',{kind:'plan',targetId:id,projectId,revision:preparation.executionRevision});monitorExecution(execution.id);});
}

function assertionText(a){return `${a.kind==='httpStatus'?'HTTP状态':a.path||'响应内容'} ${a.operator} ${json(a.expected)}`;}
function readinessText(errors){return errors.length?'<b>执行前需处理</b><ul>'+errors.map(e=>`<li>${esc(e)}</li>`).join('')+'</ul>':'执行条件已就绪';}
// 展开步骤输入仅用于阅读。文件只显示名称，对敏感路径做显示遮盖，保留模板变量便于追踪步骤依赖。
function readOnlyInput(input){
 const rows=[];function walk(node,path){if(node&&typeof node==='object'&&!Array.isArray(node)&&!Object.hasOwn(node,'base64')){for(const [key,value]of Object.entries(node))walk(value,path?path+'.'+key:key);}else{const sensitive=/token|password|secret|authorization|cookie|base64/i.test(path);const display=node?.base64!==undefined?node.fileName:sensitive&&!(typeof node==='string'&&node.includes('{{'))?'••••••':typeof node==='string'?node:json(node);rows.push(`<tr><td>${esc(path)}</td><td><code>${esc(display)}</code></td></tr>`);}}walk(input,'');return rows.length?`<table><tbody>${rows.join('')}</tbody></table>`:'<p class="muted">无额外参数，使用执行环境的公共配置。</p>';
}

// 空输入清空参数，选项按下标取原始 JSON 值。非法输入不覆盖上一次有效草稿。
function parameterValue(raw,p,type){
 if(raw==='')return null;
 const value=p.choices?.length?p.choices[Number(raw)]:['boolean','number','integer','object','array'].includes(type)?JSON.parse(raw):raw;
 if(value===undefined||
    type==='integer'&&!Number.isInteger(value)||
    type==='number'&&!Number.isFinite(value)||
    type==='boolean'&&typeof value!=='boolean'||
    type==='array'&&!Array.isArray(value)||
    type==='object'&&(!value||Array.isArray(value)||typeof value!=='object'))throw Error();
 return value;
}
function bindParameterField(field,p,plan,limits,changed){
 const type=parameterType(p,plan);
 if(field.type==='file'){
  field.onchange=()=>guard(async()=>{if(await readFile(field,p,limits))changed?.();});
  return;
 }
 field.oninput=()=>{
  field.setCustomValidity('');
  try{p.value=parameterValue(field.value,p,type);}
  catch{field.setCustomValidity('请输入合法的 '+type+' 值');return;}
  changed?.();
 };
}
function checkPreparationFields(){
 if(pendingFiles)throw Error('文件仍在读取，请稍候');
 for(const field of document.querySelectorAll('[data-param]'))if(!field.reportValidity())throw Error('请修正执行参数');
}
function checkPreparationSize(payload,limits){
 if(new Blob([JSON.stringify(payload)]).size>(limits.maxPreparationBytes??100000000))throw Error('本次输入总量超过100MB，请按计划分次保存或减少文件大小');
}
// 在浏览器完成文件读取和 Base64 转换，真正提交发生在保存输入时。两个准备页面共用 pendingFiles 计数。
async function readFile(field,p,limits=preparation){
 const file=field.files[0];if(!file){p.value=null;field.setCustomValidity('');return true;}
 field.setCustomValidity('正在读取文件，请稍候');pendingFiles++;
 try{if(file.size>(limits?.maxFileBytes??50000000))throw Error(`单文件最多${(limits?.maxFileBytes??50000000)/1000000}MB，请重新选择`);const base64=await new Promise((resolve,reject)=>{const reader=new FileReader();reader.onload=()=>resolve(reader.result.split(',')[1]);reader.onerror=()=>reject(Error('文件读取失败'));reader.onabort=()=>reject(Error('文件读取取消'));reader.readAsDataURL(file);});
  // 读取期间用户可能换了文件或离开页面，只有当前控件仍选择该文件时才写入。
  if(!field.isConnected||field.files[0]!==file)return false;p.type='file';p.value={fileName:file.name,contentType:file.type||'application/octet-stream',base64};field.setCustomValidity('');field.nextElementSibling.textContent=file.name+` · 单文件最多${fileLimitMB(limits)}MB`;return true;
 }catch(e){if(field.isConnected&&field.files[0]===file)field.setCustomValidity(e.message);throw e;}finally{pendingFiles--;}
}
function fileLimitMB(limits=preparation){return (limits?.maxFileBytes??50000000)/1000000;}

// 单计划提交全部参数值和变化的角色，集中准备只提交修改过的参数。两者都需要带回读取时的版本号。
async function saveInputs(){
 checkPreparationFields();
 const baseline=preparation,id=draft.id,projectId=baseline.projectId;
 if(projectId!==workspace.projectId||selectedPlan!==id)throw Error('当前项目或计划已切换，请刷新后重试');
 draft.environmentId=$('#plan-environment').value;
 // 只提交发生变化的角色。空字符串表示恢复使用公共请求头，也需要提交。
 const saved=baseline.plan;const authRoles=Object.fromEntries(draft.steps.filter(step=>(step.authRole||'')!==(saved.steps.find(s=>s.id===step.id)?.authRole||'')).map(step=>[step.id,step.authRole||'']));
 const payload={projectId,revision:baseline.revision,environmentRevision:baseline.environmentRevision,environmentId:draft.environmentId,values:Object.fromEntries(draft.parameters.map(p=>[p.name,p.value])),authRoles};
 // 按序列化后的字节数检查整包上限，单个文件通过大小检查并不保证多个文件可以一起提交。
 checkPreparationSize(payload,baseline);
 // 提交期间禁止继续改同一份草稿，失败后保留原输入和版本。
 const fields=document.querySelectorAll('#plan-environment,[data-param],[data-step-role],#save-inputs,#execute-plan');
 fields.forEach(field=>field.disabled=true);
 try{
  const result=await request('plans/'+part(id)+'/preparation','PUT',payload);
  if(preparation!==baseline||currentView!=='plans'||selectedPlan!==id||projectId!==workspace.projectId)throw Error('当前项目或计划已切换，请刷新查看保存结果');
  drawPlan(result);
  return result.errors;
 }finally{
  fields.forEach(field=>{if(field.isConnected)field.disabled=false;});
 }
}

// 切换环境时保留原角色，即使新环境尚未配置。若直接回退到首个选项，会把原定的执行身份改成默认认证。
function stepRoleOptions(current=''){
 current=current||'';
 const roles=preparation.environments.find(e=>e.id===draft.environmentId)?.roleCredentials||[];
 const options=[{value:'',name:'默认认证（公共token或步骤原配置）'},{value:'anonymous',name:'未登录（不发送认证）'},...roles.map(c=>({value:c.role,name:c.role+(c.hasToken?'':'（token待补）')}))];
 if(!options.some(o=>o.value.toLowerCase()===current.toLowerCase()))options.push({value:current,name:current+'（当前环境未配置）'});
 return options.map(o=>`<option value="${esc(o.value)}" ${o.value.toLowerCase()===current.toLowerCase()?'selected':''}>${esc(o.name)}</option>`).join('');
}
function stepRoleField(step,i){return `<label class="step-role-field">执行角色<select data-step-role="${i}" aria-label="第${i+1}步执行角色">${stepRoleOptions(step.authRole||'')}</select><small class="muted">可手动更正AI选择的角色，保存后按所选环境的角色token执行。</small></label>`;}
function authRoleBadge(role){return role?` <span class="badge auth-role">${role.toLowerCase()==='anonymous'?'未登录':`角色：${esc(role)}`}</span>`:'';}
