'use strict';
// 接口目录按控制器分组，搜索和详情共用当前工作区。
function apiControllerGroup(api){
 const group=api.group?.trim()||'未分组';
 // 旧扫描器以目录覆盖控制器名；标准路由可直接恢复显示，自定义路由需重新扫描元数据。
 if(/(^|[\\/])controllers$/i.test(group)||group==='根目录')return api.path.match(/^\/api\/(?:v\d+(?:\.\d+)?\/)?([^/{}]+)(?:\/|$)/i)?.[1]||group;
 return group;
}
function filteredApis(){const q=$('#search').value.toLowerCase();return workspace.apis.filter(a=>(a.name+a.path+a.description+apiControllerGroup(a)).toLowerCase().includes(q));}

function renderApiSidebar(q){
 $('#plan-actions').innerHTML='<button id="cleanup-apis">清理接口</button>';
 button('cleanup-apis',()=>renderCleanup('apis'));
 const groups=new Map();for(const a of filteredApis()){const name=apiControllerGroup(a);if(!groups.has(name))groups.set(name,[]);groups.get(name).push(a);}
 $('#sidebar').innerHTML=[...groups].map(([name,apis])=>{const key=JSON.stringify([workspace.projectId,name]);return `<details class="api-controller-group" data-group-key="${esc(key)}" ${q||apiGroupOpen.get(key)===true?'open':''}><summary>${esc(name)} (${apis.length})</summary>${apis.map(a=>`<button class="api-item ${a.id===selectedApi?'selected':''}" data-api="${esc(a.id)}" title="${esc(a.name)}"><span class="method ${esc(a.method.toLowerCase())}">${esc(a.method)}</span>${esc(a.name)}</button>`).join('')}</details>`;}).join('')||`<p class="muted">${q?'没有匹配的接口。':'让智能体通过MCP扫描接口。'}</p>`;
 document.querySelectorAll('.api-controller-group').forEach(group=>group.querySelector('summary').onclick=()=>{if(!q)apiGroupOpen.set(group.dataset.groupKey,!group.open);});
 document.querySelectorAll('[data-api]').forEach(b=>b.onclick=()=>{cleanupKind=null;selectedApi=b.dataset.api;renderSidebar();renderApi();});
}

function renderApi(){
 if(cleanupKind==='apis'){renderCleanup('apis');return;}
 const api=workspace.apis.find(a=>a.id===selectedApi)||workspace.apis[0];if(!api){$('#main').innerHTML='<h1>APIs</h1><p class="empty">让智能体通过MCP扫描项目并补充说明，接口会显示在这里。</p>';return;}
 selectedApi=api.id;
 $('#main').innerHTML=`<div class="section-head"><h1>${esc(api.name)}</h1><button id="delete-api" class="danger">删除接口</button></div><div class="route"><span class="method">${esc(api.method)}</span><code>${esc(api.path)}</code></div><h3>接口说明</h3><p class="desc">${esc(api.description||'暂无说明，可让智能体根据源码补充。')}</p><h3>请求参数</h3>${parameterTree(api.parameters)}<h3>请求体</h3>${api.requestSchema?schemaTree(api.requestSchema):'<p class="muted">无请求体定义。</p>'}<h3>响应结构</h3>${responseTree(api.responses)}${api.notes?`<h3>业务说明</h3><p class="desc">${esc(api.notes)}</p>`:''}`;
 button('delete-api',()=>deleteWorkspaceItems('apis',[api.id]));
}
