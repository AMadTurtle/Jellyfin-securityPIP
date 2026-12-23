// Stand-ins for the UniFi console (cameras, snapshots, the event WebSocket) and for PiPup on a TV (port 7979).
const http = require('http'), https = require('https'), fs = require('fs'), { WebSocketServer } = require('ws');
const cameras = [{ id: 'cam1', name: 'Front Door' }, { id: 'cam2', name: 'Back Yard' }];
const tv = [];
const send = (s, type, body) => { s.setHeader('content-type', type); s.end(body); };
const unifi = https.createServer({ key: fs.readFileSync('key.pem'), cert: fs.readFileSync('cert.pem') }, (q, s) => {
  const u = new URL(q.url, 'https://x');
  console.log(q.method, u.pathname);
  if (u.pathname.endsWith('/cameras')) { return send(s, 'application/json', JSON.stringify(cameras)); }
  if (u.pathname.endsWith('/snapshot')) { return send(s, 'image/jpeg', fs.readFileSync('snap.jpg')); }
  if (u.pathname === '/fire') {
    const type = u.searchParams.get('type');
    const item = { id: 'e' + Date.now() + Math.random().toString(16).slice(2, 6), modelKey: 'event', start: Date.now(),
      type: type === 'ring' || type === 'motion' ? type : 'smartDetectZone', device: u.searchParams.get('camera') || 'cam1' };
    if (type !== 'ring' && type !== 'motion') { item.smartDetectTypes = [type]; }
    wss.clients.forEach(c => c.send(JSON.stringify({ type: 'add', item })));
    return s.end('sent to ' + wss.clients.size);
  }
  if (u.pathname === '/rename') { cameras[0].name = u.searchParams.get('name'); return s.end('ok'); }
  if (u.pathname === '/tv') { return send(s, 'application/json', JSON.stringify(tv)); }
  s.writeHead(404).end();
});
const wss = new WebSocketServer({ server: unifi });
wss.on('connection', (c, q) => console.log('ws', q.url, q.headers['x-api-key']));
unifi.listen(7443);
http.createServer((q, s) => {
  let bytes = 0;
  q.on('data', c => { bytes += c.length; });
  q.on('end', () => {
    tv.push({ method: q.method, path: q.url, type: (q.headers['content-type'] || '').split(';')[0], bytes });
    console.log('tv', q.method, q.url, bytes);
    s.end('ok');
  });
}).listen(7979);
