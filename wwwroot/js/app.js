'use strict';
// index.html 最后加载本文件。各页面通过普通 defer 脚本共享以下状态，初始化时统一绑定导航。
let workspace, projects=[], mcpConfig, currentView='overview', selectedApi, selectedPlan, selectedRun, selectedGeneration, preparation, draft, toastTimer, monitorTimer, monitoredExecution, batchPreparation;
// 异步渲染开始时记录版本，返回时再核对版本和项目，避免较慢的旧请求覆盖新页面。
let renderVersion=0, pendingFiles=0, cleanupKind=null;
// 展开状态按项目和组名组合存储。搜索时临时展开命中的组，清除搜索后恢复用户之前的选择。
const planCategoryOpen=new Map();
const apiGroupOpen=new Map();
const runCategoryOpen=new Map(),runFilters=new Map();

// 刷新全局数据和侧栏，不重绘主区。需要保留草稿或检查当前视图的异步操作应在调用后自行决定是否重绘。
async function load(){
 [workspace,projects,mcpConfig]=await Promise.all([request('workspace'),request('projects'),request('mcp/config')]);
 $('#project-picker').innerHTML=projects.map(p=>`<option value="${esc(p.id)}" ${p.id===workspace.projectId?'selected':''}>${esc(p.name)}</option>`).join('');
 $('#mcp-status').textContent=mcpConfig.enabled?'● MCP 已启用':'● MCP 未启用';renderSidebar();
 if(mcpConfig.canManage===false&&!$('#logout-access')){$('header').insertAdjacentHTML('beforeend','<button id="logout-access">退出登录</button>');button('logout-access',async()=>{await fetch('/access/logout',{method:'POST'});location.assign('/login.html');});}
}
async function refresh(){renderVersion++;cleanupKind=null;selectedApi=selectedPlan=selectedRun=selectedGeneration=draft=preparation=batchPreparation=null;await load();await renderMain();}
// 切换菜单会丢弃当前编辑状态并使旧请求失效。后台任务的生命周期独立于菜单和进度面板。
function switchView(view){cleanupKind=null;currentView=view;renderVersion++;draft=preparation=batchPreparation=null;$('#search').value='';document.querySelectorAll('nav [data-view]').forEach(b=>b.classList.toggle('active',b.dataset.view===view));renderSidebar();guard(renderMain);}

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
 if(currentView==='apis') renderApiSidebar(q);
 else if(currentView==='plans') renderPlanSidebar(q);
 else if(currentView==='runs') renderRunSidebar(q);
 else $('#sidebar').innerHTML='';
}

async function renderMain(){return ({overview:renderOverview,apis:renderApi,plans:renderPlan,runs:renderRun,mcp:renderMcp,settings:renderSettings}[currentView])();}
function bindOpenLinks(){document.querySelectorAll('[data-open-run]').forEach(b=>b.onclick=()=>guard(()=>openRun(b.dataset.openRun),b));document.querySelectorAll('[data-open-plan]').forEach(b=>b.onclick=()=>{selectedPlan=b.dataset.openPlan;switchView('plans');});}

document.addEventListener('DOMContentLoaded',()=>{
 document.querySelectorAll('nav [data-view]').forEach(b=>{b.disabled=true;b.onclick=()=>switchView(b.dataset.view);});
 $('#project-picker').onchange=()=>guard(async()=>{monitoredExecution=null;clearTimeout(monitorTimer);$('#execution-progress')?.remove();await request('projects/'+part($('#project-picker').value)+'/activate','PUT');await refresh();});
 $('#search').oninput=()=>{renderSidebar();if(cleanupKind)renderCleanup(cleanupKind);else if(currentView==='runs')renderRun();};button('refresh',refresh);
 guard(async()=>{await load();document.querySelectorAll('nav [data-view]').forEach(b=>b.disabled=false);await renderMain();});
});
