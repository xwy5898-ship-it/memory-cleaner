importScripts('guard.js');
// 只在内存中保留最近的活动时间。保护名单只保存用户主动选择的主机名。
const idleMs = 15 * 60 * 1000;
const recentlyUsed = new Map();
const activeByWindow = new Map();
const safeFrozen = new Set();
let port, task;
chrome.storage.local.setAccessLevel({accessLevel: 'TRUSTED_CONTEXTS'});

function activated({ windowId, tabId }) {
  const old = activeByWindow.get(windowId);
  if (old !== undefined) recentlyUsed.set(old, Date.now());
  activeByWindow.set(windowId, tabId);
  recentlyUsed.set(tabId, Date.now());
}

chrome.tabs.onActivated.addListener(activated);
chrome.tabs.onRemoved.addListener(id => { recentlyUsed.delete(id); safeFrozen.delete(id); });
chrome.runtime.onMessage.addListener((message, sender) => {
  if (message === 'connect' && sender.url === chrome.runtime.getURL('popup.html')) {
    connect();
    return;
  }
  if (sender.tab && sender.frameId === 0) {
    if (message?.safeAtFreeze === true) safeFrozen.add(sender.tab.id);
    else safeFrozen.delete(sender.tab.id);
  }
});
chrome.windows.onRemoved.addListener(id => activeByWindow.delete(id));
chrome.tabs.onUpdated.addListener((id, change) => {
  if (change.frozen === false || change.status === 'loading' || change.url) safeFrozen.delete(id);
  if ('audible' in change || 'pinned' in change || change.status === 'loading')
    recentlyUsed.set(id, Date.now());
});

function eligible(tab, now) {
  if (!Number.isInteger(tab.id) || tab.id < 0 || tab.active !== false || tab.highlighted ||
      tab.pinned || tab.incognito || tab.audible !== false || tab.mutedInfo?.reason === 'capture' ||
      tab.autoDiscardable !== true || tab.discarded || tab.status !== 'complete' ||
      tab.splitViewId >= 0 || tab.pendingUrl || !/^https?:\/\//i.test(tab.url)) return false;
  const last = Math.max(tab.lastAccessed, recentlyUsed.get(tab.id) || 0);
  if (!(last > 0 && now - last >= idleMs)) return false;
  // 视频会议即使处于静音、共享屏幕状态也应保留。
  const site = new URL(tab.url).hostname;
  return !/(^|\.)(meet\.google\.com|teams\.microsoft\.com|teams\.live\.com|zoom\.us|zoom\.com|webex\.com|meeting\.tencent\.com|vc\.feishu\.cn|voovmeeting\.com)$/.test(site);
}

async function safePage(tabId) {
  const frames = await Promise.race([
    chrome.scripting.executeScript({target: {tabId, allFrames: true}, func: checkFrame}),
    new Promise(resolve => setTimeout(() => resolve([]), 900))
  ]);
  // 若跨域子框架没有检查结果，也跳过整个标签。
  return frames.some(f => f.frameId === 0) &&
    frames.every(f => Number.isInteger(f.result) && f.result >= 0) &&
    frames.reduce((count, f) => count + f.result, 1) === frames.length;
}

async function sleepIdle(job) {
  const tabs = await chrome.tabs.query({ windowType: 'normal' });
  const start = Date.now();
  const downloading = async () => (await chrome.downloads.search({ state: 'in_progress', limit: 1 })).length > 0;
  let slept = 0, status = 'ok';
  for (const tab of tabs) {
    if (job.cancelled) { status = 'stopped'; break; }
    if (Date.now() - start > 8500) { status = 'timeout'; break; }
    try {
      if (!eligible(tab, start)) continue;
      const key = 'keep:' + new URL(tab.url).hostname;
      if ((await chrome.storage.local.get(key))[key]) continue;
      if (await downloading()) { status = 'download'; break; }
      const current = await chrome.tabs.get(tab.id);
      if (current.url !== tab.url || !eligible(current, Date.now())) continue;
      if (current.frozen ? !safeFrozen.has(tab.id) : !await safePage(tab.id)) continue;
      // 检查网页期间用户可能切换标签、开始播放、移动到其他窗口或刷新页面。
      if ((await chrome.storage.local.get(key))[key]) continue;
      if (await downloading()) { status = 'download'; break; }
      const finish = await chrome.tabs.get(tab.id);
      if (job.cancelled || finish.windowId !== tab.windowId || finish.url !== tab.url ||
          finish.frozen !== current.frozen || (finish.frozen && !safeFrozen.has(tab.id)) ||
          !eligible(finish, Date.now())) continue;
      const result = await chrome.tabs.discard(tab.id);
      if (result?.id === tab.id && result.discarded) slept++;
    } catch {
      // 标签已关闭、页面无权检查或浏览器拒绝休眠时继续保护该页。
    }
  }
  return [slept, tabs.length - slept, job.cancelled ? 'stopped' : status];
}

function connect() {
  if (port) return;
  const link = chrome.runtime.connectNative('cn.qingyu.memory');
  port = link;
  link.onDisconnect.addListener(() => {
    void chrome.runtime.lastError;
    if (task) task.cancelled = true;
    port = null;
    chrome.action.setBadgeText({text: '!'});
    chrome.action.setTitle({title: '未连接。请在内存助手中准备连接，然后点击此处重连'});
  });
  link.onMessage.addListener(async message => {
    if (message === 'cancel') { if (task) task.cancelled = true; return; }
    if (message !== 'sleep' || task) return;
    task = { cancelled: false };
    let answer;
    try { answer = await sleepIdle(task); }
    catch { answer = [0, 0, 'error']; }
    finally { task = null; }
    if (port === link) link.postMessage(answer.join(' '));
  });
  chrome.action.setBadgeText({text: ''});
  chrome.action.setTitle({title: '内存助手 · 设置网站保护'});
  link.postMessage('ready');
}

chrome.tabs.query({ active: true }).then(tabs => {
  for (const tab of tabs)
    if (!activeByWindow.has(tab.windowId)) activated({windowId: tab.windowId, tabId: tab.id});
});
chrome.runtime.onStartup.addListener(connect);
chrome.runtime.onInstalled.addListener(connect);
connect();
