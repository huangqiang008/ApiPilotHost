// Isolated hosts and real local/LAN interfaces; no business requests or firewall changes.
const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),os=require('node:os'),net=require('node:net');
const {spawn}=require('node:child_process');
const root=path.resolve(__dirname,'..'),out=path.join(root,'test-output'),dll=process.env.APIPILOT_HOST_DLL||path.join(out,'lan-build/ApiVerifyHost.dll');
fs.mkdirSync(out,{recursive:true});const state=fs.mkdtempSync(path.join(out,'lan-state-'));
const privateV4=address=>/^10\.|^192\.168\.|^172\.(1[6-9]|2\d|3[01])\./.test(address);
const lan=Object.values(os.networkInterfaces()).flat().find(n=>n.family==='IPv4'&&!n.internal&&privateV4(n.address))?.address;
let host,browser,log='',port,local,remote;
const delay=ms=>new Promise(r=>setTimeout(r,ms));
async function freePort(){const server=net.createServer();await new Promise(r=>server.listen(0,'0.0.0.0',r));const p=server.address().port;await new Promise(r=>server.close(r));return p;}
async function stop(){if(host){const current=host;host=null;const ended=new Promise(r=>current.once('exit',r));current.kill();await ended;}}
async function start(address,password){
 port??=await freePort();local='http://127.0.0.1:'+port;remote='http://'+lan+':'+port;
 const env={...process.env,APIVERIFY_DATA_DIR:state};delete env.APIVERIFY_ACCESS_PASSWORD;if(password)env.APIVERIFY_ACCESS_PASSWORD=password;
 host=spawn('dotnet',[dll,'--contentRoot',root,'--Port',String(port),'--ListenAddress',address],{cwd:root,env,stdio:['ignore','pipe','pipe']});
 host.stdout.on('data',d=>log+=d);host.stderr.on('data',d=>log+=d);
 for(let i=0;i<100;i++){try{if((await fetch(local,{redirect:'manual'})).ok)return;}catch{}if(host.exitCode!==null)throw Error('isolated host exited: '+log);await delay(100);}
 throw Error('isolated host start timeout');
}
async function request(base,url,expected=200,options={}){const response=await fetch(base+url,{redirect:'manual',...options});assert.equal(response.status,expected,url+': '+await response.clone().text());return response;}
const json=value=>({method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(value)});
async function main(){
 assert.ok(lan,'This test requires a private IPv4 interface.');
 await start('0.0.0.0','fixture-lan-password');
 await request(local,'/api/apiverify/workspace');
 const redirect=await request(remote,'/',302);assert.equal(redirect.headers.get('location'),'/login.html');
 await request(remote,'/api/apiverify/workspace',401);
 await request(remote,'/js/app.js',401);
 // Follow actual HTML references for both the legacy page and the Vite build.
 const resources=html=>new Set([...html.matchAll(/(?:src|href)="(\/[^"]+\.(?:css|js))"/g)].map(match=>match[1]));
 const loginFiles=resources(await (await request(remote,'/login.html')).text());
 assert.ok(loginFiles.has('/js/login.js') && [...loginFiles].some(file=>file.endsWith('.css')));
 for(const file of loginFiles)await request(remote,file);
 for(const file of resources(await (await request(local,'/')).text())){
  if(!loginFiles.has(file))await request(remote,file,401);
 }
 await request(remote,'/access/login',401,json({password:'wrong'}));
 const login=await request(remote,'/access/login',200,json({password:'fixture-lan-password'}));
 const setCookie=login.headers.get('set-cookie');assert.ok(/httponly/i.test(setCookie)&&/samesite=strict/i.test(setCookie));
 const cookie=setCookie.split(';')[0],auth={headers:{Cookie:cookie}};
 await request(remote,'/api/apiverify/workspace',200,auth);
 await request(remote,'/api/apiverify/workspace',403,{headers:{Cookie:cookie,Origin:'http://external.invalid'}});
 await request(remote,'/api/apiverify/workspace',403,{headers:{Cookie:cookie,Origin:remote.replace('http:','https:')}});
 await request(remote,'/api/apiverify/workspace',200,{headers:{Cookie:cookie,Origin:remote}});
 await request(remote,'/access/login',403,{...json({password:'fixture-lan-password'}),headers:{'Content-Type':'application/json',Origin:'http://external.invalid'}});
 await request(local,'/api/apiverify/mcp/config',200,{method:'PUT',headers:{'Content-Type':'application/json'},body:JSON.stringify({enabled:true,baseUrl:local})});
 const tools=await (await request(local,'/api/apiverify/mcp',200,json({jsonrpc:'2.0',id:1,method:'tools/list'}))).json();assert.equal(tools.result.tools.length,8);
 await request(remote,'/api/apiverify/mcp',403,{...json({jsonrpc:'2.0',id:1,method:'tools/list'}),headers:{Cookie:cookie,'Content-Type':'application/json'}});
 await request(remote,'/api/apiverify/mcp/config',403,{method:'PUT',headers:{Cookie:cookie,'Content-Type':'application/json'},body:'{"enabled":false}'});
 assert.equal((await (await request(remote,'/api/apiverify/mcp/config',200,auth)).json()).canManage,false);
 const {chromium}=require(process.env.PLAYWRIGHT_PATH||'playwright');
 browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true});
 const page=await browser.newPage({viewport:{width:1280,height:900}}),errors=[];page.on('pageerror',e=>errors.push(e.message));
 await page.goto(remote);await page.locator('#access-password').fill('wrong');await page.locator('button[type="submit"]').click();
 await page.getByText('访问密码错误。',{exact:true}).waitFor();
 await page.locator('#access-password').fill('fixture-lan-password');await page.locator('button[type="submit"]').click();
 await page.locator('.metric-grid').waitFor();await page.locator('#logout-access').waitFor();
 await page.locator('nav [data-view="settings"]').click();await page.locator('#env-name').fill('LAN edited environment');
 await page.locator('#save-environment').click();await page.getByText('环境已保存',{exact:true}).waitFor();
 assert.equal((await (await request(local,'/api/apiverify/workspace')).json()).environments[0].name,'LAN edited environment');
 await page.locator('nav [data-view="mcp"]').click();await page.getByText('MCP工具调用和连接配置仅允许在工作台所在电脑上操作。',{exact:true}).waitFor();
 assert.equal(await page.locator('#enable-mcp').count(),0);
 await page.locator('#logout-access').click();await page.locator('#access-password').waitFor();
 await page.screenshot({path:path.join(out,'lan-login.png'),fullPage:true});
 assert.equal((await page.request.get(remote+'/api/apiverify/workspace')).status(),401);
 assert.deepEqual(errors,[]);
 await request(remote,'/access/login',401,json({password:'wrong'}));
 await request(remote,'/access/login',429,json({password:'wrong'}));
 await browser.close();browser=null;
 await stop();await start(lan,'changed-lan-password');
 await request(local,'/api/apiverify/workspace'); // A specific LAN bind keeps the local bridge listener.
 await request(remote,'/api/apiverify/workspace',401,auth); // Password change invalidates prior sessions.
 const relogin=await request(remote,'/access/login',200,json({password:'changed-lan-password'}));
 const refreshed=relogin.headers.get('set-cookie').split(';')[0];
 await request(remote,'/api/apiverify/workspace',200,{headers:{Cookie:refreshed}});
 assert.equal((await (await request(local,'/api/apiverify/workspace')).json()).environments[0].name,'LAN edited environment');
 await stop();await start('127.0.0.1');
 await request(local,'/api/apiverify/workspace');
 await assert.rejects(fetch(remote,{signal:AbortSignal.timeout(1500)}));
 const result={passed:true,checks:['any-address and specific private-IP binds','custom port','unauthenticated LAN blocked','password login and HttpOnly SameSite session','same-origin browser edits','logout and password rotation','login rate limit','LAN MCP calls/config changes blocked','loopback eight-tool MCP retained','JSON data retained after restart','default remains loopback-only'],businessRequests:0,otherDeviceTested:false};
 fs.writeFileSync(path.join(out,'lan-result.json'),JSON.stringify(result,null,2));console.log(JSON.stringify(result,null,2));
}
main().catch(e=>{console.error(e);process.exitCode=1;}).finally(async()=>{if(browser)await browser.close();await stop();fs.writeFileSync(path.join(out,'lan-host.log'),log);});
