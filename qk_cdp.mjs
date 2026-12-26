// qk_cdp.mjs — 通过 CDP 从独立 Edge 实例抓取 Cookie / 关闭实例
// usage: node qk_cdp.mjs cookies <port>
//        node qk_cdp.mjs close <port>
const [cmd, portArg] = process.argv.slice(2);
const port = Number(portArg);
const sleep = (ms) => new Promise((r) => setTimeout(r, ms));

async function connect() {
  const info = await (await fetch(`http://127.0.0.1:${port}/json/version`)).json();
  const ws = new WebSocket(info.webSocketDebuggerUrl);
  await new Promise((res, rej) => {
    ws.onopen = res;
    ws.onerror = () => rej(new Error('CDP websocket error'));
  });
  let id = 0;
  const pending = new Map();
  ws.onmessage = (ev) => {
    try {
      const m = JSON.parse(ev.data);
      if (m.id && pending.has(m.id)) {
        pending.get(m.id)(m);
        pending.delete(m.id);
      }
    } catch {}
  };
  const send = (method, params = {}) =>
    new Promise((res) => {
      const i = ++id;
      pending.set(i, res);
      ws.send(JSON.stringify({ id: i, method, params }));
    });
  return { ws, send };
}

(async () => {
  if (!cmd || !Number.isFinite(port)) {
    console.error('usage: node qk_cdp.mjs cookies|close <port>');
    process.exit(2);
  }
  const { ws, send } = await connect();
  if (cmd === 'cookies') {
    const r = await send('Storage.getCookies');
    if (r.error) throw new Error(JSON.stringify(r.error));
    const cookies = (r.result?.cookies || []).filter((c) => String(c.domain || '').includes('quark'));
    process.stdout.write(JSON.stringify(cookies));
  } else if (cmd === 'close') {
    await Promise.race([send('Browser.close'), sleep(1500)]);
  } else {
    throw new Error('unknown command');
  }
  try {
    ws.close();
  } catch {}
  process.exit(0);
})().catch((e) => {
  console.error(String((e && e.message) || e));
  process.exit(1);
});
