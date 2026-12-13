// Isolated rendering check: no server or business requests.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const elements=new Map(),groups=[];
const element=selector=>{if(!elements.has(selector))elements.set(selector,{value:'',textContent:'',innerHTML:'',insertAdjacentHTML(where,html){this.innerHTML=where==='afterbegin'?html+this.innerHTML:this.innerHTML+html;}});return elements.get(selector);};
const context=vm.createContext({document:{querySelector:element,querySelectorAll:selector=>selector==='.plan-category-group'?groups:[]}});
element('.shell').classList={toggle(name,value){this[name]=value;}};
const source=fs.readFileSync(path.join(__dirname,'../wwwroot/app.js'),'utf8');
vm.runInContext(source.slice(0,source.lastIndexOf("\ndocument.querySelectorAll('nav [data-view]')")),context);
vm.runInContext(fs.readFileSync(path.join(__dirname,'../wwwroot/preparation.js'),'utf8'),context);
vm.runInContext(`workspace={projectId:'one',apis:[],generations:[],plans:[
 {id:'a',name:'创建成功',category:'核心业务',description:'正常链路',steps:[{}]},
 {id:'b',name:'查询成功',category:'核心业务',description:'结果核对',steps:[{},{}]},
 {id:'c',name:'拒绝重复删除',category:'保护 <规则>',description:'状态校验',steps:[{}]},
 {id:'d',name:'旧计划',category:'',description:'',steps:[]}
]};currentView='plans';renderSidebar();`,context);
const html=()=>element('#sidebar').innerHTML;
assert.equal((html().match(/class="plan-category-group"/g)||[]).length,3);
assert.ok(html().includes('<span>核心业务</span><small>2 条</small>'));
assert.ok(html().includes('保护 &lt;规则&gt;'));assert.ok(html().includes('<span>未分类</span>'));
assert.ok(html().includes('<small>2 步</small>'));assert.ok(!html().includes('<small>核心业务'));
assert.ok(!html().includes(' open>'));assert.equal(element('#group-controls').hidden,false);
vm.runInContext('setSidebarGroupsOpen(true);renderSidebar()',context);assert.equal((html().match(/ open>/g)||[]).length,3);
vm.runInContext('setSidebarGroupsOpen(false);renderSidebar()',context);assert.ok(!html().includes(' open>'));
vm.runInContext(`planCategoryOpen.set(JSON.stringify(['one','核心业务']),false);renderSidebar();`,context);
assert.ok(!html().split('</summary>')[0].includes(' open'));
element('#search').value='核心业务';vm.runInContext('renderSidebar()',context);
assert.equal((html().match(/data-plan=/g)||[]).length,2);assert.ok(html().split('</summary>')[0].includes(' open'));
element('#search').value='';vm.runInContext('renderSidebar()',context);assert.ok(!html().split('</summary>')[0].includes(' open'));
element('#search').value='结果核对';vm.runInContext('renderSidebar()',context);assert.ok(html().includes('查询成功'));assert.ok(!html().includes('创建成功'));
element('#search').value='不存在';vm.runInContext('renderSidebar()',context);assert.ok(html().includes('没有匹配的计划'));
element('#search').value='';vm.runInContext(`workspace.projectId='two';renderSidebar();`,context);assert.ok(!html().includes(' open>'));
console.log('Plan sidebar checks passed: grouping, counts, escaping, fallback, search and project-scoped collapse.');
vm.runInContext(`workspace.apis=[
 {id:'log',name:'日志统计',method:'GET',path:'/api/AccessLog/Stats',group:'Controllers',description:''},
 {id:'product',name:'查询产品',method:'GET',path:'/api/Product/Get',group:'Controllers',description:''},
 {id:'create',name:'创建产品',method:'POST',path:'/api/Product/Add',group:'Controllers',description:''},
 {id:'custom',name:'自定义路由',method:'GET',path:'/public/catalog',group:'Catalog',description:''},
 {id:'versioned',name:'版本化路由',method:'GET',path:'/api/v1/Product/List',group:'Controllers',description:''},
 {id:'unknown',name:'未知归属',method:'GET',path:'/health',group:'Controllers',description:''},
 {id:'escaped',name:'转义',method:'GET',path:'/other',group:'控制器 <A>',description:''}
];currentView='apis';renderSidebar();`,context);
assert.equal((html().match(/class="api-controller-group"/g)||[]).length,5);
assert.ok(html().includes('<summary>Product (3)</summary>'));assert.ok(html().includes('<summary>AccessLog (1)</summary>'));
assert.ok(html().includes('<summary>Catalog (1)</summary>'));assert.ok(html().includes('<summary>Controllers (1)</summary>'));
assert.ok(html().includes('控制器 &lt;A&gt;'));
assert.ok(!html().includes(' open>'));
vm.runInContext('setSidebarGroupsOpen(true);renderSidebar()',context);assert.equal((html().match(/ open>/g)||[]).length,5);
vm.runInContext('setSidebarGroupsOpen(false);renderSidebar()',context);assert.ok(!html().includes(' open>'));
element('#search').value='Catalog';vm.runInContext('renderSidebar()',context);assert.equal((html().match(/data-api=/g)||[]).length,1);
element('#search').value='';vm.runInContext(`apiGroupOpen.set(JSON.stringify(['two','Product']),false);renderSidebar();`,context);
assert.ok(/data-group-key="[^>]+Product[^>]+" ><summary>Product/.test(html()));
element('#search').value='Product';vm.runInContext('renderSidebar()',context);assert.equal((html().match(/data-api=/g)||[]).length,3);assert.ok(html().split('</summary>')[0].includes(' open'));
element('#search').value='';vm.runInContext('renderSidebar()',context);assert.ok(/data-group-key="[^>]+Product[^>]+" ><summary>Product/.test(html()));
vm.runInContext(`currentView='plans';renderSidebar()`,context);assert.ok(!html().includes(' open>'));
vm.runInContext(`currentView='settings';renderSidebar()`,context);assert.equal(element('#group-controls').hidden,true);
for(const view of ['overview','mcp','settings']){vm.runInContext(`currentView='${view}';renderSidebar()`,context);assert.equal(element('aside').hidden,true);assert.equal(element('.shell').classList['no-sidebar'],true);}
for(const view of ['apis','plans','runs']){vm.runInContext(`currentView='${view}';workspace.runs=[];renderSidebar()`,context);assert.equal(element('aside').hidden,false);assert.equal(element('.shell').classList['no-sidebar'],false);}
console.log('API sidebar checks passed: legacy controller routes, metadata groups, custom/versioned routes, escaping, search and collapse.');
