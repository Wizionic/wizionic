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
