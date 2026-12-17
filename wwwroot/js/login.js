'use strict';
// 此页独立于工作台主脚本。登录成功后由浏览器携带工作台 Cookie，跳转首页时替换登录页的历史记录。
document.querySelector('#access-login').onsubmit=async event=>{
 event.preventDefault();const button=event.target.querySelector('button'),error=document.querySelector('#access-error');button.disabled=true;error.textContent='';
 try{
  const response=await fetch('/access/login',{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({password:document.querySelector('#access-password').value})});
  if(!response.ok){const body=await response.json();throw Error(body.error||'登录失败');}
  document.querySelector('#access-password').value='';location.replace('/');
 }catch(e){error.textContent=e.message;}finally{button.disabled=false;}
};
