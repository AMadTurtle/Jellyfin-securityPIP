/* DoorPip: shows the camera in a corner of Jellyfin when someone is at the door. */
(function () {
    'use strict';
    if (window.__doorPip) { return; }
    window.__doorPip = true;

    // A full-screen <video> (or similar) can't hold the popup. A popover is drawn in the browser's top layer, above it.
    const canPopover = typeof HTMLElement.prototype.showPopover === 'function';
    const cannotHold = /^(VIDEO|AUDIO|IMG|IFRAME|CANVAS|OBJECT|EMBED)$/;

    const ACCENTS = { Ring: '#f5b301', Person: '#4aa8ff', Package: '#2dd4bf', Vehicle: '#a78bfa', Animal: '#4ade80', Motion: '#8b93a7' };

    let lastId = '';
    let popup = null;

    // Snoozes and pauses belong to this browser only, and doorbell rings always get through.
    // DoorPip's settings page reads the same key to list them and resume early.
    const QUIET = 'doorpip.quiet';

    // Kept in memory too, for browsers that block storage: there a snooze lasts until the page reloads.
    let memory = { all: 0, cameras: {}, names: {} };

    function quiet() {
        try {
            const q = JSON.parse(localStorage.getItem(QUIET)) || {};
            return { all: q.all || 0, cameras: q.cameras || {}, names: q.names || {} };
        } catch (e) {
            return JSON.parse(JSON.stringify(memory));
        }
    }

    function saveQuiet(q) {
        const now = Date.now();
        Object.keys(q.cameras).forEach(id => {
            if (q.cameras[id] <= now) { delete q.cameras[id]; delete q.names[id]; }
        });
        try { localStorage.setItem(QUIET, JSON.stringify(q)); } catch (e) { /* storage blocked */ }
        memory = q;
    }

    function isQuiet(alert) {
        if (alert.kind === 'Ring') { return false; }
        const q = quiet();
        const now = Date.now();
        return q.all > now || (q.cameras[alert.cameraId] || 0) > now;
    }

    const sleep = ms => new Promise(resolve => setTimeout(resolve, ms));

    function api() {
        const client = window.ApiClient;
        return client && client.accessToken && client.accessToken() ? client : null;
    }

    function request(path, options) {
        const client = api();
        if (!client) { return Promise.reject(new Error('signed out')); }
        const init = Object.assign({ cache: 'no-store' }, options);
        init.headers = Object.assign({ Authorization: 'MediaBrowser Token="' + client.accessToken() + '"' }, init.headers);
        return fetch(client.getUrl('DoorPip/' + path), init);
    }

    class Popup {
        constructor(alert) {
            this.closed = false;
            this.cameraId = alert.cameraId;
            this.host = document.createElement('div');
            // Inline styles override the browser's own popover look (centred, bordered, with a background).
            Object.assign(this.host.style, {
                position: 'fixed', zIndex: '2147483000', pointerEvents: 'none', margin: '0', padding: '0',
                border: '0', background: 'transparent', overflow: 'visible', height: 'auto', maxWidth: 'none', maxHeight: 'none'
            });
            // A shadow root keeps Jellyfin's styles out, and keeps its player from finding our <video>.
            const root = this.host.attachShadow({ mode: 'open' });
            root.innerHTML = `<style>
                .box { --accent: #8b93a7; position: relative; pointer-events: auto; overflow: hidden; border-radius: 16px;
                       background: #0f1115; color: #f4f5f7; font: 500 14px/1.35 system-ui, -apple-system, "Segoe UI", sans-serif;
                       border: 1px solid rgba(255,255,255,.10);
                       box-shadow: 0 0 0 1px color-mix(in srgb, var(--accent) 35%, transparent), 0 1px 2px rgba(0,0,0,.45),
                                   0 12px 28px rgba(0,0,0,.45), 0 32px 72px rgba(0,0,0,.40);
                       animation: in .32s cubic-bezier(.2,.8,.2,1); transition: opacity .18s ease, transform .18s ease; }
                .box.leaving { opacity: 0; transform: translateY(-6px) scale(.98); }
                .box::before { content: ""; position: absolute; inset: 0 0 auto; height: 3px; z-index: 2;
                               background: linear-gradient(90deg, var(--accent), color-mix(in srgb, var(--accent) 30%, transparent)); }
                .view { position: relative; aspect-ratio: 16/9; background: #05060a; }
                .view::after { content: ""; position: absolute; inset: 0; pointer-events: none;
                               background: linear-gradient(180deg, rgba(0,0,0,.45) 0%, transparent 28%, transparent 78%, rgba(0,0,0,.25) 100%); }
                img, video { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: contain; }
                [hidden] { display: none !important; }
                .badge { position: absolute; top: 12px; left: 12px; z-index: 1; display: inline-flex; align-items: center; gap: 8px;
                         padding: 5px 11px 5px 9px; border-radius: 999px; background: rgba(15,17,21,.62);
                         backdrop-filter: blur(10px); -webkit-backdrop-filter: blur(10px);
                         border: 1px solid rgba(255,255,255,.12); font-weight: 600; font-size: 13px; letter-spacing: .01em; }
                .dot { width: 8px; height: 8px; border-radius: 50%; background: var(--accent);
                       box-shadow: 0 0 0 0 color-mix(in srgb, var(--accent) 70%, transparent); animation: pulse 1.6s ease-out infinite; }
                .bar { display: flex; align-items: center; gap: 10px; padding: 11px 12px 9px 14px; }
                .text { flex: 1; min-width: 0; display: flex; flex-direction: column; }
                .camera { font-weight: 600; font-size: 15px; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                .when { font-size: 12px; color: rgba(244,245,247,.55); }
                button { all: unset; cursor: pointer; }
                .close { display: grid; place-items: center; width: 28px; height: 28px; border-radius: 50%; font-size: 18px; line-height: 1;
                         color: rgba(244,245,247,.75); background: rgba(255,255,255,.06); transition: background .15s, color .15s; }
                .close:hover { background: rgba(255,255,255,.16); color: #fff; }
                .actions { display: flex; flex-wrap: wrap; gap: 6px 14px; padding: 0 12px 12px 14px; font-size: 12px; }
                .group { display: flex; align-items: center; gap: 4px; }
                .group span { color: rgba(244,245,247,.55); margin-right: 4px; }
                .actions button { padding: 4px 10px; border-radius: 8px; background: rgba(255,255,255,.07);
                                  border: 1px solid rgba(255,255,255,.08); transition: background .15s, border-color .15s; }
                .actions button:hover { background: rgba(255,255,255,.15); border-color: rgba(255,255,255,.18); }
                @keyframes in { from { opacity: 0; transform: translateY(-10px) scale(.97); } }
                @keyframes pulse { 70% { box-shadow: 0 0 0 7px transparent; } 100% { box-shadow: 0 0 0 0 transparent; } }
                @media (prefers-reduced-motion: reduce) { .box, .dot { animation: none; } .box { transition: none; } }
                </style>
                <div class="box" role="status"><div class="view"><img alt="" hidden><video muted autoplay playsinline hidden></video>
                <div class="badge"><span class="dot"></span><span class="title"></span></div></div>
                <div class="bar"><div class="text"><span class="camera"></span><span class="when">Just now</span></div>
                <button type="button" class="close" tabindex="-1" aria-label="Close">&times;</button></div>
                <div class="actions"><div class="group"><span>Snooze camera</span>
                <button type="button" tabindex="-1" data-camera="15">15 min</button><button type="button" tabindex="-1" data-camera="60">1 hr</button></div>
                <div class="group"><span>Pause all</span>
                <button type="button" tabindex="-1" data-all="60">1 hr</button><button type="button" tabindex="-1" data-all="240">4 hr</button></div></div></div>`;
            this.img = root.querySelector('img');
            this.video = root.querySelector('video');
            this.video.muted = true;
            this.title = root.querySelector('.title');
            this.camera = root.querySelector('.camera');
            this.box = root.querySelector('.box');
            root.querySelector('button[aria-label=Close]').addEventListener('click', () => this.close());
            root.querySelectorAll('[data-camera]').forEach(b => b.addEventListener('click', () => {
                const q = quiet();
                q.cameras[this.cameraId] = Date.now() + Number(b.dataset.camera) * 60000;
                q.names[this.cameraId] = this.camera.textContent;
                saveQuiet(q);
                this.close();
            }));
            root.querySelectorAll('[data-all]').forEach(b => b.addEventListener('click', () => {
                const q = quiet();
                q.all = Date.now() + Number(b.dataset.all) * 60000;
                saveQuiet(q);
                this.close();
            }));
            this.attach = () => {
                const full = document.fullscreenElement;
                const overVideo = canPopover && full && cannotHold.test(full.tagName);
                const popped = canPopover && this.host.matches(':popover-open');
                if (popped) { this.host.hidePopover(); }
                if (overVideo) {
                    // Showing it again puts it above the element that has just gone full screen.
                    // There the browser sends clicks to the video, so the popup closes itself on time instead.
                    this.host.popover = 'manual';
                    this.moveTo(document.body);
                    this.host.showPopover();
                } else {
                    // Inside the full-screen element it is drawn on top and its close button works.
                    this.host.removeAttribute('popover');
                    this.moveTo(full || document.body);
                }
            };
            document.addEventListener('fullscreenchange', this.attach);
            this.update(alert);
            this.attach();
            this.pictures();
            if (alert.live) { this.live().catch(() => this.stopVideo()); }
        }

        moveTo(parent) {
            if (this.host.parentNode === parent) { return; }
            parent.appendChild(this.host);
            // Moving a <video> pauses it, so live video is started again.
            if (this.video.srcObject) { this.video.play().catch(() => {}); }
        }

        update(alert) {
            this.id = alert.id;
            this.title.textContent = alert.title;
            this.camera.textContent = alert.cameraName;
            // Each kind of event has its own colour: the badge dot, the stripe along the top and the edge glow.
            this.box.style.setProperty('--accent', ACCENTS[alert.kind] || ACCENTS.Motion);
            const top = alert.corner < 2;
            const right = alert.corner % 2 === 0;
            const style = this.host.style;
            style.width = 'max(220px, ' + alert.widthPercent + 'vw)';
            // Every side is set, because a popover would otherwise fill the screen.
            style.top = top ? '3vh' : 'auto';
            style.bottom = top ? 'auto' : '12vh';
            style.right = right ? '2vw' : 'auto';
            style.left = right ? 'auto' : '2vw';
            clearTimeout(this.timer);
            this.timer = setTimeout(() => this.close(), alert.secondsLeft * 1000);
        }

        // Pictures come first because they are instant, and stay if live video can't start.
        async pictures() {
            while (!this.closed && this.video.hidden) {
                try {
                    const response = await request('alert/' + this.id + '/snapshot');
                    if (response.ok) {
                        const url = URL.createObjectURL(await response.blob());
                        if (this.closed) { URL.revokeObjectURL(url); return; }
                        const old = this.img.src;
                        this.img.src = url;
                        this.img.hidden = false;
                        if (old) { URL.revokeObjectURL(old); }
                    }
                } catch (e) { /* try again */ }
                await sleep(1000);
            }
        }

        async live() {
            const pc = this.pc = new RTCPeerConnection();
            pc.addTransceiver('video', { direction: 'recvonly' });
            pc.addEventListener('track', e => {
                this.video.srcObject = e.streams[0] || new MediaStream([e.track]);
                this.video.play().catch(() => {});
            });
            pc.addEventListener('connectionstatechange', () => {
                if (pc.connectionState === 'failed' && !this.closed) { this.stopVideo(); }
            });
            this.video.addEventListener('playing', () => { this.video.hidden = false; this.img.hidden = true; });
            await pc.setLocalDescription(await pc.createOffer());
            for (let i = 0; i < 10 && pc.iceGatheringState !== 'complete'; i++) { await sleep(100); }
            const response = await request('alert/' + this.id + '/webrtc', {
                method: 'POST',
                headers: { 'Content-Type': 'application/sdp' },
                body: pc.localDescription.sdp
            });
            if (!response.ok) { throw new Error('no video'); }
            const sdp = await response.text();
            if (!this.closed) { await pc.setRemoteDescription({ type: 'answer', sdp }); }
        }

        stopVideo() {
            if (this.pc) { this.pc.close(); this.pc = null; }
            const wasShowing = !this.video.hidden;
            this.video.hidden = true;
            this.video.srcObject = null;
            if (wasShowing && !this.closed) { this.pictures(); }
        }

        close() {
            if (this.closed) { return; }
            this.closed = true;
            clearTimeout(this.timer);
            document.removeEventListener('fullscreenchange', this.attach);
            this.stopVideo();
            if (popup === this) { popup = null; }
            // Fade out, then remove. The fade is skipped where motion is reduced.
            const reduce = window.matchMedia && window.matchMedia('(prefers-reduced-motion: reduce)').matches;
            this.box.classList.add('leaving');
            setTimeout(() => {
                if (this.img.src) { URL.revokeObjectURL(this.img.src); }
                this.host.remove();
            }, reduce ? 0 : 180);
        }
    }

    // Pauses Jellyfin's own video and music. The popup's video lives in its shadow root, so it isn't touched.
    function pausePlayback() {
        document.querySelectorAll('video, audio').forEach(media => {
            if (!media.paused) { media.pause(); }
        });
    }

    function show(alert) {
        if (alert.pause) { pausePlayback(); }
        if (isQuiet(alert)) { return; }
        // A ring on the camera already showing keeps the video running and updates the label.
        if (popup && popup.cameraId === alert.cameraId) { popup.update(alert); return; }
        if (popup) { popup.close(); }
        popup = new Popup(alert);
    }

    async function run() {
        for (;;) {
            if (!api() || document.hidden) { await sleep(1000); continue; }
            try {
                const response = await request('alert?after=' + encodeURIComponent(lastId));
                if (response.status === 200) {
                    const alert = await response.json();
                    lastId = alert.id;
                    show(alert);
                } else if (response.status === 403) {
                    await sleep(60000);
                } else if (response.status !== 204) {
                    await sleep(10000);
                }
            } catch (e) {
                await sleep(5000);
            }
        }
    }

    run();
})();
