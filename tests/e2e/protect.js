// A stand-in for the UniFi console: cameras, snapshots and the event WebSocket.
const https = require('https'), fs = require('fs'), { WebSocketServer } = require('ws');
const server = https.createServer({ key: fs.readFileSync('key.pem'), cert: fs.readFileSync('cert.pem') }, (q, s) => {
  console.log(q.method, q.url);
  if (q.url.endsWith('/cameras')) { s.setHeader('content-type', 'application/json'); return s.end('[{"id":"cam1","name":"Front Door"}]'); }
  if (q.url.includes('/snapshot')) { s.setHeader('content-type', 'image/jpeg'); return s.end(fs.readFileSync('snap.jpg')); }
  if (q.url.startsWith('/fire')) {
    const id = 'e' + Date.now();
    const type = new URL(q.url, 'https://x').searchParams.get('type');
    const item = { id, modelKey: 'event', type: type === 'ring' ? 'ring' : 'smartDetectZone', start: Date.now(), device: 'cam1' };
    if (type !== 'ring') { item.smartDetectTypes = ['person']; }
    wss.clients.forEach(c => c.send(JSON.stringify({ type: 'add', item })));
    return s.end('sent to ' + wss.clients.size);
  }
  s.writeHead(404).end();
});
const wss = new WebSocketServer({ server });
wss.on('connection', (c, q) => console.log('ws', q.url, q.headers['x-api-key']));
server.listen(7443);
