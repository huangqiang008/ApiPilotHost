// Run against the isolated workspace produced by coverage-probe.py.
const {choose,confirmClick}=require('./element-controls.cjs')
const assert=require('node:assert/strict'),path=require('node:path'),fs=require('node:fs'),net=require('node:net')
const {spawn}=require('node:child_process')
const {chromium}=require(process.env.PLAYWRIGHT_PATH||'playwright')
const out=path.resolve(process.argv[2]),root=path.resolve(__dirname,'..')
const profile=path.join(out,'profile.json')
const baseline=JSON.parse(fs.readFileSync(path.join(out,'batch-1.json'))).batch
const target=JSON.parse(fs.readFileSync(profile)).baseUrl
assert.equal(JSON.parse(fs.readFileSync(profile)).entry,'CoverageSample.dll')
const delay=ms=>new Promise(r=>setTimeout(r,ms))
async function main(){
 const s=net.createServer()
 await new Promise(r=>s.listen(0,'127.0.0.1',r))
 const port=s.address().port
 await new Promise(r=>s.close(r))
 const url='http://127.0.0.1:'+port
 const host=spawn('dotnet',[process.env.TESTPILOT_HOST_DLL,'--contentRoot',path.join(root,'TestPilot.Api'),'--Port',String(port)],{cwd:root,windowsHide:true,env:{...process.env,Database__Provider:'Sqlite',Database__ConnectionString:'Pooling=False',TESTPILOT_DATA_DIR:path.join(out,'batch-state'),TESTPILOT_COVERAGE_PROFILE:profile,TESTPILOT_ACCESS_PASSWORD:'coverage-only',ListenAddress:'127.0.0.1'},stdio:'ignore'})
 let browser,page
 try {
 for(let i=0;i<100;i++){try{if((await fetch(url)).ok)break}catch{}await delay(100)}
 browser=await chromium.launch({executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe',headless:true})
 page=await browser.newPage({viewport:{width:1440,height:1000}})
 page.setDefaultTimeout(16000)
 const errors=[]
 page.on('pageerror',e=>errors.push(e.message))
 await page.goto(url)
 await page.locator('#access-username').fill('admin')
 await page.locator('#access-password').fill('coverage-only')
 await page.locator('#access-login button[type="submit"]').click()
 await page.locator('[data-open-run]').first().click()
 await page.getByText('批次报告 · 测试覆盖度',{exact:true}).first().click()
 const modal=page.locator('.el-dialog:visible')
 await modal.getByText(/分支 3\/6/).first().waitFor()
 await choose(modal.locator('.el-select'),new RegExp(baseline.id))
 await modal.getByText('新增命中 · 1',{exact:true}).waitFor()
 await modal.getByText('Catalog',{exact:true}).click()
 await modal.locator('.el-collapse-item__header').filter({hasText:/Catalog::Uncalled/}).last().click()
 await modal.getByText(/if \(id > 0\)/).first().waitFor()
 await modal.getByText(/if \(id > 0\)/).first().scrollIntoViewIfNeeded()
 await page.screenshot({animations:'disabled',path:path.join(out,'coverage-ui.png'),fullPage:true})
 await modal.locator('.el-dialog__headerbtn').click()
 await page.locator('nav [data-view="plans"]').click()
 await page.locator('#prepare-batch').click()
 await choose(page.locator('.batch-toolbar .el-select'),/采集代码覆盖率/)
 await page.locator('.batch-plan').getByText('查询2',{exact:true}).click()
 await page.locator('.batch-plan').getByText('查询3',{exact:true}).click()
 await page.locator('[data-batch-plan="query"]').click()
 await confirmClick(page,'#start-batch',true,target,'1 组','1 步')
 await page.waitForFunction(()=>document.querySelector('#execution-progress h2')?.textContent.includes('通过'))
 await page.locator('#execution-progress').getByText('批次报告 · 测试覆盖度').click()
 await modal.getByText(/分支 2\/6/).first().waitFor()
 await modal.getByText(/部分批次/).first().waitFor()
 assert.deepEqual(errors,[])
 console.log('PASS: browser comparison, unmapped hits, source lines, selected coverage batch and partial scope.')
 }catch(e){if(page)await page.screenshot({path:path.join(out,'error.png')});throw e}
 finally{if(browser)await browser.close();host.kill()}
}
main().catch(e=>{console.error(e);process.exitCode=1})
