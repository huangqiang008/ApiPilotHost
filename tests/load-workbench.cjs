// 按旧版页面的脚本顺序运行渲染函数，跳过 DOMContentLoaded 中的网络请求。
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

module.exports = function loadWorkbench(context) {
  const root = path.join(__dirname, 'legacy/wwwroot');
  const html = fs.readFileSync(path.join(root, 'index.html'), 'utf8');
  context.document.addEventListener = () => {};
  for (const [, file] of html.matchAll(/<script src="(js\/[^"?]+\.js)(?:\?[^"]*)?" defer>/g)) {
    vm.runInContext(fs.readFileSync(path.join(root, file), 'utf8'), context, { filename: file });
  }
};
