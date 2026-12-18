// Isolated hosts and real local/LAN interfaces; no business requests or firewall changes.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os'),net=require('node:net');
const {spawn,spawnSync}=require('node:child_process');
const root=path.resolve(__dirname,'..'),out=path.join(root,'test-output'),dll=process.env.TESTPILOT_HOST_DLL||path.join(out,'lan-build/TestPilot.Api.dll');
fs.mkdirSync(out,{recursive:true});const state=fs.mkdtempSync(path.join(out,'lan-state-'));
const privateV4=address=>/^10\.|^192\.168\.|^172\.(1[6-9]|2\d|3[01])\./.test(address);
const lan=Object.values(os.networkInterfaces()).flat().find(n=>n.family==='IPv4'&&!n.internal&&privateV4(n.address))?.address;
let host,browser,log='',port,local,remote;
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function freePort(){const server=net.createServer();await new Promise(r=>server.listen(0,'0.0.0.0',r));const p=server.address().port;await new Promise(r=>server.close(r));return p;}
async function stop(){if(host){const current=host;host=null;const ended=new Promise(r=>current.once('exit',r));current.kill();await ended;}}
async function start(address,password){
 port??=await freePort();local='http://127.0.0.1:'+port;remote='http://'+lan+':'+port;
 const env={...process.env,Database__Provider:'Sqlite',Database__ConnectionString:'Pooling=False',Database__AutoCreateTables:'true',TESTPILOT_DATA_DIR:state};delete env.TESTPILOT_ACCESS_PASSWORD;delete env.APIVERIFY_ACCESS_PASSWORD;if(password)env.TESTPILOT_ACCESS_PASSWORD=password;
 host=spawn('dotnet',[dll,'--contentRoot',path.join(root,'TestPilot.Api'),'--Port',String(port),'--ListenAddress',address],{cwd:root,env,stdio:['ignore','pipe','pipe']});
 host.stdout.on('data',d=>log+=d);host.stderr.on('data',d=>log+=d);
 for(let i=0;i<100;i++){try{if((await fetch(local+'/access/session',{redirect:'manual'})).ok)return;}catch{}if(host.exitCode!==null)throw Error('isolated host exited: '+log);await delay(100);}
 throw Error('isolated host start timeout');
}
async function request(base,url,expected=200,options={}){const response=await fetch(base+url,{redirect:'manual',...options});assert.equal(response.status,expected,url+': '+await response.clone().text());return response;}
const json=value=>({method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(value)});
async function main(){
 assert.ok(lan,'This test requires a private IPv4 interface.');
 const {chromium}=require(process.env.PLAYWRIGHT_PATH||'playwright');
 browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 const direct=await browser.newPage({viewport:{width:1440,height:900}});
 await start('127.0.0.1');
 await request(local,'/api/testpilot/workspace',401);
 await request(local,'/api/apiverify/projects',401);
 await request(local,'/api/testpilot/mcp/config',401);
 await direct.goto(local);await direct.locator('#access-confirm').waitFor();
 await direct.screenshot({path:path.join(out,'workspace-setup.png')});
 await direct.locator('#access-password').press('Enter');
 await direct.getByText('请输入账号。',{exact:true}).waitFor();
 const account={username:'tester',password:'1'};
 await direct.locator('#access-username').fill(account.username);
 await direct.locator('#access-password').fill(account.password);
 await direct.locator('#access-confirm').fill('does-not-match');
 await direct.locator('button[type="submit"]').click();
 await direct.getByText('两次输入的密码不一致。').waitFor();
 await direct.locator('#access-confirm').fill(account.password);
 await direct.locator('button[type="submit"]').click();
 await direct.locator('.metric-grid').waitFor();
 assert.equal(await direct.locator('.username').innerText(),account.username);
 await request(local,'/access/setup',409,json(account));
 await direct.locator('#collapse-menu').click();
 assert.equal(await direct.locator('nav').evaluate(el=>el.offsetWidth),68);
 await direct.locator('#collapse-menu').click();
 await direct.mouse.move(600,400);
 await direct.screenshot({path:path.join(out,'workspace-home.png')});
 await direct.setViewportSize({width:390,height:844});
 await direct.locator('[data-view="apis"]').click();
 await direct.locator('#toggle-list').click();await direct.locator('.directory-drawer #search').waitFor();
 await direct.waitForFunction(()=>{const rect=document.querySelector('.directory-drawer')?.getBoundingClientRect();return rect && Math.abs(rect.left)<1 && rect.width>200;});
 await direct.locator('.directory-drawer #search').fill('license');
 await direct.screenshot({path:path.join(out,'workspace-drawer.png')});
 await direct.keyboard.press('Escape');await direct.locator('aside').waitFor({state:'hidden'});
 await direct.setViewportSize({width:1440,height:900});
 await direct.locator('.workspace-layout aside #search').waitFor();
 assert.equal(await direct.locator('#search').inputValue(),'license');
 await direct.locator('#logout-access').click();await direct.locator('#access-password').waitFor();
 await direct.screenshot({path:path.join(out,'workspace-login.png')});
 assert.equal((await direct.request.get(local+'/api/testpilot/workspace')).status(),401);
 await stop();await start(lan);
 await request(remote,'/access/setup',403,json(account));
 await request(remote,'/api/testpilot/workspace',401);
 await request(local,'/access/login',401,json({...account,username:'wrong-name'}));
 await request(local,'/access/login',200,json(account));
 await direct.close();await stop();
 await start('0.0.0.0','fixture-lan-password');
 await request(local,'/api/testpilot/workspace',401);
 const localLogin=await request(local,'/access/login',200,json({username:'admin',password:'fixture-lan-password'}));
 const localAuth={headers:{Cookie:localLogin.headers.get('set-cookie').split(';')[0]}};
 const redirect=await request(remote,'/',302);assert.equal(redirect.headers.get('location'),'/login.html');
 await request(remote,'/api/testpilot/workspace',401);
 await request(remote,'/js/app.js',401);
 // Follow actual HTML references for both the legacy page and the Vite build.
 const resources=html=>new Set([...html.matchAll(/(?:src|href)="(\/[^"]+\.(?:css|js))"/g)].map(match=>match[1]));
 const loginFiles=resources(await (await request(remote,'/login.html')).text());
 assert.ok(loginFiles.has('/js/login.js') && [...loginFiles].some(file=>file.endsWith('.css')));
 for(const file of loginFiles)await request(remote,file);
 for(const file of resources(await (await request(local,'/',200,localAuth)).text())){
  if(!loginFiles.has(file))await request(remote,file,401);
 }
 await request(remote,'/access/login',401,json({username:'admin',password:'wrong'}));
 const login=await request(remote,'/access/login',200,json({username:'admin',password:'fixture-lan-password'}));
 const setCookie=login.headers.get('set-cookie');assert.ok(/httponly/i.test(setCookie)&&/samesite=strict/i.test(setCookie));
 const cookie=setCookie.split(';')[0],auth={headers:{Cookie:cookie}};
 await request(remote,'/api/testpilot/workspace',200,auth);
 await request(remote,'/api/testpilot/workspace',403,{headers:{Cookie:cookie,Origin:'http://external.invalid'}});
 await request(remote,'/api/testpilot/workspace',403,{headers:{Cookie:cookie,Origin:remote.replace('http:','https:')}});
 await request(remote,'/api/testpilot/workspace',200,{headers:{Cookie:cookie,Origin:remote}});
 await request(remote,'/access/login',403,{...json({username:'admin',password:'fixture-lan-password'}),headers:{'Content-Type':'application/json',Origin:'http://external.invalid'}});
 const status=await (await request(local,'/api/testpilot/mcp/config',200,localAuth)).json();
 const endpoint=new URL(status.endpoint);
 assert.equal(endpoint.port,String(port));assert.ok(privateV4(endpoint.hostname));assert.equal(endpoint.pathname,'/api/testpilot/mcp');
 const {configuration}=await (await request(local,'/api/testpilot/mcp/config',200,{method:'PUT',headers:{...localAuth.headers,'Content-Type':'application/json'},body:JSON.stringify({enabled:true})})).json();
 for(const client of ['cursor','codex','claude'])assert.ok(configuration[client].includes(status.endpoint));
 const bridge=JSON.parse(configuration.cursor).mcpServers.testpilot;
 const rpc=spawnSync(bridge.command,bridge.args,{env:{...process.env,...bridge.env},encoding:'utf8',timeout:15000,
  input:JSON.stringify({jsonrpc:'2.0',id:1,method:'tools/list'})+'\n'});
 assert.equal(rpc.status,0,rpc.stderr);assert.equal(JSON.parse(rpc.stdout).result.tools.length,9);
 const tools=await (await request(local,'/api/testpilot/mcp',200,json({jsonrpc:'2.0',id:1,method:'tools/list'}))).json();assert.equal(tools.result.tools.length,9);
 // This process calls the server's own IP. Distinct peers are covered in LanAccessChecks.
 const ownTools=await (await request(endpoint.origin,endpoint.pathname,200,json({jsonrpc:'2.0',id:1,method:'tools/list'}))).json();
 assert.equal(ownTools.result.tools.length,9);
 const configPath='/api/testpilot/mcp/config',mcpPath='/api/testpilot/mcp';
 const manage=async(enabled,cookie)=> (await request(remote,configPath,200,{...json({enabled}),method:'PUT',headers:{Cookie:cookie,'Content-Type':'application/json'}})).json();
 await request(remote,configPath,401,{...json({enabled:true}),method:'PUT'});
 const lanStatus=await (await request(remote,configPath,200,auth)).json();
 assert.equal(lanStatus.canManage,true);assert.equal(lanStatus.endpoint,remote+mcpPath);
 const lanClients=(await manage(true,cookie)).configuration;
 const directClient=JSON.parse(lanClients.cursor).mcpServers.testpilot;
 assert.equal(directClient.url,lanStatus.endpoint);
 const bearer=directClient.headers.Authorization;
 assert.ok(/^Bearer [A-F0-9]{64}$/.test(bearer) && lanClients.codex.includes(bearer) && !lanClients.codex.includes('command'));
 assert.ok(!JSON.stringify(lanStatus).includes(bearer.slice(7)));
 const remoteBridge=JSON.parse(lanClients.claude).mcpServers.testpilot;
 const rpcInput=JSON.stringify({jsonrpc:'2.0',id:1,method:'tools/list'})+'\n';
 const viaBridge=env=>JSON.parse(spawnSync(bridge.command,bridge.args,{env:{...process.env,...env},encoding:'utf8',timeout:15000,input:rpcInput}).stdout);
 assert.equal(viaBridge(remoteBridge.env).result.tools.length,9);
 assert.ok(viaBridge({...remoteBridge.env,TESTPILOT_MCP_TOKEN:'wrong'}).error.message.includes('401'));
 const call=async(method,params,expected=200,authorization=bearer)=>{
  const options=json({jsonrpc:'2.0',...(method.startsWith('notifications/')?{}:{id:1}),method,params});
  options.headers.Authorization=authorization;
  options.headers.Accept='application/json, text/event-stream';
  const response=await request(remote,mcpPath,expected,options);
  if(expected===200)return (await response.json()).result;
 };
 await request(remote,mcpPath,405);
 await request(remote,configPath,401,{headers:directClient.headers});
 await call('ping',{},401,'Bearer wrong');
 assert.equal((await call('initialize',{protocolVersion:'2025-06-18'})).protocolVersion,'2025-06-18');
 await call('notifications/initialized',{},202);
 assert.equal((await call('tools/list',{})).tools.length,9);
 assert.equal((await call('tools/call',{name:'testpilot_get_apis',arguments:{project_id:'local',limit:1}})).isError,false);
 const page=await browser.newPage({viewport:{width:1280,height:900}}),errors=[];page.on('pageerror',e=>errors.push(e.message));
 await page.goto(remote);await page.locator('#access-username').fill('admin');await page.locator('#access-password').fill('wrong');await page.locator('button[type="submit"]').click();
 await page.getByText('账号或密码错误。',{exact:true}).waitFor();
 await page.locator('#access-password').fill('fixture-lan-password');await page.locator('button[type="submit"]').click();
 await page.locator('.metric-grid').waitFor();await page.locator('#logout-access').waitFor();
 await page.locator('nav [data-view="settings"]').click();await page.locator('#env-name').fill('LAN edited environment');
 await page.locator('#save-environment').click();await page.getByText('环境已保存',{exact:true}).waitFor();
 assert.equal((await (await request(local,'/api/testpilot/workspace',200,localAuth)).json()).environments[0].name,'LAN edited environment');
 await page.locator('nav [data-view="mcp"]').click();
 await page.locator('#enable-mcp').click();
 assert.ok((await page.locator('#mcp-config').inputValue()).includes(bearer));
 await page.locator('#copy-mcp').click();
 await page.getByText(/配置已复制|请手动复制配置文本/).first().waitFor();
 await page.locator('#logout-access').click();await page.locator('#access-password').waitFor();
 await page.screenshot({path:path.join(out,'lan-login.png'),fullPage:true});
 assert.equal((await page.request.get(remote+'/api/testpilot/workspace')).status(),401);
 assert.deepEqual(errors,[]);
 await request(remote,'/access/login',401,json({username:'admin',password:'wrong'}));
 await request(remote,'/access/login',429,json({username:'admin',password:'wrong'}));
 await browser.close();browser=null;
 await stop();await start(lan,'changed-lan-password');
 await request(local,'/api/testpilot/workspace',401); // A specific LAN bind keeps the local bridge listener.
 await request(remote,'/api/testpilot/workspace',401,auth); // Password change invalidates prior sessions.
 const relogin=await request(remote,'/access/login',200,json({username:'admin',password:'changed-lan-password'}));
 const refreshed=relogin.headers.get('set-cookie').split(';')[0];
 await call('ping',{});
 await manage(false,refreshed);
 await call('ping',{},401);
 await request(local,mcpPath,401,json({jsonrpc:'2.0',id:1,method:'ping'}));
 const nextClient=JSON.parse((await manage(true,refreshed)).configuration.cursor).mcpServers.testpilot;
 await call('ping',{},401);
 await call('ping',{},200,nextClient.headers.Authorization);
 await request(remote,'/api/testpilot/workspace',200,{headers:{Cookie:refreshed}});
 assert.equal((await (await request(remote,'/api/testpilot/workspace',200,{headers:{Cookie:refreshed}})).json()).environments[0].name,'LAN edited environment');
 await stop();await start('127.0.0.1');
 await request(local,'/api/testpilot/workspace',401);
 await assert.rejects(fetch(remote,{signal:AbortSignal.timeout(1500)}));
 const result={passed:true,checks:['any-address and specific private-IP binds','custom port','local first-run account setup, reload and logout', 'responsive menu and directory drawer','required local and LAN login','password login and HttpOnly SameSite session','same-origin browser edits','logout and password rotation','login rate limit','LAN MCP login, remote configuration, HTTP and stdio calls, restart and revocation','deployment IP and generated stdio configuration','loopback eight-tool MCP retained','workspace data retained after restart','explicit loopback-only binding'],businessRequests:0,otherDeviceTested:false};
 fs.writeFileSync(path.join(out,'lan-result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{if(browser)await browser.close();await stop();fs.writeFileSync(path.join(out,'lan-host.log'),log);});
