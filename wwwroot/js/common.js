'use strict';
// 工作台各页面共用的 DOM、转义、请求和错误处理函数。
const $ = s => document.querySelector(s);
// 插入模板的项目名、接口说明和响应文本都要做 HTML 转义。URL 路径片段单独用 part 编码。
const esc = s => String(s ?? '').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const json = value => JSON.stringify(value,null,2);
const part = encodeURIComponent;
const statusText = value => ({running:'执行中',passed:'通过',failed:'失败',cancelled:'已取消',interrupted:'服务重启中断',queued:'等待',completed:'已完成'}[value] || value);

// 统一处理工作台 JSON 接口。204 等空响应返回 null，错误交给 guard 展示，登录过期则转到独立登录页。
async function request(path,method='GET',body){
 const response=await fetch('/api/apiverify/'+path,{method,headers:body===undefined?{}:{'Content-Type':'application/json'},body:body===undefined?undefined:JSON.stringify(body)});
 if(response.status===401){location.assign('/login.html');throw Error('登录已过期，请重新登录');}
 const text=await response.text();let result;try{result=text?JSON.parse(text):null;}catch{throw Error('服务返回异常，请检查工作台是否仍在运行');}
 if(!response.ok)throw Object.assign(Error(result?.error||result?.detail||(result?.errors?json(result.errors):'HTTP '+response.status)),{status:response.status});
 return result;
}
function toast(text){$('#toast').textContent=text;$('#toast').style.display='block';clearTimeout(toastTimer);toastTimer=setTimeout(()=>$('#toast').style.display='none',7000);}
// 操作过程中可能已重新渲染页面。只恢复仍在文档中的原按钮，避免影响新视图里同名控件的状态。
async function guard(action,button){if(button)button.disabled=true;try{await action();}catch(e){toast(e.message);}finally{if(button?.isConnected)button.disabled=false;}}
function button(id,action){const el=$('#'+id);if(el)el.onclick=()=>guard(action,el);}
