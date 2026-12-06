// ===========================================================================
// Progressive Web App: register the service worker, "Install app" banner,
// iPhone instructions (Safari has no install prompt), online / offline toasts.
// ===========================================================================
(function () {
    'use strict';
    if ('serviceWorker' in navigator) {
        window.addEventListener('load', () => {
            navigator.serviceWorker.register('/sw.js').catch(err => console.warn('Service worker registration failed', err));
        });
    }

    const banner = document.getElementById('installBanner');
    const installBtn = document.getElementById('installBtn');
    const footerBtn = document.getElementById('installFooter');
    const standalone = window.matchMedia('(display-mode: standalone)').matches || navigator.standalone === true;
    const DISMISS_KEY = 'pwa-dismissed';
    let deferred = null;

    function dismissedRecently() {
        try { return Date.now() - (+localStorage.getItem(DISMISS_KEY) || 0) < 7 * 24 * 3600 * 1000; } catch { return false; }
    }
    function showBanner(text) {
        if (!banner || standalone || dismissedRecently()) return;
        if (text) document.getElementById('installText').innerHTML = text;
        banner.classList.remove('d-none');
    }
    function hideBanner(remember) {
        banner?.classList.add('d-none');
        if (remember) { try { localStorage.setItem(DISMISS_KEY, Date.now()); } catch { } }
    }

    // Chrome / Edge / Android: the browser tells us the app can be installed
    window.addEventListener('beforeinstallprompt', e => {
        e.preventDefault();
        deferred = e;
        footerBtn?.classList.remove('d-none');
        showBanner();
    });
    async function install() {
        if (!deferred) return;
        deferred.prompt();
        const choice = await deferred.userChoice;
        deferred = null;
        hideBanner(choice.outcome !== 'accepted');
        footerBtn?.classList.add('d-none');
    }
    installBtn?.addEventListener('click', install);
    footerBtn?.addEventListener('click', install);
    document.getElementById('installClose')?.addEventListener('click', () => hideBanner(true));

    window.addEventListener('appinstalled', () => {
        hideBanner(false);
        footerBtn?.classList.add('d-none');
        window.app?.toast('ExpertLink was installed. Open it from your home screen!', { type: 'success', icon: 'bi-phone' });
    });

    // iPhone / iPad Safari: no install prompt, so explain the manual steps once
    const iOS = /iphone|ipad|ipod/i.test(navigator.userAgent) && !window.MSStream;
    if (iOS && !standalone) {
        if (installBtn) installBtn.classList.add('d-none');
        setTimeout(() => showBanner('Install ExpertLink: tap <i class="bi bi-box-arrow-up"></i> <b>Share</b>, then <b>Add to Home Screen</b>.'), 1500);
    }

    // Mobile drawer open: hide the bottom bar and floating bars behind it
    const drawer = document.getElementById('mainNav');
    drawer?.addEventListener('show.bs.offcanvas', () => document.body.classList.add('drawer-open'));
    drawer?.addEventListener('hidden.bs.offcanvas', () => document.body.classList.remove('drawer-open'));

    // Connection status
    window.addEventListener('offline', () => window.app?.toast('You are offline. Some features will not work until you reconnect.', { type: 'warning', icon: 'bi-wifi-off' }));
    window.addEventListener('online', () => window.app?.toast('Back online.', { type: 'success', icon: 'bi-wifi' }));
})();
