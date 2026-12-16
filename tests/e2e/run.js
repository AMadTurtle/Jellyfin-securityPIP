const { chromium } = require('playwright');
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
const base = 'http://localhost:8096', sleep = ms => new Promise(r => setTimeout(r, ms));
const ident = 'MediaBrowser Client="e2e", Device="ci", DeviceId="ci1", Version="1"';
let token = '';
async function call(path, method = 'GET', body) {
  const r = await fetch(base + path, { method, headers: { Authorization: ident + (token ? `, Token="${token}"` : ''), 'Content-Type': 'application/json' }, body: body && JSON.stringify(body) });
  const t = await r.text(); if (!r.ok) console.log('!', method, path, r.status, t.slice(0, 200));
  try { return JSON.parse(t); } catch { return t; }
}
const problems = [];
const check = (ok, what) => { console.log(ok ? 'PASS' : 'FAIL', what); if (!ok) problems.push(what); };
(async () => {
  for (let i = 0; i < 60; i++) { try { const r = await fetch(base + '/System/Info/Public'); if (r.ok) { console.log(await r.text()); break; } } catch {} await sleep(2000); }
  await sleep(5000);
  await call('/Startup/Configuration', 'POST', { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' });
  await call('/Startup/User'); await call('/Startup/User', 'POST', { Name: 'admin', Password: 'pw12345' });
  await call('/Startup/Complete', 'POST');
  const login = await call('/Users/AuthenticateByName', 'POST', { Username: 'admin', Pw: 'pw12345' });
  token = login.AccessToken;
  console.log('plugins', (await call('/Plugins')).map(p => p.Name + ' ' + p.Version + ' ' + p.Status).join(', '));
  console.log('status', await call('/DoorPip/status'));
  for (const path of ['/web/', '/web/index.html', '/web']) {
    const r = await fetch(base + path, { headers: { 'Accept-Encoding': 'gzip, br' } }); const t = await r.text();
    check(t.includes('DoorPip/client.js'), 'script tag in ' + path + ' (' + r.status + ' ' + r.headers.get('content-encoding') + ' ' + r.headers.get('cache-control') + ' len ' + t.length + ')');
  }
  const js = await fetch(base + '/DoorPip/client.js'); check(js.ok, 'client.js ' + js.status + ' ' + js.headers.get('content-type'));
  await call('/Library/VirtualFolders?name=Movies&collectionType=movies&paths=%2Fmedia&refreshLibrary=true', 'POST', { LibraryOptions: {} });
  let item; for (let i = 0; i < 40 && !item; i++) { await sleep(2000); item = ((await call('/Users/' + login.User.Id + '/Items?Recursive=true&IncludeItemTypes=Movie')).Items || [])[0]; }
  console.log('item', item && item.Name);
  const br = await chromium.launch({ channel: 'chrome', args: ['--autoplay-policy=no-user-gesture-required'] });
  const p = await br.newPage({ viewport: { width: 1280, height: 720 } });
  p.on('console', m => /error/i.test(m.type()) && console.log('console', m.text().slice(0, 300)));
  p.on('pageerror', e => console.log('pageerror', e.message));
  p.on('response', r => /DoorPip/i.test(r.url()) && console.log('net', r.status(), r.url().replace(base, '')));
  const state = () => p.evaluate(() => {
    const h = [...document.querySelectorAll('div')].find(d => d.shadowRoot && d.shadowRoot.querySelector('.box'));
    const v = document.querySelector('video'); const b = h && h.getBoundingClientRect();
    return { loaded: !!window.__doorPip, api: typeof window.ApiClient, token: !!(window.ApiClient && window.ApiClient.accessToken && window.ApiClient.accessToken()),
      hidden: document.hidden, popup: !!h, title: h && h.shadowRoot.querySelector('.title').textContent, img: h && !h.shadowRoot.querySelector('img').hidden,
      box: b && [b.x, b.y, b.width, b.height].map(Math.round), top: b && document.elementFromPoint(b.x + b.width / 2, b.y + b.height / 2) === h,
      parent: h && h.parentNode.tagName, fs: document.fullscreenElement && document.fullscreenElement.tagName, time: v && v.currentTime, url: location.href };
  });
  await p.goto(base + '/web/'); await sleep(6000); await p.screenshot({ path: 'shots/1-login.png' });
  if (await p.locator('#txtManualName').count()) {
    if (!await p.locator('#txtManualName').isVisible()) { await p.locator('.btnManual').click().catch(() => {}); await sleep(1000); }
    await p.locator('#txtManualName').fill('admin'); await p.locator('#txtManualPassword').fill('pw12345');
    await p.locator('#txtManualPassword').press('Enter');
  }
  await sleep(8000); console.log('home', await state()); await p.screenshot({ path: 'shots/2-home.png' });
  console.log('fire', await (await fetch('https://localhost:7443/fire?type=person')).text());
  await sleep(3000); let s = await state(); console.log(s); check(s.popup && s.img, 'person popup on the home page'); await p.screenshot({ path: 'shots/3-popup-home.png' });
  if (item) {
    await p.goto(base + '/web/#/details?id=' + item.Id + '&serverId=' + login.User.ServerId); await sleep(5000);
    await p.locator('.btnPlay:visible').first().click().catch(e => console.log('play', e.message)); await sleep(7000);
    console.log('playing', await state());
    console.log('fire', await (await fetch('https://localhost:7443/fire?type=ring')).text());
    await sleep(3000); s = await state(); console.log(s);
    check(s.time > 0 && s.popup && s.top && s.title === 'Doorbell', 'ring popup on top of the playing video'); await p.screenshot({ path: 'shots/4-popup-video.png' });
    await p.keyboard.press('f'); await sleep(2000); console.log('fullscreen', s = await state());
    check(s.fs && s.popup && s.top, 'popup in full screen'); await p.screenshot({ path: 'shots/5-fullscreen.png' });
  } else { check(false, 'movie found'); }
  await br.close(); console.log(problems.length ? 'PROBLEMS: ' + problems.join('; ') : 'ALL GOOD'); process.exit(problems.length ? 1 : 0);
})().catch(e => { console.error(e); process.exit(1); });
