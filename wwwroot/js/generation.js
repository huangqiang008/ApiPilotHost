'use strict';
// 整理交给智能体的生成任务，展示生成依据和待补项。
function generationModeText(mode){return mode==='testCases'?'已有用例自动化':'开发自测';}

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
 return `<details id="plan-design" class="card plan-design"><summary>测试场景与依据 <span class="badge">${generationModeText(generation?.mode)}</span><span class="muted collapse-hint">（点击展开）</span></summary>${[['场景',d.scenario],['前置条件',d.preconditions],['关键业务操作',d.operations],['预期结果',d.expectedResult]].map(([name,text])=>`<h4>${name}</h4><p class="desc">${esc(text)}</p>`).join('')}<p class="${d.basis==='implementation'?'notice':'muted'}">预期依据：${esc(({requirement:'需求规则',design:'设计约束',testCase:'已有测试用例',contract:'明确接口契约',implementation:'当前实现，仅证明流程/契约/一致性，不证明业务规则正确'})[d.basis]||d.basis)}</p>${d.pendingConfirmations.length?`<div class="notice">以下业务规则待确认，暂不能执行：<ul>${d.pendingConfirmations.map(x=>`<li>${esc(x)}</li>`).join('')}</ul></div>`:''}${generation?'<button id="view-generation">查看生成来源及未覆盖项</button>':''}<p class="muted">需调整场景或预期时，将修改要求交给智能体维护此计划。</p></details>`;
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
