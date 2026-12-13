// Isolated run grouping/filter checks; no network or user data.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const fixedNow=new Date(2026,11,10,12),elements=new Map();
class Clock extends Date{constructor(...args){super(...(args.length?args:[fixedNow.getTime()]));}static now(){return fixedNow.getTime();}}
const element=selector=>{if(!elements.has(selector))elements.set(selector,{value:'',innerHTML:'',classList:{toggle(){}},insertAdjacentHTML(where,text){this.innerHTML=where==='afterbegin'?text+this.innerHTML:this.innerHTML+text;}});return elements.get(selector);};
const context=vm.createContext({Date:Clock,document:{querySelector:element,querySelectorAll:()=>[]}});
const source=fs.readFileSync(path.join(__dirname,'../wwwroot/app.js'),'utf8');vm.runInContext(source.slice(0,source.lastIndexOf("\ndocument.querySelectorAll('nav [data-view]')")),context);
const date=days=>{const d=new Date(fixedNow);d.setDate(d.getDate()-days);d.setHours(0,0,0,0);return d.toISOString();};
const run=(id,days,status,extra={})=>({id,planId:'plan',planName:id,startedAt:date(days),elapsedMs:1250,status,passed:status==='passed',steps:[],...extra});
context.fixture={projectId:'one',apis:[],plans:[{id:'plan',category:'当前分类'}],runs:[
 run('旧分类成功',0,'passed',{planCategory:'执行时分类 <A>',environmentId:'env',environmentName:'执行时环境'}),
 run('原始旧记录',0,'completed',{passed:true}),
 run('取消',0,'cancelled',{passed:true,planCategory:'执行时分类 <A>'}),
 run('无关联计划',1,'failed',{planId:'deleted'}),
 run('已删除但有快照',2,'failed',{planId:'deleted',planCategory:'执行时分类 <A>'}),
 run('空分类快照',3,'passed',{planCategory:''}),
 run('七天起点',6,'failed',{planCategory:'边界'}),run('七天之外',7,'failed',{planCategory:'边界'}),
 run('三十天起点',29,'failed',{planCategory:'边界'}),run('三十天之外',30,'failed',{planCategory:'边界'}),
 run('未来',-1,'passed',{planCategory:'边界'})
]};
vm.runInContext("workspace=fixture;currentView='runs';renderSidebar()",context);
const html=()=>element('#sidebar').innerHTML;
assert.ok(!html().includes(' open>'));assert.ok(html().includes('执行时分类 &lt;A&gt;'));assert.ok(html().includes('历史未分类'));assert.ok(html().includes('<span>未分类</span>'));
assert.ok(html().indexOf('<span>边界</span>')<html().indexOf('执行时分类 &lt;A&gt;'));
assert.ok(html().includes('3 次 · 1 失败'));assert.ok(html().includes('已取消'));assert.equal(element('#group-controls').hidden,false);assert.equal(element('#run-filters').hidden,false);
const ids=()=>JSON.parse(vm.runInContext('JSON.stringify(filteredRuns().map(r=>r.id))',context));
const filter=(status='all',time='all')=>vm.runInContext(`runFilters.set('one',{status:'${status}',time:'${time}'});renderSidebar()`,context);
filter('cancelled');assert.deepEqual(ids(),['取消']);assert.ok(element('#counts').textContent.endsWith('0 次失败'));
filter('passed','1');assert.deepEqual(ids(),['旧分类成功','原始旧记录']);
filter('failed','7');assert.deepEqual(ids(),['无关联计划','已删除但有快照','七天起点']);
filter('failed','30');assert.deepEqual(ids(),['无关联计划','已删除但有快照','七天起点','七天之外','三十天起点']);
filter('all','1');assert.equal(ids().length,3);assert.ok(!ids().includes('未来'));
filter();element('#search').value='执行时分类';vm.runInContext('renderSidebar()',context);assert.equal(ids().length,3);assert.ok(html().includes(' open>'));
element('#search').value='';vm.runInContext('renderSidebar()',context);assert.ok(!html().includes(' open>'));
vm.runInContext('setSidebarGroupsOpen(true);renderSidebar()',context);assert.equal((html().match(/ open>/g)||[]).length,5);
vm.runInContext('setSidebarGroupsOpen(false);renderSidebar()',context);assert.ok(!html().includes(' open>'));
element('#search').value='没有这个记录';vm.runInContext('renderSidebar();renderRun()',context);assert.ok(element('#main').innerHTML.includes('没有符合搜索或筛选条件'));assert.equal(vm.runInContext('selectedRun',context),undefined);
element('#search').value='';filter();
vm.runInContext("workspace.plans[0].category='另一个分类';renderSidebar()",context);assert.ok(html().includes('执行时分类 &lt;A&gt;'));assert.equal(vm.runInContext("runEnvironment(workspace.runs[1])",context),'历史环境未记录');
vm.runInContext("workspace.projectId='two';renderSidebar()",context);assert.equal(ids().length,11);assert.ok(!html().includes(' open>'));
console.log('PASS: run snapshots/legacy/deleted plans, grouping/counts, cancelled status, time boundaries, combined search/filters, collapse, empty state and project isolation.');
