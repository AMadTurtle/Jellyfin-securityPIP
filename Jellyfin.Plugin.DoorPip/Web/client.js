/* DoorPip: shows the camera in a corner of Jellyfin when someone is at the door. */
(function () {
    'use strict';
    if (window.__doorPip) { return; }
    window.__doorPip = true;

    let lastId = '';
    let popup = null;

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
            // A shadow root keeps Jellyfin's styles out, and keeps its player from finding our <video>.
            const root = this.host.attachShadow({ mode: 'open' });
            root.innerHTML = `<style>
                :host { position: fixed; z-index: 2147483000; pointer-events: none; }
                .box { pointer-events: auto; overflow: hidden; border-radius: 12px; background: #000; color: #fff;
                       box-shadow: 0 8px 32px rgba(0,0,0,.6); font: 500 15px/1.3 system-ui, sans-serif; animation: in .25s ease-out; }
                .view { position: relative; aspect-ratio: 16/9; }
                img, video { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: contain; }
                [hidden] { display: none; }
                .bar { display: flex; align-items: center; gap: 8px; padding: 8px 12px; }
                .text { flex: 1; min-width: 0; overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
                .camera { opacity: .7; }
                button { all: unset; cursor: pointer; padding: 2px 8px; font-size: 20px; line-height: 1; }
                @keyframes in { from { opacity: 0; transform: scale(.94); } }
                @media (prefers-reduced-motion: reduce) { .box { animation: none; } }
                </style>
                <div class="box" role="status"><div class="view"><img alt="" hidden><video muted autoplay playsinline hidden></video></div>
                <div class="bar"><div class="text"><span class="title"></span> <span class="camera"></span></div>
                <button type="button" tabindex="-1" aria-label="Close">&times;</button></div></div>`;
            this.img = root.querySelector('img');
            this.video = root.querySelector('video');
            this.video.muted = true;
            this.title = root.querySelector('.title');
            this.camera = root.querySelector('.camera');
            root.querySelector('button').addEventListener('click', () => this.close());
            this.attach = () => (document.fullscreenElement || document.body).appendChild(this.host);
            document.addEventListener('fullscreenchange', this.attach);
            this.attach();
            this.update(alert);
            this.pictures();
            if (alert.live) { this.live().catch(() => this.stopVideo()); }
        }

        update(alert) {
            this.id = alert.id;
            this.title.textContent = alert.title;
            this.camera.textContent = alert.cameraName;
            const style = this.host.style;
            style.width = 'max(220px, ' + alert.widthPercent + 'vw)';
            style.top = alert.corner < 2 ? '3vh' : '';
            style.bottom = alert.corner < 2 ? '' : '12vh';
            style.right = alert.corner % 2 === 0 ? '2vw' : '';
            style.left = alert.corner % 2 === 0 ? '' : '2vw';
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
            if (this.img.src) { URL.revokeObjectURL(this.img.src); }
            this.host.remove();
            if (popup === this) { popup = null; }
        }
    }

    function show(alert) {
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
