// Service worker de la webapp SC Panel. Il ne garde rien en cache : le panneau a toujours
// besoin du PC. Il sert seulement une page d'attente quand le PC ne répond pas.
self.addEventListener('install', () => self.skipWaiting());
self.addEventListener('activate', e => e.waitUntil(self.clients.claim()));

const OFFLINE = `<!doctype html><html lang="fr"><head><meta charset="utf-8">
<meta name="viewport" content="width=device-width,initial-scale=1"><title>SC Panel</title>
<style>body{margin:0;min-height:100vh;display:flex;flex-direction:column;align-items:center;justify-content:center;gap:18px;
background:#0a0e13;color:#d7e3ee;font:18px system-ui,sans-serif;text-align:center;padding:20px;box-sizing:border-box}
b{color:#3fc8f4;letter-spacing:.08em}small{color:#8fa1b3;max-width:30em}
button{min-height:48px;padding:0 22px;border-radius:8px;border:1px solid #3fc8f4;background:#101820;color:#3fc8f4;font:inherit}</style></head>
<body><b>SC PANEL</b><div>Le PC ne répond pas.</div>
<small>Lance SC Panel sur le PC (Lancer.bat) et vérifie que la tablette est sur le même réseau.</small>
<button onclick="location.reload()">Réessayer</button></body></html>`;

self.addEventListener('fetch', e => {
  if (e.request.mode !== 'navigate') return;
  e.respondWith(fetch(e.request).catch(() => new Response(OFFLINE, { headers: { 'Content-Type': 'text/html; charset=utf-8' } })));
});
