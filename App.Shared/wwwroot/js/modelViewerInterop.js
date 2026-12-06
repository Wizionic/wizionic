// 3D (GLB) viewer helpers for the Lemonade "Make it 3D" flow.
// The <model-viewer> custom element is loaded from vendor/model-viewer/model-viewer.min.js.
window.wizionicModelViewer = {
    _loadPromise: null,

    // Loads the ~1 MB model-viewer module only when a 3D result is first shown.
    ensureLoaded: function () {
        if (window.customElements && window.customElements.get('model-viewer')) {
            return Promise.resolve(true);
        }
        if (!this._loadPromise) {
            var base = document.baseURI || window.location.href;
            var url = new URL('_content/App.Shared/vendor/model-viewer/model-viewer.min.js', base).href;
            this._loadPromise = import(url)
                .then(function () {
                    return !!(window.customElements && window.customElements.get('model-viewer'));
                })
                .catch(function (error) {
                    console.warn('[ModelViewer] Could not load viewer', error);
                    return false;
                });
        }
        return this._loadPromise;
    },

    isSupported: function () {
        return !!(window.customElements && window.customElements.get('model-viewer'));
    },

    // Creates a small JPEG thumbnail from an image (used for the Gallery tile
    // of an auto-saved 3D model). Returns base64 or null.
    makeThumbnailBase64: function (base64, contentType, maxEdge) {
        return new Promise(function (resolve) {
            try {
                if (!base64) return resolve(null);
                var img = new Image();
                img.onload = function () {
                    try {
                        var w = img.naturalWidth || img.width;
                        var h = img.naturalHeight || img.height;
                        if (!w || !h) return resolve(null);
                        var edge = maxEdge || 480;
                        var scale = Math.min(1, edge / Math.max(w, h));
                        var cw = Math.max(1, Math.round(w * scale));
                        var ch = Math.max(1, Math.round(h * scale));
                        var canvas = document.createElement('canvas');
                        canvas.width = cw;
                        canvas.height = ch;
                        var ctx = canvas.getContext('2d');
                        if (!ctx) return resolve(null);
                        ctx.drawImage(img, 0, 0, cw, ch);
                        var url = canvas.toDataURL('image/jpeg', 0.82);
                        var comma = url.indexOf(',');
                        resolve(comma >= 0 ? url.substring(comma + 1) : null);
                    } catch (e) {
                        resolve(null);
                    }
                };
                img.onerror = function () { resolve(null); };
                var mime = contentType && contentType.indexOf('image/') === 0 ? contentType : 'image/png';
                img.src = 'data:' + mime + ';base64,' + base64;
            } catch (e) {
                resolve(null);
            }
        });
    },

    createUrl: function (base64, contentType) {
        try {
            if (!base64) return null;
            var binary = atob(base64);
            var length = binary.length;
            var bytes = new Uint8Array(length);
            for (var i = 0; i < length; i++) {
                bytes[i] = binary.charCodeAt(i);
            }
            var blob = new Blob([bytes], { type: contentType || 'model/gltf-binary' });
            return URL.createObjectURL(blob);
        } catch (e) {
            console.warn('[ModelViewer] Could not create blob URL', e);
            return null;
        }
    },

    revoke: function (url) {
        if (!url) return;
        try { URL.revokeObjectURL(url); } catch (e) { /* ignore */ }
    }
};
