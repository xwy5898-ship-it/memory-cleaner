// 在可控的 Chrome API 模型中重现下载启动、页面切换和窗口焦点变化。
const assert = require('node:assert/strict');
const {readFileSync} = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const source = file => readFileSync(path.join(__dirname,'../chrome-extension',file),'utf8');

async function main() {
  const event = {addListener() {}};
  const tab = {id:7, windowId:1, active:false, audible:false, autoDiscardable:true, status:'complete',
    url:'https://example.org/doc?q=1#edit', lastAccessed:Date.now()-3600000};
  let changed, downloading, frames, discards = 0;
  const storage = {};
  const chrome = {
    storage:{local:{
      async setAccessLevel() {}, async get(key) {return {[key]:storage[key]};},
      async set(values) {Object.assign(storage,values);}, async remove(key) {delete storage[key];}
    }},
    runtime:{onMessage:event,onStartup:event,onInstalled:event,async sendMessage() {},
      connectNative:()=>({onDisconnect:event,onMessage:event,postMessage:msg=>assert.equal(msg,'ready')})},
    action:{setBadgeText(){},setTitle(){}},
    windows:{onRemoved:event},
    tabs:{onActivated:event,onRemoved:event,onUpdated:event,
      async query(q) {return q.active && !q.currentWindow ? [] : [tab];},
      async get() {return {...tab,...changed};},
      async discard(id) {assert.equal(id,tab.id); discards++; return {id,discarded:true};}},
    downloads:{async search(){return downloading ? [{}] : [];}},
    scripting:{async executeScript(){return frames();}}
  };
  const context = vm.createContext({chrome, URL, setTimeout, importScripts() {}, checkFrame() {}});
  vm.runInContext(source('worker.js'),context);
  const now = Date.now();
  assert(context.eligible(tab,now));
  for (const veto of [{active:true},{pinned:true},{highlighted:true},{incognito:true},{audible:true},
    {autoDiscardable:false},{splitViewId:0},{discarded:true},{status:'loading'},{lastAccessed:now-899999},
    {lastAccessed:undefined},{url:'chrome://settings/'},{url:'https://meet.google.com/abc'},
    {url:'https://video.zoom.us/'},{pendingUrl:'https://example.org/'},{mutedInfo:{reason:'capture'}}])
    assert.equal(context.eligible({...tab,...veto},now),false,JSON.stringify(veto));

  const run = () => context.sleepIdle({cancelled:false});
  const valid = [{frameId:0,result:0}];
  frames = () => { changed={active:true}; return valid; };
  await run();
  assert.deepEqual(changed,{active:true});
  changed = {};
  frames = () => [{frameId:0,result:1}];
  await run();
  frames = () => {throw new Error('no access');};
  await run();
  frames = () => {downloading=true; return valid;};
  assert.equal((await run())[2],'download');
  downloading = false;
  frames = () => valid;
  const ui = {'#keep':{},'#note':{},'#host':{}};
  vm.runInNewContext(source('popup.js'),{chrome,URL,document:{querySelector:id=>ui[id]}});
  await new Promise(resolve=>setImmediate(resolve));
  assert.equal(ui['#host'].textContent,'example.org');
  ui['#keep'].checked=true;
  await ui['#keep'].onchange();
  assert.deepEqual(storage,{'keep:example.org':true});
  await run();
  assert.equal(discards,0);
  ui['#keep'].checked=false;
  await ui['#keep'].onchange();
  assert.deepEqual(storage,{});
  assert.equal((await run())[0],1);
  assert.equal(discards,1);
  console.log('标签筛选、二次检查、下载保护、权限异常和网站保护开关均通过。');
}
main().catch(error=>{console.error(error);process.exitCode=1;});
