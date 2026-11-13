(() => {
  'use strict';
  const en = !navigator.language.toLowerCase().startsWith('zh');
  const text = en ? {
    title:'Resource receiver', clear:'Clear list', hint:'In the Windows library, right-click a file or URL and choose “Send to tablet”. Tap a link to open a native browser tab.',
    pairLabel:'Use the pairing QR code or full address from “LAN preview” on the computer, or enter the token:', pair:'Connect',
    empty:'Waiting for resources. Refreshing keeps the current session list.', reconnect:'Reconnect', forget:'Unpair this browser',
    footerHint:'Bookmark this page. Keep the computer library running. Clearing removes received records only.',
    connecting:'Connecting…', connected:'Connected · ready to receive', disconnected:'Disconnected · retrying automatically…',
    auth:'Pairing required. Open the full pairing address from the computer.', error:'Unable to clear. Check the connection and retry.',
    confirm:'Clear the received list? Library records and files are kept. Existing links cannot be reloaded after clearing.',
    html:'HTML', image:'Image', pdf:'PDF', text:'Text', url:'Website', open:'Open in a new tab'
  } : {
    connecting:'正在连接…', connected:'已连接 · 可以接收资源', disconnected:'连接已断开 · 正在自动重连…',
    auth:'需要配对，请打开电脑上显示的完整配对地址。', error:'清空失败，请检查连接后重试。',
    confirm:'清空接收列表？资源库记录和原文件均保留。清空后，已有预览链接无法重新加载。',
    html:'HTML', image:'图片', pdf:'PDF', text:'文本', url:'网址', open:'在新标签页打开'
  };
  const $ = id => document.getElementById(id);
  if (en) {
    document.documentElement.lang = 'en';
    for (const id of ['title','clear','hint','pairLabel','pair','empty','reconnect','forget','footerHint']) $(id).textContent = text[id];
  }
  let token = '';
  try { token = localStorage.getItem('lrl-pairing') || ''; } catch { /* Current-page pairing still works with storage disabled. */ }
  const fragment = new URLSearchParams(location.hash.slice(1));
  if (fragment.has('pair')) {
    token = fragment.get('pair') || '';
    try { localStorage.setItem('lrl-pairing', token); } catch { }
    history.replaceState(null, '', location.pathname + location.search);
  }
  let controller;
  let retry;
  let generation = 0;
  const headers = () => ({Authorization:'Bearer ' + token});
  function render(entries) {
    const children = [];
    for (const entry of entries) {
      // Only server-created HTTP(S) URLs can become links. Text never enters innerHTML.
      let url;
      try { url = new URL(entry.url); if (!['http:','https:'].includes(url.protocol)) continue; } catch { continue; }
      const li = document.createElement('li');
      const link = document.createElement('a');
      link.href = url.href; link.target = '_blank'; link.rel = 'noopener noreferrer';
      link.textContent = entry.name; link.title = text.open;
      const meta = document.createElement('div'); meta.className = 'meta';
      meta.textContent = (text[entry.type] || entry.type) + ' · ' + new Date(entry.sentAt).toLocaleTimeString();
      li.append(link, meta); children.push(li);
    }
    $('resources').replaceChildren(...children);
    $('empty').hidden = children.length > 0;
  }
  async function connect() {
    const ownGeneration = ++generation;
    clearTimeout(retry); controller?.abort();
    $('clear').disabled = true;
    $('pairing').hidden = !!token;
    if (!token) { $('status').textContent = text.auth; return; }
    controller = new AbortController();
    $('status').textContent = text.connecting;
    let unauthorized = false;
    try {
      const response = await fetch('/api/events', {headers:headers(), signal:controller.signal, cache:'no-store'});
      if (response.status === 401 || response.status === 403) { unauthorized = true; throw new Error('pairing'); }
      if (!response.ok || !response.body) throw new Error('connection');
      $('status').textContent = text.connected; $('clear').disabled = false;
      const reader = response.body.getReader();
      const decoder = new TextDecoder();
      let pending = '';
      while (true) {
        const chunk = await reader.read(); if (chunk.done) break;
        pending += decoder.decode(chunk.value, {stream:true});
        let boundary;
        while ((boundary = pending.indexOf('\n\n')) >= 0) {
          const event = pending.slice(0, boundary); pending = pending.slice(boundary + 2);
          if (event.startsWith('event: snapshot\n')) render(JSON.parse(event.slice('event: snapshot\ndata: '.length)));
        }
      }
      throw new Error('ended');
    } catch {
      if (ownGeneration !== generation) return;
      $('clear').disabled = true;
      $('status').textContent = unauthorized ? text.auth : text.disconnected;
      if (unauthorized) $('pairing').hidden = false;
      else retry = setTimeout(connect, 2500);
    }
  }
  $('clear').addEventListener('click', async () => {
    if (!confirm(text.confirm)) return;
    try {
      const result = await fetch('/api/clear', {method:'POST', headers:headers()});
      if (!result.ok) throw new Error('clear');
      render([]);
    } catch { $('status').textContent = text.error; }
  });
  $('pair').addEventListener('click', () => {
    token = $('token').value.trim(); $('token').value = '';
    try { localStorage.setItem('lrl-pairing', token); } catch { }
    connect();
  });
  $('forget').addEventListener('click', () => {
    token = ''; try { localStorage.removeItem('lrl-pairing'); } catch { }
    render([]); connect();
  });
  $('reconnect').addEventListener('click', connect);
  window.addEventListener('online', connect);
  connect();
})();
