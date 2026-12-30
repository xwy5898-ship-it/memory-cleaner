const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const http = require('node:http');
const assert = require('node:assert/strict');
const {spawn} = require('node:child_process');
const {once} = require('node:events');
const {setTimeout: pause} = require('node:timers/promises');

const extension = path.resolve(__dirname, '../chrome-extension');
const exe = process.env.CHROME_FOR_TESTING;
const slow = process.argv.includes('--real-time');

// 此函数只随临时扩展加载，由 Chrome 自己切换标签，不模拟前台焦点。
async function exercise(origin, waiting) {
  const delay = n => new Promise(resolve => setTimeout(resolve,n));
  const post = (name, data) => fetch(origin + '/' + name, {method:'POST', body: JSON.stringify(data)});
  const check = (test, msg) => { if (!test) throw new Error(msg); };
  try {
    check(chrome.runtime.id === 'fmcpnobijobeebbdmhhcjcfpjabbcofb', '扩展 ID 不匹配');
    const manifest = chrome.runtime.getManifest();
    for (const icons of [manifest.icons, manifest.action.default_icon]) {
      for (const [size, file] of Object.entries(icons)) {
        const image = await createImageBitmap(await (await fetch(chrome.runtime.getURL(file))).blob());
        check(image.width === Number(size) && image.height === Number(size), '图标尺寸不符 ' + file);
        image.close();
      }
    }
    await post('log', '扩展管理页和工具栏图标尺寸均通过');
    const ids = {};
    const {id:windowId} = await chrome.windows.getCurrent();
    const open = async name => {
      const tab = await chrome.tabs.create({windowId,url:origin + '/' + name,active:true});
      ids[name] = tab.id;
      for (let i=0;i<60;i++) {
        const state = await chrome.tabs.get(tab.id);
        if (state.status === 'complete' && state.url === origin + '/' + name) return;
        await delay(100);
      }
      throw new Error('页面未就绪 ' + name);
    };
    const get = name => chrome.tabs.get(ids[name]);
    const run = () => sleepIdle({cancelled:false});
    for (const name of ['idle','edit','frame','pin','protected','active']) await open(name);
    await chrome.tabs.update(ids.pin,{pinned:true});
    await chrome.tabs.update(ids.protected,{autoDiscardable:false});
    await chrome.scripting.executeScript({target:{tabId:ids.edit},func:()=>{document.querySelector('input').value='not saved';}});
    const other = await chrome.windows.create({url:origin + '/second'});
    ids.second = other.tabs[0].id;
    check((await run())[0]===0,'刚访问的标签应保留');
    await post('log', '初次检查无误，开始闲置计时');
    const until = Date.now() + waiting;
    while (Date.now() < until) {
      await delay(Math.min(until - Date.now(), 15000));
      await chrome.runtime.getPlatformInfo();
    }
    await open('recent');
    await chrome.tabs.update(ids.active,{active:true});
    await delay(250);
    const tab = await get('idle');
    await post('log',{age: Math.round((Date.now()-tab.lastAccessed)/1000), candidate: eligible(tab,Date.now()), frozen:tab.frozen, available: tab.frozen ? safeFrozen.has(tab.id) : await safePage(tab.id)});
    check(!tab.discarded,'测试开始前页面已被浏览器回收');
    check((await sleepIdle({cancelled:true}))[2]==='stopped','切换窗口后应停止');
    const key = 'keep:' + new URL(origin).hostname;
    await chrome.storage.local.set({[key]:true});
    check((await run())[0]===0 && !(await get('idle')).discarded, '网站保护失效');
    await chrome.storage.local.remove(key);
    const result = await run();
    const asleep = [];
    for (const name of Object.keys(ids)) if ((await get(name)).discarded) asleep.push(name);
    await post('log',{result,asleep});
    check(result[0]===1 && asleep.length===1 && asleep[0]==='idle','休眠范围不正确');
    await chrome.tabs.update(ids.edit,{active:true});
    const saved = await chrome.scripting.executeScript({target:{tabId:ids.edit},func:()=>document.querySelector('input').value==='not saved'});
    check(saved[0].result, '输入内容丢失');
    await chrome.tabs.update(ids.idle,{active:true});
    for(let i=0; i<50; ++i) {
      await delay(100);
      const restored = await get('idle');
      if (!restored.discarded && restored.status === 'complete') break;
    }
    check(!(await get('idle')).discarded,'旧标签没有恢复');
    check((await run())[0]===0,'刚切走的标签应保留');
    await post('done',{passed:true});
  } catch(error) {
    await post('done',{passed:false,error:String(error),location:error.stack});
  }
}

