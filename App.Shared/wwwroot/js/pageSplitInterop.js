// Resizable left/right split for pages such as Lemonade (config pane + embedded UI).
// The left pane is sized in pixels and persisted per browser; the right pane takes the rest.
window.appPageSplit = window.appPageSplit || (function () {
    const BASE_STORAGE_KEY = 'app-page-split';
    const DEFAULT_PERCENT = 50;
    const MIN_PX = 360;
    const MAX_PERCENT = 75;

    let bound = null;

    function storageKey(options) {
        return (options && options.storageKey ? options.storageKey : BASE_STORAGE_KEY);
    }

    function readStored(options) {
        try {
            const parsed = parseInt(localStorage.getItem(storageKey(options)), 10);
            if (!isNaN(parsed))
                return parsed;
        } catch (_) { /* private browsing */ }
        return null;
    }

    function writeStored(px, options) {
        try { localStorage.setItem(storageKey(options), String(Math.round(px))); }
        catch (_) { /* private browsing */ }
    }

    function limits(pane, options) {
        const container = pane && pane.parentElement;
        const available = container ? container.clientWidth : window.innerWidth;
        const min = Math.min(options && options.minPx ? options.minPx : MIN_PX, available * 0.5);
        const maxPercent = options && options.maxPercent ? options.maxPercent : MAX_PERCENT;
        const max = Math.max(min, Math.min(available * maxPercent / 100, available - 240));
        return { min, max, available };
    }

    function clamp(px, pane, options) {
        const { min, max } = limits(pane, options);
        return Math.max(min, Math.min(max, Math.round(px)));
    }

    function applyWidth(px, pane, options) {
        const width = clamp(px, pane, options);
        const container = pane && pane.parentElement;
        if (container)
            container.style.setProperty('--split-left-width', width + 'px');
        return width;
    }

    function bind(resizer, pane, options) {
        if (!resizer || !pane)
            return;

        unbind();

        const opts = options || {};
        const defaultPercent = opts.defaultPercent || DEFAULT_PERCENT;
        const stored = readStored(opts);
        const container = pane.parentElement;
        const initial = stored ?? ((container ? container.clientWidth : window.innerWidth) * defaultPercent / 100);
        applyWidth(initial, pane, opts);

        let dragging = false;
        let startX = 0;
        let startWidth = 0;
        let pointerId = null;

        const onDown = (e) => {
            if (e.button !== 0 && e.pointerType === 'mouse') return;
            e.preventDefault();
            dragging = true;
            pointerId = e.pointerId;
            startX = e.clientX;
            startWidth = pane.getBoundingClientRect().width;
            resizer.classList.add('is-active');
            document.body.style.cursor = 'col-resize';
            try { resizer.setPointerCapture(e.pointerId); } catch (_) { /* ignore */ }
        };

        const onMove = (e) => {
            if (!dragging) return;
            // Left pane: dragging right widens it.
            const width = applyWidth(startWidth + (e.clientX - startX), pane, opts);
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const endDrag = () => {
            if (!dragging) return;
            dragging = false;
            resizer.classList.remove('is-active');
            document.body.style.cursor = '';
            try { resizer.releasePointerCapture(pointerId); } catch (_) { /* ignore */ }
            writeStored(pane.getBoundingClientRect().width, opts);
        };

        const onKey = (e) => {
            let width = pane.getBoundingClientRect().width;
            if (e.key === 'ArrowLeft') width -= 16;
            else if (e.key === 'ArrowRight') width += 16;
            else if (e.key === 'Home') width = limits(pane, opts).min;
            else if (e.key === 'End') width = limits(pane, opts).max;
            else return;
            e.preventDefault();
            width = applyWidth(width, pane, opts);
            writeStored(width, opts);
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const onDoubleClick = () => {
            const container = pane.parentElement;
            const available = container ? container.clientWidth : window.innerWidth;
            const width = applyWidth(available * defaultPercent / 100, pane, opts);
            writeStored(width, opts);
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const onWindowResize = () => {
            const width = applyWidth(pane.getBoundingClientRect().width, pane, opts);
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const onEnter = () => { if (!dragging) document.body.style.cursor = 'col-resize'; };
        const onLeave = () => { if (!dragging) document.body.style.cursor = ''; };

        resizer.addEventListener('pointerdown', onDown);
        resizer.addEventListener('pointermove', onMove);
        resizer.addEventListener('pointerup', endDrag);
        resizer.addEventListener('pointercancel', endDrag);
        resizer.addEventListener('keydown', onKey);
        resizer.addEventListener('dblclick', onDoubleClick);
        resizer.addEventListener('pointerenter', onEnter);
        resizer.addEventListener('pointerleave', onLeave);
        window.addEventListener('resize', onWindowResize);

        resizer.setAttribute('aria-valuemin', String(Math.round(limits(pane, opts).min)));
        resizer.setAttribute('aria-valuemax', String(Math.round(limits(pane, opts).max)));
        resizer.setAttribute('aria-valuenow', String(Math.round(pane.getBoundingClientRect().width)));

        bound = {
            resizer, pane, opts,
            onDown, onMove, endDrag, onKey, onDoubleClick, onWindowResize, onEnter, onLeave
        };
    }

    function unbind(resizer) {
        if (!bound) return;
        if (resizer && bound.resizer !== resizer) return;

        const b = bound;
        b.resizer.removeEventListener('pointerdown', b.onDown);
        b.resizer.removeEventListener('pointermove', b.onMove);
        b.resizer.removeEventListener('pointerup', b.endDrag);
        b.resizer.removeEventListener('pointercancel', b.endDrag);
        b.resizer.removeEventListener('keydown', b.onKey);
        b.resizer.removeEventListener('dblclick', b.onDoubleClick);
        b.resizer.removeEventListener('pointerenter', b.onEnter);
        b.resizer.removeEventListener('pointerleave', b.onLeave);
        window.removeEventListener('resize', b.onWindowResize);
        document.body.style.cursor = '';
        bound = null;
    }

    return { bind, unbind };
})();
