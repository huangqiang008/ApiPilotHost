'use strict';

// 与单计划共用参数控件、文件读取及服务端校验，只提交用户明确修改的字段。
let inputPreparation;
function inputPreparationActive(state){return inputPreparation===state&&state.version===renderVersion&&currentView==='plans'&&workspace.projectId===state.projectId;}
async function renderInputPreparation(){
 const version=++renderVersion,projectId=workspace.projectId;
 $('#main').innerHTML='<h1>集中准备执行输入</h1><p class="muted">正在读取计划及执行条件…</p>';
 const result=await request('preparations');
 if(version!==renderVersion||currentView!=='plans'||projectId!==workspace.projectId)return;
 if(result.projectId!==projectId)throw Error('当前项目已切换，请重新读取');
 draft=preparation=batchPreparation=selectedGeneration=null;
 inputPreparation={...result,version,category:'',onlyBlocked:false,items:result.items.map(item=>({...item,dirty:new Set(),environmentChanged:false}))};
 drawInputPreparation(inputPreparation);
}
function inputPlan(item){return workspace.plans.find(p=>p.id===item.planId);}
function inputType(item,p){return parameterType(p,inputPlan(item));}
function inputEnvironmentOptions(state,id){return state.environments.map(e=>`<option value="${esc(e.id)}" ${e.id===id?'selected':''}>${esc(e.name+' · '+e.baseUrl)}</option>`).join('');}
function checkPreparationFields(){
 if(pendingFiles)throw Error('文件仍在读取，请稍候');
 for(const field of document.querySelectorAll('#input-preparation [data-param]'))if(!field.reportValidity())throw Error('请修正执行参数');
}
function inputDirty(item){return item.dirty.size>0||item.environmentChanged;}
function inputPreparationStatus(item){return inputDirty(item)?'待保存并检查':item.errors.length?'未就绪':'已就绪';}
function inputPreparationMetrics(state){
 const dirty=state.items.filter(inputDirty).length,ready=state.items.filter(i=>!inputDirty(i)&&!i.errors.length).length;
 $('#input-preparation-metrics').textContent=`共 ${state.items.length} 条 · 已就绪 ${ready} · 未就绪 ${state.items.length-ready-dirty} · 待保存 ${dirty}`;
 $('#save-all-preparations').disabled=dirty===0;
 $('#input-dirty-count').textContent=dirty?`${dirty} 条计划有未保存的输入（每次最多保存50条）`:'';
 $('#input-dirty-count').hidden=dirty===0;
}
function markInputDirty(state,item,index){
 item.dirty.add(item.parameters[index].name);inputPreparationMetrics(state);
 const card=document.querySelector(`[data-input-plan-index="${state.items.indexOf(item)}"]`);
 card.querySelector('[data-input-status]').textContent='待保存并检查';card.querySelector('[data-input-status]').className='notice';
 card.querySelector('[data-save-one]').disabled=false;
}
function drawInputPreparation(state){
 if(!inputPreparationActive(state))return;
 const categories=[...new Set(state.items.map(i=>i.category||'未分类'))];
 const visible=state.items.map((item,index)=>({item,index})).filter(({item})=>(!state.category||(item.category||'未分类')===state.category)&&(!state.onlyBlocked||item.errors.length||inputDirty(item)));
 $('#main').innerHTML=`<div id="input-preparation"><h1>集中准备执行输入</h1><p class="desc">在这里补参数、选择文件、调整各计划的执行环境。只保存输入，不发送业务请求。公共认证继续使用环境配置；业务规则待确认需交给智能体处理。</p><p id="input-preparation-metrics" role="status"></p><div class="input-preparation-toolbar"><label>分类<select id="input-category"><option value="">全部分类</option>${categories.map(c=>`<option value="${esc(c)}" ${state.category===c?'selected':''}>${esc(c)}</option>`).join('')}</select></label><label><input id="input-only-blocked" type="checkbox" ${state.onlyBlocked?'checked':''}>只看未就绪 / 待保存</label><button id="reload-preparations">重新读取</button><button id="save-all-preparations" class="primary">保存全部修改并检查</button><button id="inputs-to-batch">去批量执行</button></div><p id="input-dirty-count" class="notice" hidden></p><p class="muted">复用输入时需要明确勾选目标计划及参数；不会按同名参数自动填充。已有文件仅显示文件名，未修改时保留原内容；复用已有文件前请重新选择文件。</p>${visible.map(({item,index})=>`<details class="card input-preparation-card" data-input-plan-index="${index}" ${item.errors.length||inputDirty(item)?'open':''}><summary><b>${esc(item.name)}</b> <span class="badge">${esc(item.category||'未分类')}</span> <span data-input-status class="${item.errors.length||inputDirty(item)?'notice':'pass'}">${inputPreparationStatus(item)}</span></summary>${item.errors.length?`<div class="notice"><b>上次检查的待处理项</b><ul>${item.errors.map(e=>`<li>${esc(e)}</li>`).join('')}</ul></div>`:''}${item.pendingConfirmations.length?`<p class="notice">业务规则待确认，填写参数不能解除：${item.pendingConfirmations.map(esc).join('；')}</p>`:''}<fieldset ${item.unsupported.length?'disabled':''}><label>执行环境<select data-input-environment>${inputEnvironmentOptions(state,item.environmentId)}</select></label>${item.parameters.map((p,pi)=>`<div class="input-preparation-parameter" data-input-parameter="${pi}">${parameterField(p,pi,inputPlan(item),item)}<button data-reuse-input="${pi}">复用此输入到指定计划…</button></div>`).join('')||'<p class="muted">没有待填写参数。</p>'}<div class="actions"><button data-save-one ${inputDirty(item)?'':'disabled'}>保存此计划并检查</button></div></fieldset><button data-input-detail="${index}">查看计划步骤</button></details>`).join('')||'<p class="muted">没有符合条件的计划。</p>'}${inputPreparationGaps()}</div>`;
 inputPreparationMetrics(state);
 // 同一份草稿内筛选保留修改，重新绘制前先检查输入，避免丢失非法文本。
 $('#input-category').onchange=()=>guard(()=>{checkPreparationFields();state.category=$('#input-category').value;drawInputPreparation(state);});
 $('#input-only-blocked').onchange=()=>guard(()=>{checkPreparationFields();state.onlyBlocked=$('#input-only-blocked').checked;drawInputPreparation(state);});
 button('reload-preparations',async()=>{if(!state.items.some(inputDirty)||confirm('重新读取会放弃未保存输入，是否继续？'))await renderInputPreparation();});
 button('save-all-preparations',()=>saveInputPreparation(state,state.items.filter(inputDirty)));
 button('inputs-to-batch',async()=>{if(state.items.some(inputDirty))throw Error('请先保存修改，再去批量执行');await renderBatchPreparation();});
 document.querySelectorAll('[data-input-detail]').forEach(b=>b.onclick=()=>guard(async()=>{
  if(state.items.some(inputDirty)&&!confirm('查看详情会离开集中准备页并放弃未保存输入，是否继续？'))return;
  selectedGeneration=null;selectedPlan=state.items[+b.dataset.inputDetail].planId;await load();await renderPlan();
 }));
 document.querySelectorAll('[data-input-plan-index]').forEach(card=>{
  const item=state.items[+card.dataset.inputPlanIndex];
  if(item.environmentChanged)card.querySelectorAll('.inherited-input>p').forEach(el=>{el.className='muted';el.textContent='环境已切换，保存时重新检查公共认证，不需要复制凭据。';});
  card.querySelector('[data-input-environment]').onchange=e=>{
   item.environmentId=e.target.value;item.environmentChanged=true;
   card.querySelectorAll('.inherited-input>p').forEach(el=>{el.className='muted';el.textContent='环境已切换，保存时重新检查公共认证，不需要复制凭据。';});
   card.querySelector('[data-input-status]').textContent='待保存并检查';inputPreparationMetrics(state);card.querySelector('[data-save-one]').disabled=false;
  };
  card.querySelectorAll('[data-param]').forEach(field=>{
   const index=+field.dataset.param,p=item.parameters[index],type=inputType(item,p);
   if(type==='file'){
    field.onchange=()=>guard(async()=>{await readFile(field,p,state);if(inputPreparationActive(state)&&field.isConnected&&field.validity.valid)markInputDirty(state,item,index);});return;
   }
   field.oninput=()=>{
    field.setCustomValidity('');
    try{
     const value=field.value===''?null:p.choices?.length?p.choices[+field.value]:['boolean','number','integer','object','array'].includes(type)?JSON.parse(field.value):field.value;
     if(value!==null&&(type==='integer'&&!Number.isInteger(value)||type==='number'&&(typeof value!=='number'||!Number.isFinite(value))||type==='array'&&!Array.isArray(value)||type==='object'&&(Array.isArray(value)||typeof value!=='object')))throw Error();
     p.value=value;markInputDirty(state,item,index);
    }catch{field.setCustomValidity('请输入合法的 '+type+' 值');}
   };
  });
  card.querySelector('[data-save-one]').onclick=e=>guard(()=>saveInputPreparation(state,[item]),e.currentTarget);
  card.querySelectorAll('[data-reuse-input]').forEach(b=>b.onclick=()=>guard(()=>showInputReuse(state,item,+b.dataset.reuseInput)));
 });
}
function inputPreparationGaps(){
 const records=(workspace.generations||[]).filter(g=>g.gaps.length);
 return records.length?`<details class="card"><summary>无法自动覆盖的场景（生成记录）</summary>${records.map(g=>`<h3>${esc(g.goal)}</h3>${g.gaps.map(x=>`<p class="desc"><b>${esc(x.scenario)}</b>：${esc(x.reason)}\n影响：${esc(x.impact)}</p>`).join('')}`).join('')}<p class="muted">这些是生成时记录的缺口，不计为已通过；补充条件后请让智能体复核并生成完整计划。</p></details>`:'';
}
async function saveInputPreparation(state,items){
 if(!inputPreparationActive(state))throw Error('页面或项目已切换，请重新读取');checkPreparationFields();
 if(!items.length)throw Error('没有修改需要保存');if(items.length>50)throw Error('每次最多保存50条计划，请按计划分别保存');
 const payload={projectId:state.projectId,environmentRevision:state.environmentRevision,items:items.map(item=>({planId:item.planId,revision:item.revision,environmentId:item.environmentId,values:Object.fromEntries(item.parameters.filter(p=>item.dirty.has(p.name)).map(p=>[p.name,p.value]))}))};
 if(new Blob([JSON.stringify(payload)]).size>state.maxPreparationBytes)throw Error('本次输入总量超过100MB，请按计划分次保存或减少文件大小');
 // 保存期间禁用草稿，避免新输入被返回的快照覆盖。
 document.querySelectorAll('#input-preparation input,#input-preparation select,#input-preparation textarea,#input-preparation button').forEach(el=>el.disabled=true);
 try{
  const result=await request('preparations','PUT',payload);
  if(!inputPreparationActive(state))return;
  const savedIds=new Set(items.map(i=>i.planId));
  for(const item of state.items)if(savedIds.has(item.planId)){
   const cached=inputPlan(item),patch=payload.items.find(i=>i.planId===item.planId);
   if(cached){cached.environmentId=item.environmentId;for(const p of cached.parameters)if(Object.hasOwn(patch.values,p.name))p.value=structuredClone(patch.values[p.name]);}
   const fresh=result.items.find(i=>i.planId===item.planId);Object.assign(item,fresh,{dirty:new Set(),environmentChanged:false});
   if(cached)cached.updatedAt=fresh.updatedAt;
  }
  drawInputPreparation(state);toast(`已保存 ${items.length} 条计划并重新检查，尚未执行测试`);
 }catch(e){
  if(inputPreparationActive(state)){drawInputPreparation(state);toast('未保存任何修改：'+e.message);}else throw e;
 }
}
function showInputReuse(state,source,parameterIndex){
 checkPreparationFields();if(!inputPreparationActive(state))return;
 const p=source.parameters[parameterIndex],type=inputType(source,p);
 if(p.value==null)throw Error('请先填写要复用的输入');
 if(type==='file'&&typeof p.value.base64!=='string')throw Error('复用已有文件前，请重新选择该文件');
 const candidates=[];
 state.items.forEach((item,index)=>{
  if(item===source||item.unsupported.length)return;
  const parameters=item.parameters.map((target,pi)=>({target,pi})).filter(({target})=>!item.inheritedHeaders[target.name]&&inputType(item,target)===type&&(!target.choices?.length||target.choices.some(v=>json(v)===json(p.value))));
  if(parameters.length)candidates.push({item,index,parameters});
 });
 if(!candidates.length)throw Error('没有类型和可选值兼容的目标参数');
 const dialog=document.createElement('dialog');dialog.id='reuse-input-dialog';
 dialog.innerHTML=`<h2>复用 ${esc(source.name)} / ${esc(p.name)}</h2><p>请勾选目标计划，并确认接收参数。不会自动选择同名参数；应用将覆盖所选参数的当前值。</p><div class="reuse-targets">${candidates.map(({item,index,parameters})=>`<div class="reuse-target"><label><input type="checkbox" data-reuse-target="${index}">${esc(item.name)}</label><label>接收参数<select data-reuse-parameter="${index}" aria-label="${esc(item.name)}的接收参数"><option value="">请选择参数</option>${parameters.map(({target,pi})=>`<option value="${pi}">${esc(target.name)} — ${esc(target.description)}</option>`).join('')}</select></label></div>`).join('')}</div><p id="reuse-input-error" class="fail" role="status"></p><div class="actions"><button id="cancel-input-reuse">取消</button><button id="apply-input-reuse" class="primary">应用到明确选择的参数</button></div>`;
 document.body.append(dialog);dialog.showModal();dialog.onclose=()=>dialog.remove();
 $('#cancel-input-reuse').onclick=()=>dialog.close();
 $('#apply-input-reuse').onclick=()=>{
  if(!inputPreparationActive(state)){dialog.close();return;}
  const selected=[...dialog.querySelectorAll('[data-reuse-target]:checked')];
  if(!selected.length){$('#reuse-input-error').textContent='请明确选择目标计划和接收参数';return;}
  const targets=selected.map(box=>({index:+box.dataset.reuseTarget,parameter:dialog.querySelector(`[data-reuse-parameter="${box.dataset.reuseTarget}"]`).value}));
  if(targets.some(t=>t.parameter==='')){$('#reuse-input-error').textContent='请为每个所选计划明确选择接收参数';return;}
  for(const target of targets){const item=state.items[target.index],param=item.parameters[+target.parameter];param.value=structuredClone(p.value);item.dirty.add(param.name);}
  dialog.close();drawInputPreparation(state);toast(`已填入 ${targets.length} 个指定参数，请保存并检查`);
 };
}
