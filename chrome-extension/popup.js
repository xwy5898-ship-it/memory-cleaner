const host = document.querySelector('#host');
const keep = document.querySelector('#keep');
const note = document.querySelector('#note');

chrome.runtime.sendMessage('connect').catch(() => {});

async function showSite() {
  const [tab] = await chrome.tabs.query({active:true, currentWindow:true});
  if (!/^https?:\/\//i.test(tab?.url)) {
    host.textContent = '此页无需休眠';
    return;
  }
  const site = new URL(tab.url).hostname;
  host.textContent = site;
  const key = 'keep:' + site;
  keep.checked = !!(await chrome.storage.local.get(key))[key];
  keep.disabled = false;
  keep.onchange = async () => {
    keep.disabled = true;
    try {
      if (keep.checked) await chrome.storage.local.set({[key]: true});
      else await chrome.storage.local.remove(key);
      note.textContent = keep.checked ? '已在本机保存。内存助手会跳过此网站。' : '已取消保护。仍会保留正在使用的标签。';
    } catch {
      keep.checked = !keep.checked;
      note.textContent = '没有保存成功，请重试。';
    }
    keep.disabled = false;
  };
}

showSite().catch(() => { host.textContent = '未能读取当前网站'; });
