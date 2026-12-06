// ===========================================================================
// Self-written photo editor (no library):
//   - choose a file or capture from the webcam (getUserMedia)
//   - drag to pan, wheel/slider to zoom, rotate 90°, flip, black & white
//   - exports a 400x400 JPEG back into the form's <input type=file>
//   - face check (face-api.js, TinyFaceDetector, runs in the browser):
//       exactly one face, big enough, centred in the circle and not cut off.
//       data-face="strict" (consultants) -> photo is rejected without a face
//       data-face="warn"   (clients)     -> warning, "Use Anyway" allowed
// ===========================================================================
(function () {
    'use strict';
    const modalEl = document.getElementById('photoEditor');
    if (!modalEl) return;

    const input = document.getElementById(modalEl.dataset.input);
    const canvas = document.getElementById('peCanvas');
    const ctx = canvas.getContext('2d');
    const video = document.getElementById('peVideo');
    const zoomEl = document.getElementById('peZoom');
    const grayEl = document.getElementById('peGray');
    const applyBtn = document.getElementById('peApply');
    const snapBtn = document.getElementById('peSnap');
    const modal = bootstrap.Modal.getOrCreateInstance(modalEl);
    const S = canvas.width;
    const OUT = 400;

    let img = null, zoom = 1, rot = 0, flip = false, gray = false, offX = 0, offY = 0, stream = null;

    function reset() {
        zoom = 1; rot = 0; flip = false; offX = 0; offY = 0; gray = false;
        zoomEl.value = 1; grayEl.checked = false;
    }

    function draw(target, size) {
        target.save();
        target.fillStyle = '#fff';
        target.fillRect(0, 0, size, size);
        if (img) {
            const k = size / S;
            const w = img.videoWidth || img.width, h = img.videoHeight || img.height;
            const scale = Math.max(size / w, size / h) * zoom;   // "cover" the square
            target.translate(size / 2 + offX * k, size / 2 + offY * k);
            target.rotate(rot * Math.PI / 180);
            target.scale(flip ? -1 : 1, 1);
            if (gray) target.filter = 'grayscale(1)';
            target.drawImage(img, -w * scale / 2, -h * scale / 2, w * scale, h * scale);
        }
        target.restore();
    }
    const render = () => { draw(ctx, S); scheduleCheck(); };

    function setImage(source) {
        img = source;
        reset();
        render();
    }

    // ---------------------------------------------------------- face check
    const faceMode = modalEl.dataset.face === 'strict' ? 'strict' : 'warn';
    const faceEl = document.getElementById('peFace');
    const FACE_CDN = 'https://cdn.jsdelivr.net/npm/@vladmandic/face-api@1.7.15/';
    let faceReady = null;      // Promise<boolean>: library + model loaded?
    let faceResult = null;     // { ok, msg } for the current picture, null while checking
    let faceTimer = 0, faceRun = 0;

    function loadFaceApi() {
        if (faceReady) return faceReady;
        faceReady = new Promise(resolve => {
            if (window.faceapi) return resolve(true);
            const s = document.createElement('script');
            s.src = FACE_CDN + 'dist/face-api.js';
            s.onload = () => resolve(true);
            s.onerror = () => resolve(false);
            document.head.appendChild(s);
        }).then(async ok => {
            if (!ok) return false;
            try {
                await faceapi.nets.tinyFaceDetector.loadFromUri(FACE_CDN + 'model/');
                return true;
            } catch (err) {
                console.warn('Face detection model could not be loaded', err);
                return false;
            }
        });
        return faceReady;
    }

    function showFace(state, msg) {
        const icon = { checking: 'bi-hourglass-split', ok: 'bi-person-check-fill', bad: 'bi-person-x-fill', off: 'bi-wifi-off' }[state];
        const color = { checking: 'text-muted', ok: 'text-success', bad: faceMode === 'strict' ? 'text-danger' : 'text-warning', off: 'text-muted' }[state];
        faceEl.className = 'pe-face small mt-2 ' + color;
        faceEl.innerHTML = msg ? `<i class="bi ${icon}"></i> ${msg}` : '';
    }

    function updateApply() {
        const bad = faceResult != null && !faceResult.ok;
        applyBtn.disabled = !img || faceResult == null || (bad && faceMode === 'strict');
        applyBtn.innerHTML = bad && faceMode === 'warn'
            ? '<i class="bi bi-exclamation-triangle"></i> Use Anyway'
            : '<i class="bi bi-check2"></i> Use This Photo';
    }

    // Rules are checked on the final 400x400 picture (what will actually be saved)
    function judge(faces) {
        if (faces.length === 0)
            return { ok: false, msg: 'No face detected. Face the camera in good lighting.' };
        if (faces.length > 1)
            return { ok: false, msg: `${faces.length} faces detected. Only you should be in the photo.` };
        const b = faces[0].box, r = OUT / 2, edge = 2;
        if (b.width < OUT * 0.2)
            return { ok: false, msg: 'Your face is too small. Zoom in or move closer to the camera.' };
        if (b.x <= edge || b.y <= edge || b.x + b.width >= OUT - edge || b.y + b.height >= OUT - edge ||
            Math.hypot(b.x + b.width / 2 - r, b.y + b.height / 2 - r) > r * 0.45)
            return { ok: false, msg: 'Your face is cut off or not centred. Drag it into the middle of the circle.' };
        return { ok: true, msg: `Face detected (${Math.round(faces[0].score * 100)}% confidence).` };
    }

    async function checkFace() {
        if (!img) return;
        const run = ++faceRun;           // ignore results of older checks
        showFace('checking', 'Checking for a face...');
        const ready = await loadFaceApi();
        if (run !== faceRun) return;
        if (!ready) {
            faceResult = { ok: true };
            showFace('off', 'Face check unavailable (no internet connection). The photo was not verified.');
            return updateApply();
        }
        const c = document.createElement('canvas');
        c.width = OUT; c.height = OUT;
        draw(c.getContext('2d'), OUT);
        let faces = null;
        try {
            faces = await faceapi.detectAllFaces(c, new faceapi.TinyFaceDetectorOptions({ inputSize: 320, scoreThreshold: 0.5 }));
        } catch (err) {
            console.warn('Face detection failed', err);
        }
        if (run !== faceRun) return;
        if (faces == null) {
            faceResult = { ok: true };
            showFace('off', 'Face check could not run. The photo was not verified.');
        } else {
            faceResult = judge(faces);
            showFace(faceResult.ok ? 'ok' : 'bad', faceResult.msg);
        }
        updateApply();
    }

    // Re-check (debounced) whenever the picture changes: capture, file, zoom, pan, rotate...
    function scheduleCheck() {
        if (!img) return;
        clearTimeout(faceTimer);
        faceRun++;
        faceResult = null;
        updateApply();
        faceTimer = setTimeout(checkFace, 350);
    }

    function loadFile(file) {
        if (!file || !/^image\/(jpeg|png|webp)$/.test(file.type)) {
            app.toast('Please choose a JPG, PNG or WEBP image.', { type: 'danger', icon: 'bi-exclamation-triangle' });
            return;
        }
        const im = new Image();
        im.onload = () => setImage(im);
        im.src = URL.createObjectURL(file);
    }

    // ---------------------------------------------------------- webcam
    async function startCamera() {
        try {
            stream = await navigator.mediaDevices.getUserMedia({ video: { width: 640, height: 640, facingMode: 'user' }, audio: false });
            video.srcObject = stream;
            video.classList.remove('d-none');
            snapBtn.classList.remove('d-none');
        } catch (err) {
            app.toast('Unable to access the webcam: ' + err.message, { type: 'danger', icon: 'bi-camera-video-off' });
        }
    }
    function stopCamera() {
        stream?.getTracks().forEach(t => t.stop());
        stream = null;
        video.classList.add('d-none');
        snapBtn.classList.add('d-none');
    }
    function capture() {
        const c = document.createElement('canvas');
        c.width = video.videoWidth; c.height = video.videoHeight;
        const cx = c.getContext('2d');
        cx.translate(c.width, 0); cx.scale(-1, 1);   // mirror like a selfie
        cx.drawImage(video, 0, 0);
        stopCamera();
        setImage(c);
    }

    // ---------------------------------------------------------- export
    function apply() {
        if (!faceResult || (!faceResult.ok && faceMode === 'strict')) return;
        applied = true;
        const out = document.createElement('canvas');
        out.width = OUT; out.height = OUT;
        draw(out.getContext('2d'), OUT);
        out.toBlob(blob => {
            const file = new File([blob], 'photo.jpg', { type: 'image/jpeg' });
            const dt = new DataTransfer();
            dt.items.add(file);
            input._fromEditor = true;
            input.files = dt.files;
            input.dispatchEvent(new Event('change', { bubbles: true }));
            modal.hide();
        }, 'image/jpeg', 0.9);
    }

    // ---------------------------------------------------------- events
    document.getElementById('peFile').addEventListener('change', e => { stopCamera(); loadFile(e.target.files[0]); e.target.value = ''; });
    document.getElementById('peCamera').addEventListener('click', startCamera);
    snapBtn.addEventListener('click', capture);
    document.getElementById('peRotL').addEventListener('click', () => { rot = (rot + 270) % 360; render(); });
    document.getElementById('peRotR').addEventListener('click', () => { rot = (rot + 90) % 360; render(); });
    document.getElementById('peFlip').addEventListener('click', () => { flip = !flip; render(); });
    document.getElementById('peReset').addEventListener('click', () => { reset(); render(); });
    zoomEl.addEventListener('input', () => { zoom = +zoomEl.value; render(); });
    grayEl.addEventListener('change', () => { gray = grayEl.checked; render(); });
    applyBtn.addEventListener('click', apply);

    let dragging = false, lastX = 0, lastY = 0;
    canvas.addEventListener('pointerdown', e => { dragging = true; lastX = e.clientX; lastY = e.clientY; canvas.setPointerCapture(e.pointerId); });
    canvas.addEventListener('pointermove', e => {
        if (!dragging) return;
        const ratio = S / canvas.getBoundingClientRect().width;
        offX += (e.clientX - lastX) * ratio; offY += (e.clientY - lastY) * ratio;
        lastX = e.clientX; lastY = e.clientY;
        render();
    });
    canvas.addEventListener('pointerup', () => dragging = false);
    canvas.addEventListener('wheel', e => {
        e.preventDefault();
        zoom = Math.min(4, Math.max(1, zoom - Math.sign(e.deltaY) * 0.1));
        zoomEl.value = zoom;
        render();
    }, { passive: false });

    // Start downloading the face detector as soon as the editor opens
    let applied = false, fromInput = false;
    const preview = input?.dataset.preview ? document.querySelector(input.dataset.preview) : null;
    const originalSrc = preview?.src;
    modalEl.addEventListener('show.bs.modal', () => { applied = false; loadFaceApi(); });
    modalEl.addEventListener('hidden.bs.modal', () => {
        stopCamera();
        // Strict mode: a file picked straight into the form input must pass the face check,
        // so closing the editor without "Use This Photo" removes it again.
        if (faceMode === 'strict' && fromInput && !applied && input) {
            input.value = '';
            if (preview && originalSrc) preview.src = originalSrc;
            app.toast('Photo not saved: a clear photo of your face is required.', { type: 'warning', icon: 'bi-person-x' });
        }
        fromInput = false;
    });

    // Choosing a file directly in the form's input opens the editor with it
    input?.addEventListener('change', () => {
        if (input._fromEditor) { input._fromEditor = false; return; }
        const f = input.files[0];
        if (f && f.type.startsWith('image/')) { fromInput = true; loadFile(f); modal.show(); }
    });

    render();
})();
