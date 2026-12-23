// Runs DoorPip on a real Jellyfin with fake UniFi and TV devices, and checks what a viewer would see.
const { chromium } = require('playwright');
const { execSync } = require('child_process');
process.env.NODE_TLS_REJECT_UNAUTHORIZED = '0';
// Setup calls use HTTP. The viewer uses Jellyfin's own HTTPS, with its self-signed certificate.
const base = 'http://localhost:8096', web = 'https://localhost:8920', fake = 'https://localhost:7443';
const pluginConfig = '/Plugins/7c0d3f5e-2b5a-4b0e-9a61-5d4e8f1c9b27/Configuration';
const ident = 'MediaBrowser Client="e2e", Device="ci", DeviceId="ci1", Version="1"';
const sleep = ms => new Promise(r => setTimeout(r, ms));
let token = '';
async function call(path, method = 'GET', body) {
  const r = await fetch(base + path, { method, headers: { Authorization: ident + (token ? `, Token="${token}"` : ''), 'Content-Type': 'application/json' }, body: body && JSON.stringify(body) });
  const t = await r.text(); if (!r.ok) { console.log('!', method, path, r.status, t.slice(0, 200)); }
  try { return JSON.parse(t); } catch { return t; }
}
const problems = [];
const check = (ok, what, detail) => { console.log(ok ? 'PASS' : 'FAIL', what, detail === undefined ? '' : JSON.stringify(detail)); if (!ok) { problems.push(what); } };
const fire = async (type, camera = 'cam1') => console.log('fire', type, camera, await (await fetch(`${fake}/fire?type=${type}&camera=${camera}`)).text());
const until = async (test, ms) => { const end = Date.now() + ms; let v; while (Date.now() < end) { if ((v = await test())) { return v; } await sleep(250); } return v; };