async function main() {
  assert(exe && fs.existsSync(exe),'请设置 CHROME_FOR_TESTING 指向 Chrome for Testing');
  const counts = {};
  let done;
  const result = new Promise(resolve=>{done=resolve;});
  const server = http.createServer((req,res)=>{
    if (req.method==='POST') {
      let data='';
      req.on('data',chunk=>data+=chunk);
      req.on('end',()=>{
        console.log(new Date().toISOString(),data);
        res.end('ok');
        if (req.url==='/done') done(JSON.parse(data));
      });
      return;
    }
    counts[req.url] = (counts[req.url] || 0) + 1;
    res.writeHead(200, {'Content-Type': 'text/html', 'Cache-Control': 'no-store'});
    res.end('<!DOCTYPE html><title>Test</title><p>Test</p>' +
      (req.url === '/edit' ? '<input id="edit">' : '') +
      (req.url === '/frame' ? '<iframe src="/draft"></iframe>' : '') +
      (req.url === '/draft' ? '<textarea></textarea>' : ''));
  });
  await new Promise(resolve=>server.listen(0,'127.0.0.1',resolve));
  const origin = 'http://127.0.0.1:' + server.address().port;
  const root = fs.mkdtempSync(path.join(os.tmpdir(), 'QingYuTest-'));
  let child, timer;
  try {
    const ext=path.join(root,'extension');
    fs.mkdirSync(ext);
    for (const file of ['manifest.json','guard.js','popup.html','popup.js','icon16.png','icon24.png','icon32.png','icon48.png','icon128.png'])
      fs.writeFileSync(path.join(ext,file),fs.readFileSync(path.join(extension,file)));
    // 只在测试副本移除系统连接入口，快速测试缩短时间，长测保留真实 15 分钟阈值。
    const src=fs.readFileSync(path.join(extension,'worker.js'),'utf8');
    const cut=src.indexOf('chrome.runtime.onStartup.addListener(connect);');
    assert(cut>0);
    let script=src.slice(0,cut);
    if (!slow) script=script.replace('15 * 60 * 1000','3500');
    script+='\n(' + exercise.toString() + ')(' + JSON.stringify(origin) + ',' + (slow?905000:4000) + ');';
    fs.writeFileSync(path.join(ext,'worker.js'),script);
    child=spawn(exe,['--headless=new','--no-first-run','--no-default-browser-check','--disable-sync',
      '--disable-background-networking','--disable-component-update','--disable-extensions-except='+ext,
      '--load-extension='+ext,'--user-data-dir='+path.join(root,'profile'),'about:blank'],
      {windowsHide:true,stdio:['ignore','ignore','ignore']});
    child.once('exit',code=>done({passed:false,error:'测试浏览器提前退出 '+code}));
    timer=setTimeout(()=>done({passed:false,error:'测试超时'}),slow?960000:40000);
    const report=await result;
    assert(report.passed,report.error);
    assert.equal(counts['/idle'],2,'原页面应重新发起一次请求');
    for (const name of ['edit','frame','pin','protected','active','recent','second']) assert.equal(counts['/'+name],1);
    console.log('通过。网站保护、取消、原位重载均正常。两个窗口的当前页、刚切走、输入、嵌套编辑、固定和受保护页均保留。');
  } finally {
    clearTimeout(timer);
    if (child && child.exitCode===null && child.signalCode===null) {
      const exited=once(child,'exit');
      child.kill();
      await exited;
    }
    server.close();
    await pause(300);
    if (path.dirname(root)===os.tmpdir() && path.basename(root).startsWith('QingYuTest-'))
      fs.rmSync(root,{recursive:true,force:true,maxRetries:8,retryDelay:300});
  }
}
main().catch(error=>{console.error(error);process.exitCode=1;});
