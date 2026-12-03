// Resizable right-side preview pane for the Projects page (pointer drag, persisted per user).
window.appProjectPreview = window.appProjectPreview || (function () {
    const BASE_STORAGE_KEY = 'app-project-preview-width';
    const MIN_WIDTH = 280;
    const DEFAULT_PERCENT = 38;

    let storagePrefix = '';
    let bound = null;

    function storageKey() {
        return (storagePrefix || '') + BASE_STORAGE_KEY;
    }

    function setStoragePrefix(prefix) {
        storagePrefix = prefix || '';
        try {
            const parsed = parseInt(localStorage.getItem(storageKey()), 10);
            if (!isNaN(parsed))
                setRootWidth(parsed);
        } catch (_) { /* private browsing */ }
    }

    function setRootWidth(px) {
        document.documentElement.style.setProperty('--project-preview-width', Math.round(px) + 'px');
    }

    function limits(pane) {
        const container = pane && pane.parentElement;
        const available = container ? container.clientWidth : window.innerWidth;
        const min = Math.min(MIN_WIDTH, Math.max(180, available * 0.5));
        const max = Math.max(min, Math.min(available - 380, available * 0.75));
        return { min, max };
    }

    function clamp(px, pane) {
        const { min, max } = limits(pane);
        return Math.max(min, Math.min(max, Math.round(px)));
    }

    function readWidth(pane) {
        try {
            const parsed = parseInt(localStorage.getItem(storageKey()), 10);
            if (!isNaN(parsed))
                return clamp(parsed, pane);
        } catch (_) { /* private browsing */ }

        const container = pane && pane.parentElement;
        const available = container ? container.clientWidth : window.innerWidth;
        return clamp(available * DEFAULT_PERCENT / 100, pane);
    }

    function writeWidth(px) {
        try { localStorage.setItem(storageKey(), String(Math.round(px))); }
        catch (_) { /* private browsing */ }
    }

    function applyWidth(pane, px) {
        const width = clamp(px, pane);
        setRootWidth(width);
        return width;
    }

    function bind(resizer, pane) {
        if (!resizer || !pane)
            return;

        unbind();
        applyWidth(pane, readWidth(pane));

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
            document.body.classList.add('project-preview-resizing');
            try { resizer.setPointerCapture(e.pointerId); } catch (_) { /* ignore */ }
        };

        const onMove = (e) => {
            if (!dragging) return;
            // The pane is on the right: dragging the divider left widens it.
            const width = applyWidth(pane, startWidth + (startX - e.clientX));
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const endDrag = () => {
            if (!dragging) return;
            dragging = false;
            resizer.classList.remove('is-active');
            document.body.style.cursor = '';
            document.body.classList.remove('project-preview-resizing');
            try { resizer.releasePointerCapture(pointerId); } catch (_) { /* ignore */ }
            writeWidth(pane.getBoundingClientRect().width);
        };

        const onKey = (e) => {
            let width = pane.getBoundingClientRect().width;
            if (e.key === 'ArrowLeft') width -= 16;
            else if (e.key === 'ArrowRight') width += 16;
            else if (e.key === 'Home') width = limits(pane).min;
            else if (e.key === 'End') width = limits(pane).max;
            else return;
            e.preventDefault();
            width = applyWidth(pane, width);
            writeWidth(width);
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const onDoubleClick = () => {
            const container = pane.parentElement;
            const available = container ? container.clientWidth : window.innerWidth;
            const width = applyWidth(pane, available * DEFAULT_PERCENT / 100);
            writeWidth(width);
            resizer.setAttribute('aria-valuenow', String(Math.round(width)));
        };

        const onWindowResize = () => {
            applyWidth(pane, pane.getBoundingClientRect().width);
            resizer.setAttribute('aria-valuenow', String(Math.round(pane.getBoundingClientRect().width)));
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

        resizer.setAttribute('aria-valuemin', String(Math.round(limits(pane).min)));
        resizer.setAttribute('aria-valuemax', String(Math.round(limits(pane).max)));
        resizer.setAttribute('aria-valuenow', String(Math.round(pane.getBoundingClientRect().width)));

        bound = {
            resizer,
            pane,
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
        document.body.classList.remove('project-preview-resizing');
        bound = null;
    }

    return {
        setStoragePrefix,
        bind,
        unbind
    };
})();
