// ===========================================================================
// ExpertLink service worker (Progressive Web App)
//   - pages (HTML): network first; no connection -> offline page.
//     Pages are NOT cached because they contain personal data.
//   - static files (CSS / JS / fonts / icons, incl. CDN libraries):
//     stale-while-revalidate (served from cache, refreshed in the background)
//   - everything else (AJAX, SignalR, POST, uploads): normal network
// Change VERSION to make every browser download fresh copies.
// ===========================================================================
const VERSION = 'expertlink-v1';
const STATIC_CACHE = VERSION + '-static';
const OFFLINE_URL = '/offline.html';
const PRECACHE = [
    OFFLINE_URL,
    '/images/logo.svg',
    '/icons/icon-192.png',
    '/lib/bootstrap/dist/css/bootstrap.min.css',
];
const CDN_HOSTS = ['cdn.jsdelivr.net', 'cdnjs.cloudflare.com', 'unpkg.com', 'fonts.googleapis.com', 'fonts.gstatic.com'];

self.addEventListener('install', event => {
    event.waitUntil(caches.open(STATIC_CACHE).then(c => c.addAll(PRECACHE)).then(() => self.skipWaiting()));
});

self.addEventListener('activate', event => {
    event.waitUntil(
        caches.keys()
            .then(keys => Promise.all(keys.filter(k => !k.startsWith(VERSION)).map(k => caches.delete(k))))
            .then(() => self.clients.claim()));
});

function isStatic(url) {
    if (url.origin === self.location.origin)
        return /^\/(css|js|lib|images|icons)\//.test(url.pathname) || url.pathname === '/favicon.ico';
    return CDN_HOSTS.includes(url.hostname);
}

self.addEventListener('fetch', event => {
    const req = event.request;
    if (req.method !== 'GET') return;
    const url = new URL(req.url);

    // Page navigation: always try the network, fall back to the offline page
    if (req.mode === 'navigate') {
        event.respondWith(fetch(req).catch(() => caches.match(OFFLINE_URL)));
        return;
    }

    // Static files: answer from cache straight away, update the cache in the background
    if (isStatic(url)) {
        event.respondWith(caches.open(STATIC_CACHE).then(async cache => {
            const cached = await cache.match(req);
            const network = fetch(req).then(res => {
                if (res.ok || res.type === 'opaque') cache.put(req, res.clone());
                return res;
            }).catch(() => cached);
            return cached || network;
        }));
    }
});
