// 在候选页的隔离环境中执行，只返回子框架个数或保护标记。
function checkFrame(captureFree) {
  if (document.visibilityState !== 'hidden' || document.readyState !== 'complete' ||
      document.pictureInPictureElement || document.fullscreenElement ||
      navigator.mediaSession?.playbackState === 'playing' ||
      document.querySelector('[contenteditable]:not([contenteditable="false"]), [role="textbox"], textarea, input[type="file"]')) return -1;
  for (const item of document.querySelectorAll('input:not([type="hidden"]),select')) {
    if (item === document.activeElement || item.matches(':autofill') ||
        (item instanceof HTMLInputElement && (item.value !== item.defaultValue || item.checked !== item.defaultChecked)) ||
        (item instanceof HTMLSelectElement && Array.from(item.options).some(o => o.selected !== o.defaultSelected))) return -1;
  }
  for (const media of document.querySelectorAll('audio,video'))
    if (!media.paused || media.srcObject || media.remote?.state === 'connected') return -1;
  const count = window.frames.length;
  if (captureFree !== undefined) return captureFree ? count : -1;
  return Promise.all(['camera', 'microphone'].map(name => navigator.permissions.query({name})))
    .then(permissions => permissions.every(p => p.state !== 'granted') ? count : -1, () => -1);
}

// Chrome 冻结网页后页面脚本不再运行。仅在冻结前记录无子框架的普通网页是否可休眠。
if (typeof document !== 'undefined') {
  let permissions;
  function onHidden() {
    if (document.visibilityState !== 'hidden') return;
    Promise.all(['camera', 'microphone'].map(name => navigator.permissions.query({name})))
      .then(result => permissions = result, () => permissions = undefined);
  }
  onHidden();
  document.addEventListener('visibilitychange', onHidden);
  document.addEventListener('freeze', () => {
    const clear = !!permissions && permissions.every(p => p.state !== 'granted');
    if (chrome.runtime?.id)
      chrome.runtime.sendMessage({safeAtFreeze:checkFrame(clear) === 0}).catch(() => {});
  });
}