(async () => {
  for (let i = 0; i < 60; i++) { try { const r = await fetch(base + '/System/Info/Public'); if (r.ok) { console.log(await r.text()); break; } } catch {} await sleep(2000); }
  await sleep(5000);
  await call('/Startup/Configuration', 'POST', { UICulture: 'en-US', MetadataCountryCode: 'US', PreferredMetadataLanguage: 'en' });
  await call('/Startup/User'); await call('/Startup/User', 'POST', { Name: 'admin', Password: 'pw12345' });
  await call('/Startup/Complete', 'POST');
  const login = await call('/Users/AuthenticateByName', 'POST', { Username: 'admin', Pw: 'pw12345' });
  token = login.AccessToken;

  // Turn on Jellyfin's own HTTPS, as in Dashboard > Networking, and restart so it takes effect.
  const httpsUp = async () => { try { return (await fetch(web + '/System/Info/Public')).ok; } catch { return false; } };
  const network = await call('/System/Configuration/network');
  await call('/System/Configuration/network', 'POST', { ...network, EnableHttps: true, RequireHttps: false, CertificatePath: '/config/jellyfin.pfx', CertificatePassword: '', InternalHttpsPort: 8920 });
  execSync('docker restart jf');
  await sleep(3000);
  for (let i = 0; i < 60; i++) { try { if ((await fetch(base + '/System/Info/Public')).ok) { break; } } catch {} await sleep(2000); }
  await until(httpsUp, 30000);
  if (!await httpsUp()) {
    console.log(execSync("docker logs jf 2>&1 | grep -iE 'https|certificate|kestrel|listen|8920' | tail -20").toString());
  }
  check(await httpsUp(), 'Jellyfin serves HTTPS itself on port 8920');
  console.log('plugins', (await call('/Plugins')).map(p => p.Name + ' ' + p.Version + ' ' + p.Status).join(', '));
  check((await until(async () => (await call('/DoorPip/status')).state === 'Connected', 20000)), 'connected to the console');
  for (const url of [base + '/web/', base + '/web/index.html', web + '/web/']) {
    let t = '';
    try { t = await (await fetch(url, { headers: { 'Accept-Encoding': 'gzip, br' } })).text(); } catch (e) { t = String(e); }
    check(t.includes('DoorPip/client.js'), 'script added to ' + url);
  }
  await call('/Library/VirtualFolders?name=Movies&collectionType=movies&paths=%2Fmedia&refreshLibrary=true', 'POST', { LibraryOptions: {} });
  // A runner can be slow to index the test movie, so wait up to three minutes and ask for a rescan along the way.
  let item;
  for (let i = 0; i < 90 && !item; i++) {
    await sleep(2000);
    if (i === 15 || i === 45) { await call('/Library/Refresh', 'POST'); }
    item = ((await call('/Users/' + login.User.Id + '/Items?Recursive=true&IncludeItemTypes=Movie')).Items || [])[0];
  }
  if (!item) { console.log('library', JSON.stringify(await call('/Library/VirtualFolders')).slice(0, 400)); }

  const br = await chromium.launch({ channel: 'chrome', args: ['--autoplay-policy=no-user-gesture-required'] });
  const p = await br.newPage({ viewport: { width: 1280, height: 720 }, ignoreHTTPSErrors: true });
  p.on('pageerror', e => console.log('pageerror', e.message));
  const state = () => p.evaluate(() => {
    const h = [...document.querySelectorAll('div')].find(d => d.shadowRoot && d.shadowRoot.querySelector('.box'));
    const v = document.querySelector('video'); const b = h && h.getBoundingClientRect();
    return { popup: !!h, title: h && h.shadowRoot.querySelector('.title').textContent, camera: h && h.shadowRoot.querySelector('.camera').textContent,
      img: h && !h.shadowRoot.querySelector('img').hidden, box: b && [b.x, b.y, b.width, b.height].map(Math.round),
      inside: h && (!document.fullscreenElement || document.fullscreenElement.contains(h) || h.matches(':popover-open')),
      fs: document.fullscreenElement && document.fullscreenElement.tagName, time: v && v.currentTime, paused: v ? v.paused : null };
  });
  await p.goto(web + '/web/'); await sleep(6000);
  console.log('viewer page', JSON.stringify(await p.evaluate(() => ({ url: location.origin, protocol: performance.getEntriesByType('navigation')[0].nextHopProtocol, script: !!window.__doorPip }))));
  if (await p.locator('#txtManualName').count()) {
    if (!await p.locator('#txtManualName').isVisible()) { await p.locator('.btnManual').click().catch(() => {}); await sleep(1000); }
    await p.locator('#txtManualName').fill('admin'); await p.locator('#txtManualPassword').fill('pw12345');
    await p.locator('#txtManualPassword').press('Enter');
  }
  await sleep(8000);

  await fire('person'); await sleep(3000);
  let s = await state();
  check(s.popup && s.img && s.title === 'Person detected' && s.camera === 'Front Door', 'person popup in the browser', s);
  const tv = await (await fetch(fake + '/tv')).json();
  check(tv.some(t => t.path === '/notify' && t.type === 'multipart/form-data' && t.bytes > 1000), 'picture sent to the TV at "http://localhost" on port 7979', tv);
  await p.screenshot({ path: 'shots/1-popup.png' });

  await fire('person', 'cam2'); await sleep(1500);
  let st = await call('/DoorPip/status');
  check(/Back Yard/.test(st.lastEvent) && /not shown/.test(st.lastEvent) && /ticked/.test(st.lastEvent), 'settings page says why an unticked camera gave no popup', st.lastEvent);

  await fire('license_plate'); await sleep(2500);
  s = await state(); check(s.title === 'Vehicle detected', 'license plate counts as a vehicle', s.title);
  st = await call('/DoorPip/status');
  check(/^Vehicle on Front Door/.test(st.recentEvents[0]) && st.recentEvents.some(e => /Back Yard/.test(e) && /ticked/.test(e)),
    "a newer event on one camera doesn't hide another camera's outcome", st.recentEvents);

  // Third-party cameras only send plain motion, exactly like the log from a real ONVIF camera.
  await fire('motion'); await sleep(2500);
  s = await state(); check(s.title === 'Motion detected' && s.camera === 'Front Door', 'plain motion makes a popup when Any motion is on', s.title);

  await fetch(fake + '/rename?name=Porch');
  await call('/DoorPip/cameras');
  const config = await call(pluginConfig);
  check((await fetch(`${base}/DoorPip/hook/wrong/cam1`, { method: 'POST' })).status === 404, 'webhook with a wrong secret is refused');
  check((await fetch(`${base}/DoorPip/hook/${config.WebhookSecret}/cam1`, { method: 'POST' })).status === 204, 'webhook accepted');
  await sleep(2500);
  s = await state(); check(s.title === 'Doorbell' && s.camera === 'Porch', 'webhook ring shows the renamed camera', s);

  if (item) {
    await p.goto(web + '/web/#/details?id=' + item.Id + '&serverId=' + login.User.ServerId); await sleep(5000);
    await p.locator('.btnPlay:visible').first().click().catch(e => console.log('play', e.message)); await sleep(7000);
    await fire('person'); await sleep(3000);
    s = await state(); check(s.time > 0 && s.popup && s.inside, 'popup over the playing movie', s);
    check(s.paused === false, "a person popup doesn't pause the movie", s.paused);
    await p.keyboard.press('f'); await sleep(2000);
    s = await state(); check(s.fs === 'HTML' && s.popup && s.inside, "popup in Jellyfin's full screen", s);
    await p.screenshot({ path: 'shots/2-jellyfin-fullscreen.png' });
    await p.evaluate(() => document.exitFullscreen()); await sleep(1000);
    await p.evaluate(() => document.querySelector('video').requestFullscreen()); await sleep(1500);
    s = await state(); check(s.fs === 'VIDEO' && s.popup && s.inside && s.box[2] > 200, 'popup stays visible when the video itself goes full screen', s);
    await fire('person'); await sleep(3000);
    s = await state(); check(s.fs === 'VIDEO' && s.popup && s.inside && s.box[2] > 200, 'new popup over a full-screen video', s);
    await p.screenshot({ path: 'shots/3-video-fullscreen.png' });

    // Snoozing: only this browser, and rings still get through.
    await p.evaluate(() => document.exitFullscreen()); await sleep(1000);
    await p.locator('button[data-camera="15"]').click(); await sleep(500);
    s = await state(); check(!s.popup, 'Snooze camera closes the popup', s);
    await fire('person'); await sleep(2500);
    s = await state(); check(!s.popup, 'a snoozed camera shows no popup', s);
    await sleep(4000); await fire('ring'); await sleep(2500);
    s = await state(); check(s.popup && s.title === 'Doorbell', 'a ring still shows while the camera is snoozed', s);
    check(s.paused === true, 'the ring paused the movie', s.paused);
    await p.locator('button[data-all="60"]').click(); await sleep(500);
    await call(pluginConfig).then(c => call(pluginConfig, 'POST', { ...c, CameraIds: ['cam1', 'cam2'] })); await sleep(1000);
    await fire('person', 'cam2'); await sleep(2500);
    s = await state(); check(!s.popup, 'Pause all hides other cameras too', s);
    const quiet = await p.evaluate(() => JSON.parse(localStorage.getItem('doorpip.quiet')));
    check(quiet.all > Date.now() && quiet.cameras.cam1 > Date.now() && quiet.names.cam1 === 'Porch', 'snoozes are kept in this browser', quiet);
    await call(pluginConfig).then(c => call(pluginConfig, 'POST', { ...c, CameraIds: ['cam1'] }));
  } else { check(false, 'movie found'); }
  await br.close(); await sleep(2000);

  const good = await call(pluginConfig);
  await call(pluginConfig, 'POST', { ...good, ProtectHost: 'localhost:9' });
  check(await until(async () => (await call('/DoorPip/status')).state.startsWith('Disconnected'), 15000), 'wrong console address shows as disconnected');
  await sleep(15000);
  await call(pluginConfig, 'POST', good);
  const start = Date.now();
  await until(async () => (await call('/DoorPip/status')).state === 'Connected', 40000);
  const took = Date.now() - start;
  check(took < 5000, 'reconnects soon after the address is fixed', took + ' ms');

  // Each open Jellyfin tab keeps a request waiting for the next popup. Stopping Jellyfin must not wait for them.
  for (let i = 0; i < 3; i++) { fetch(base + '/DoorPip/alert?after=x', { headers: { Authorization: `${ident}, Token="${token}"` } }).catch(() => {}); }
  await sleep(1500);
  const stopStart = Date.now();
  execSync('docker stop -t 60 jf');
  check(Date.now() - stopStart < 5000, 'Jellyfin stops quickly with tabs open', (Date.now() - stopStart) + ' ms');

  console.log(problems.length ? 'PROBLEMS: ' + problems.join('; ') : 'ALL GOOD');
  process.exit(problems.length ? 1 : 0);
})().catch(e => { console.error(e); process.exit(1); });
