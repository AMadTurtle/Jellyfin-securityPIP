// Probe the released 0.2: does the camera picture load inside real Jellyfin, and do open popup
// connections hold up a Jellyfin shutdown?
const { chromium } = require('playwright');
const { execSync } = require('child_process');
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
const base = 'http://localhost:8096', fake = 'https://localhost:7443';
const ident = 'MediaBrowser Client="e2e", Device="ci", DeviceId="ci1", Version="1"';
const sleep = ms => new Promise(r => setTimeout(r, ms));
let token = '';
async function call(path, method = 'GET', body) {
  const r = await fetch(base + path, { method, headers: { Authorization: ident + (token ? `, Token="${token}"` : ''), 'Content-Type': 'application/json' }, body: body && JSON.stringify(body) });
  const t = await r.text(); try { return JSON.parse(t); } catch { return t; }
}
const ready = async () => { for (let i = 0; i < 90; i++) { try { if ((await fetch(base + '/System/Info/Public')).ok) { return; } } catch {} await sleep(1000); } };
const timeStop = label => { const t = Date.now(); execSync('docker stop -t 60 jf'); console.log('RESULT', label, 'docker stop took', ((Date.now() - t) / 1000).toFixed(1), 's'); };
(async () => {
  await ready(); await sleep(5000);
  await call('/Startup/Configuration', 'POST', { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' });
  await call('/Startup/User'); await call('/Startup/User', 'POST', { Name: 'admin', Password: 'pw12345' });
  await call('/Startup/Complete', 'POST');
  token = (await call('/Users/AuthenticateByName', 'POST', { Username: 'admin', Pw: 'pw12345' })).AccessToken;
  const html = await (await fetch(base + '/web/')).text();
  console.log('RESULT CSP meta in index.html:', /content-security-policy/i.test(html));
  const br = await chromium.launch({ channel: 'chrome' });
  const p = await br.newPage({ viewport: { width: 1280, height: 720 } });
  const csp = []; p.on('console', m => /Content Security Policy|Refused/i.test(m.text()) && csp.push(m.text().slice(0, 200)));
  await p.goto(base + '/web/'); await sleep(6000);
  if (!await p.locator('#txtManualName').isVisible()) { await p.locator('.btnManual').click().catch(() => {}); await sleep(1000); }
  await p.locator('#txtManualName').fill('admin'); await p.locator('#txtManualPassword').fill('pw12345'); await p.locator('#txtManualPassword').press('Enter');
  await sleep(8000);
  await fetch(fake + '/fire?type=person'); await sleep(3500);
  console.log('RESULT picture', JSON.stringify(await p.evaluate(() => {
    const h = [...document.querySelectorAll('div')].find(d => d.shadowRoot && d.shadowRoot.querySelector('.box'));
    const i = h && h.shadowRoot.querySelector('img'); return { popup: !!h, loaded: !!(i && i.complete && i.naturalWidth > 0), size: i && [i.naturalWidth, i.naturalHeight] };
  })), 'CSP messages:', JSON.stringify(csp));
  // Leave the browser tab open (it holds one waiting request), and add two more, as three open tabs would.
  for (let i = 0; i < 2; i++) { fetch(base + '/DoorPip/alert?after=x', { headers: { Authorization: `${ident}, Token="${token}"` } }).catch(() => {}); }
  await sleep(1500);
  timeStop('with Jellyfin tabs open:');
  await br.close();
  execSync('docker start jf'); await ready(); await sleep(8000);
  timeStop('with no tabs open:');
  execSync('docker start jf'); await ready(); await sleep(5000);
  process.exit(0);
})().catch(e => { console.error(e); process.exit(1); });
