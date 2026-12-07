// Gallery helpers: thumbnail generation, dimensions, blob URLs for display.
(function () {
    function loadImageFromBase64(base64, contentType) {
        return new Promise(function (resolve, reject) {
            var img = new Image();
            img.onload = function () { resolve(img); };
            img.onerror = function () { reject(new Error('Failed to decode image')); };
            var mime = contentType && contentType.indexOf('image/') === 0 ? contentType : 'image/jpeg';
            img.src = 'data:' + mime + ';base64,' + base64;
        });
    }

    function base64ToUint8(b64) {
        var binary = atob(b64);
        var bytes = new Uint8Array(binary.length);
        for (var i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
        return bytes;
    }

    /**
     * @returns {{ width: number, height: number, thumbnailBase64: string|null }}
     */
    window.galleryPrepareImage = async function (base64, contentType, maxEdge) {
        maxEdge = maxEdge || 400;
        var img = await loadImageFromBase64(base64, contentType);
        var w = img.naturalWidth || img.width || 0;
        var h = img.naturalHeight || img.height || 0;
        var thumb = null;

        if (w > 0 && h > 0) {
            var scale = Math.min(1, maxEdge / Math.max(w, h));
            var tw = Math.max(1, Math.round(w * scale));
            var th = Math.max(1, Math.round(h * scale));
            try {
                var canvas = document.createElement('canvas');
                canvas.width = tw;
                canvas.height = th;
                var ctx = canvas.getContext('2d');
                ctx.drawImage(img, 0, 0, tw, th);
                var dataUrl = canvas.toDataURL('image/jpeg', 0.72);
                var comma = dataUrl.indexOf(',');
                thumb = comma >= 0 ? dataUrl.substring(comma + 1) : null;
            } catch (e) {
                console.warn('galleryPrepareImage thumbnail failed', e);
            }
        }

        // Drop decoded bitmap ASAP (helps WASM / low-memory browsers).
        try { img.src = ''; } catch (e) { /* ignore */ }

        return { width: w, height: h, thumbnailBase64: thumb };
    };

    /** Build a short-lived blob: URL from base64 (for MAUI or when C# already has bytes). */
    window.galleryObjectUrlFromBase64 = window.galleryObjectUrlFromBase64 || function (b64, contentType) {
        try {
            if (!b64) return null;
            var bytes = base64ToUint8(b64);
            var mime = contentType && contentType.indexOf('/') > 0 ? contentType : 'application/octet-stream';
            return URL.createObjectURL(new Blob([bytes], { type: mime }));
        } catch (e) {
            console.warn('galleryObjectUrlFromBase64 failed', e);
            return null;
        }
    };

    window.galleryRevokeObjectUrl = window.galleryRevokeObjectUrl || function (url) {
        try { if (url) URL.revokeObjectURL(url); } catch (e) { /* ignore */ }
    };

    /**
     * Extract a JPEG poster frame from a base64 video. Returns base64 (no data: prefix)
     * or null when the browser cannot decode the clip.
     */
    window.galleryVideoPosterFromBase64 = async function (b64, contentType, maxEdge) {
        try {
            if (!b64) return null;

            const bytes = base64ToUint8(b64);
            const blob = new Blob([bytes], { type: contentType || 'video/webm' });
            const url = URL.createObjectURL(blob);
            const video = document.createElement('video');
            video.muted = true;
            video.playsInline = true;
            video.preload = 'auto';

            try {
                video.src = url;

                await new Promise(function (resolve, reject) {
                    const timer = setTimeout(function () { reject(new Error('video load timeout')); }, 15000);
                    video.onloadeddata = function () { clearTimeout(timer); resolve(); };
                    video.onerror = function () { clearTimeout(timer); reject(new Error('video decode failed')); };
                });

                const duration = Number.isFinite(video.duration) ? video.duration : 0;
                const target = duration > 0.2
                    ? Math.min(duration * 0.1, Math.max(0.05, duration - 0.05))
                    : 0;

                if (target > 0) {
                    await new Promise(function (resolve, reject) {
                        const timer = setTimeout(function () { reject(new Error('video seek timeout')); }, 10000);
                        video.onseeked = function () { clearTimeout(timer); resolve(); };
                        video.currentTime = target;
                    });
                }

                const w = video.videoWidth || 640;
                const h = video.videoHeight || 360;
                const scale = Math.min(1, (maxEdge || 480) / Math.max(w, h));
                const canvas = document.createElement('canvas');
                canvas.width = Math.max(1, Math.round(w * scale));
                canvas.height = Math.max(1, Math.round(h * scale));
                canvas.getContext('2d').drawImage(video, 0, 0, canvas.width, canvas.height);

                const dataUrl = canvas.toDataURL('image/jpeg', 0.72);
                return dataUrl.substring(dataUrl.indexOf(',') + 1);
            } finally {
                try { URL.revokeObjectURL(url); } catch (e) { /* ignore */ }
            }
        } catch (e) {
            console.warn('galleryVideoPosterFromBase64 failed', e);
            return null;
        }
    };
})();
