window.openExternalUri = function (uri) {
    if (!uri) return;
    window.location.href = uri;
};

window.scrollChatToBottom = function () {
    const container = document.getElementById('chat-container');
    if (container) {
        container.scrollTop = container.scrollHeight;
    }
};

window.scrollToChatSearchHit = function (conversationId, itemId) {
    const container = document.getElementById('chat-container');
    if (!container || !itemId)
        return false;
    const rows = container.querySelectorAll('[data-message-item]');
    let target = null;
    for (const row of rows) {
        if (row.getAttribute('data-message-item') === itemId) {
            target = row;
            break;
        }
    }
    if (!target)
        return false;
    const pad = 24;
    const cRect = container.getBoundingClientRect();
    const rRect = target.getBoundingClientRect();
    const targetTop = container.scrollTop + (rRect.top - cRect.top)
        - Math.max(pad, (container.clientHeight - rRect.height) / 2);
    container.scrollTo({ top: Math.max(0, targetTop), behavior: 'smooth' });
    target.classList.remove('chat-search-hit-message');
    void target.offsetWidth;
    target.classList.add('chat-search-hit-message');
    clearTimeout(target.__chatSearchHitTimer);
    target.__chatSearchHitTimer = setTimeout(function () {
        target.classList.remove('chat-search-hit-message');
    }, 2400);
    return true;
};

// Copy code blocks rendered by ChatPage.FormatMessage. Delegated so streamed
// messages and future replies need no per-block Blazor wiring.
window.appCopyText = window.appCopyText || async function (text) {
    try {
        if (navigator.clipboard && navigator.clipboard.writeText) {
            await navigator.clipboard.writeText(text);
            return true;
        }
    } catch (_) { /* fall through to the legacy path */ }

    try {
        const area = document.createElement('textarea');
        area.value = text;
        area.setAttribute('readonly', '');
        area.style.position = 'fixed';
        area.style.left = '-9999px';
        area.style.top = '0';
        document.body.appendChild(area);
        area.select();
        const ok = document.execCommand('copy');
        area.remove();
        return ok;
    } catch (_) {
        return false;
    }
};

if (!window.__appCodeCopyBound) {
    window.__appCodeCopyBound = true;
    document.addEventListener('click', function (e) {
        const btn = e.target && e.target.closest ? e.target.closest('[data-copy-code]') : null;
        if (!btn)
            return;

        const block = btn.closest('.code-block');
        const code = block ? (block.querySelector('pre code') || block.querySelector('pre')) : null;
        if (!code)
            return;

        e.preventDefault();
        e.stopPropagation();

        const text = code.textContent || '';
        Promise.resolve(window.appCopyText(text)).then(function (ok) {
            const label = btn.querySelector('span') || btn;
            label.textContent = ok ? 'Copied' : 'Copy failed';
            btn.classList.toggle('is-copied', !!ok);
            btn.classList.toggle('is-error', !ok);
            setTimeout(function () {
                label.textContent = 'Copy';
                btn.classList.remove('is-copied', 'is-error');
            }, ok ? 1400 : 1800);
        });
    });
}

// Automatic syntax highlighting for fenced code blocks. The language comes
// from Markdig's language-* class; there is no picker. Debounced because
// messages re-render while streaming.
window.appHighlightCodeBlocks = function (container) {
    if (!container || !window.hljs || typeof window.hljs.highlightElement !== 'function')
        return;

    if (container.__appHighlightTimer)
        clearTimeout(container.__appHighlightTimer);

    container.__appHighlightTimer = setTimeout(function () {
        container.__appHighlightTimer = null;
        const blocks = container.querySelectorAll('pre code[class*="language-"]');
        blocks.forEach(function (code) {
            const languageClass = Array.prototype.find.call(code.classList, function (c) {
                return c.indexOf('language-') === 0;
            });
            if (!languageClass)
                return;

            const language = languageClass.substring(9).toLowerCase();
            if (language === 'plain' || language === 'plaintext' || language === 'text')
                return;
            if (typeof window.hljs.getLanguage === 'function' && !window.hljs.getLanguage(language))
                return;

            const source = code.textContent || '';
            if (!source)
                return;

            // Skip unchanged blocks that still contain highlight markup. During
            // streaming the source changes, so those blocks are rebuilt.
            const alreadyHighlighted = code.classList.contains('hljs')
                || !!code.querySelector('span[class*="hljs-"]');
            if (code.__appHighlightSource === source && alreadyHighlighted)
                return;

            const scrollLeft = code.parentElement ? code.parentElement.scrollLeft : 0;

            // Rebuild from plain text so re-render/streaming updates cannot
            // leave stale highlight spans behind.
            code.textContent = source;
            window.hljs.highlightElement(code);
            code.__appHighlightSource = source;
            code.dataset.appHighlighted = 'true';

            if (code.parentElement)
                code.parentElement.scrollLeft = scrollLeft;
        });
    }, 120);
};

// Used by ChatPage / NotesPage â‹® menus. Also defined in host App.razor for WASM;
// MAUI loads this file only, so it must be available here too.
window.getMenuPopupPosition = function (buttonId) {
    const btn = document.getElementById(buttonId);
    if (!btn) return { top: 120, left: 260 };
    const rect = btn.getBoundingClientRect();
    const popupWidth = 120;
    let left = rect.right + 5;
    if (left + popupWidth > window.innerWidth) {
        left = rect.left - popupWidth - 5;
    }
    return {
        top: rect.bottom + 2,
        left: left
    };
};

// Align popup below the â‹® button with right edges flush (message menus).
window.getBotMenuPopupPosition = function (buttonId) {
    const btn = document.getElementById(buttonId);
    if (!btn) return { top: 120, left: 260 };
    const rect = btn.getBoundingClientRect();
    const popupWidth = 160;
    let left = rect.right - popupWidth;
    if (left < 8) left = 8;
    return {
        top: rect.bottom + 2,
        left: left
    };
};

window.isMobileViewport = function () {
    return window.innerWidth <= 640.98;
};

window.getChatTextareaValue = function (el) {
    return (el && typeof el.value === 'string') ? el.value : '';
};

window.setChatTextareaValue = function (el, value) {
    if (!el) return;
    el.value = value == null ? '' : String(value);
    try {
        el.dispatchEvent(new Event('input', { bubbles: true }));
    } catch (_) { /* ignore */ }
};

window.resetChatTextarea = function (el) {
    if (!el) return;
    el.value = '';
    if (window.autosizeChatTextarea) window.autosizeChatTextarea(el);
};

// Grow the composer from one line up to its CSS max-height, then scroll internally.
window.autosizeChatTextarea = function (el) {
    if (!el) return;
    try {
        const max = parseFloat(getComputedStyle(el).maxHeight) || 200;
        el.style.height = 'auto';
        el.style.height = Math.min(el.scrollHeight, max) + 'px';
        el.style.overflowY = el.scrollHeight > max ? 'auto' : 'hidden';
    } catch (_) { /* ignore */ }
};

window.setupChatEnterToSend = function (textareaEl) {
    if (!textareaEl || textareaEl.__appEnterBound) return;
    textareaEl.__appEnterBound = true;
    textareaEl.addEventListener('keydown', function (ev) {
        if (ev.key === 'Enter' && !ev.shiftKey) {
            // Slash skill menu open — Blazor handles Enter (pick suggestion).
            if (document.querySelector('.chat-slash-menu')) return;
            ev.preventDefault();
            const btn = document.getElementById('chat-send-btn');
            if (btn) btn.click();
        }
    });
};

window.setupChatImagePaste = function (dotnetHelper, textareaEl) {
    if (!textareaEl || !dotnetHelper) return;

    if (!window.__appArrayBufferToBase64) {
        window.__appArrayBufferToBase64 = function (buffer) {
            let binary = '';
            const bytes = new Uint8Array(buffer);
            for (let i = 0; i < bytes.byteLength; i++) {
                binary += String.fromCharCode(bytes[i]);
            }
            return window.btoa(binary);
        };
    }

    if (textareaEl.__appPasteBound) return;
    textareaEl.__appPasteBound = true;

    textareaEl.addEventListener('paste', function (ev) {
        let processed = false;
        const dtFiles = ev.clipboardData && ev.clipboardData.files;
        if (dtFiles && dtFiles.length > 0) {
            for (let i = 0; i < dtFiles.length; i++) {
                const file = dtFiles[i];
                if (file && file.type && file.type.indexOf('image/') === 0) {
                    const reader = new FileReader();
                    reader.onload = function (e) {
                        const base64 = window.__appArrayBufferToBase64(e.target.result);
                        const ext = (file.type.split('/')[1] || 'png');
                        const fileName = file.name || ('pasted-image-' + Date.now() + '.' + ext);
                        dotnetHelper.invokeMethodAsync('OnImagePasted', base64, file.type, fileName, file.size || 0);
                    };
                    reader.readAsArrayBuffer(file);
                    ev.preventDefault();
                    processed = true;
                    break;
                }
            }
        }
        if (!processed) {
            const items = ev.clipboardData && ev.clipboardData.items;
            if (items) {
                for (let i = 0; i < items.length; i++) {
                    const item = items[i];
                    if (item.type && item.type.indexOf('image/') === 0) {
                        const file = item.getAsFile();
                        if (!file) continue;
                        const reader = new FileReader();
                        reader.onload = function (e) {
                            const base64 = window.__appArrayBufferToBase64(e.target.result);
                            const ext = (file.type.split('/')[1] || 'png');
                            const fileName = file.name || ('pasted-image-' + Date.now() + '.' + ext);
                            dotnetHelper.invokeMethodAsync('OnImagePasted', base64, file.type, fileName, file.size || 0);
                        };
                        reader.readAsArrayBuffer(file);
                        ev.preventDefault();
                        break;
                    }
                }
            }
        }
    });
};window.downloadBase64File = function (base64OrDataUrl, fileName, mimeType) {
    try {
        let b64 = base64OrDataUrl || '';
        let mime = mimeType || 'image/png';
        if (b64.indexOf('data:') === 0) {
            const comma = b64.indexOf(',');
            const header = b64.substring(0, comma);
            const m = /data:([^;]+)/.exec(header);
            if (m) mime = m[1];
            b64 = b64.substring(comma + 1);
        }
        const binary = atob(b64);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
        const blob = new Blob([bytes], { type: mime });
        const url = URL.createObjectURL(blob);
        const a = document.createElement('a');
        a.href = url;
        a.download = fileName || 'image.png';
        document.body.appendChild(a);
        a.click();
        document.body.removeChild(a);
        setTimeout(function () { URL.revokeObjectURL(url); }, 2000);
        return true;
    } catch (e) {
        console.warn('downloadBase64File failed', e);
        return false;
    }
};

window.copyImageFromDataUrl = async function (base64OrDataUrl, mimeType) {
    try {
        let b64 = base64OrDataUrl || '';
        let mime = mimeType || 'image/png';
        if (b64.indexOf('data:') === 0) {
            const comma = b64.indexOf(',');
            const header = b64.substring(0, comma);
            const m = /data:([^;]+)/.exec(header);
            if (m) mime = m[1];
            b64 = b64.substring(comma + 1);
        }
        const binary = atob(b64);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
        const blob = new Blob([bytes], { type: mime });
        if (navigator.clipboard && window.ClipboardItem) {
            await navigator.clipboard.write([new ClipboardItem({ [mime]: blob })]);
            return 'ok';
        }
        return 'unsupported';
    } catch (e) {
        console.warn('copyImageFromDataUrl failed', e);
        return (e && e.message) ? e.message : 'failed';
    }
};

// --- Lemonade speech-to-text: mic capture â†’ 16 kHz mono PCM â†’ WAV base64 ---
window.__appMic = window.__appMic || { stream: null, ctx: null, processor: null, chunks: [], recording: false };

window.appMicStart = async function () {
    const state = window.__appMic;
    if (state.recording) return { ok: true, already: true };

    try {
        const stream = await navigator.mediaDevices.getUserMedia({
            audio: {
                channelCount: 1,
                echoCancellation: true,
                noiseSuppression: true
            }
        });
        state.stream = stream;

        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        const ctx = new AudioCtx();
        state.ctx = ctx;
        // Prefer native rate; we resample to 16 kHz on stop for Whisper.
        const source = ctx.createMediaStreamSource(stream);
        // ScriptProcessor is deprecated but widely available in WebView/WASM.
        const bufferSize = 4096;
        const processor = ctx.createScriptProcessor(bufferSize, 1, 1);
        state.processor = processor;
        state.chunks = [];
        state.inputSampleRate = ctx.sampleRate;

        processor.onaudioprocess = function (e) {
            if (!state.recording) return;
            const input = e.inputBuffer.getChannelData(0);
            state.chunks.push(new Float32Array(input));
        };

        source.connect(processor); var silent = ctx.createGain(); silent.gain.value = 0; processor.connect(silent); silent.connect(ctx.destination);
        state.source = source;
        state.recording = true;
        return { ok: true, sampleRate: ctx.sampleRate };
    } catch (e) {
        console.warn('appMicStart failed', e);
        await window.appMicCancel();
        return { ok: false, error: (e && e.message) ? e.message : String(e) };
    }
};

window.appMicCancel = async function () {
    const state = window.__appMic;
    state.recording = false;
    try {
        if (state.processor) {
            state.processor.disconnect();
            state.processor.onaudioprocess = null;
        }
        if (state.source) state.source.disconnect();
        if (state.ctx && state.ctx.state !== 'closed') await state.ctx.close();
        if (state.stream) state.stream.getTracks().forEach(t => t.stop());
    } catch (e) { /* ignore */ }
    state.processor = null;
    state.source = null;
    state.ctx = null;
    state.stream = null;
    state.chunks = [];
};

window.appMicStop = async function () {
    const state = window.__appMic;
    if (!state.recording && (!state.chunks || state.chunks.length === 0)) {
        await window.appMicCancel();
        return { ok: false, error: 'Not recording.' };
    }

    state.recording = false;
    const inputRate = state.inputSampleRate || 48000;
    const chunks = state.chunks || [];

    try {
        if (state.processor) {
            state.processor.disconnect();
            state.processor.onaudioprocess = null;
        }
        if (state.source) state.source.disconnect();
        if (state.ctx && state.ctx.state !== 'closed') await state.ctx.close();
        if (state.stream) state.stream.getTracks().forEach(t => t.stop());
    } catch (e) { /* ignore cleanup */ }

    state.processor = null;
    state.source = null;
    state.ctx = null;
    state.stream = null;
    state.chunks = [];

    if (chunks.length === 0) {
        return { ok: false, error: 'No audio captured. Check microphone permissions.' };
    }

    // Merge float samples
    let total = 0;
    for (let i = 0; i < chunks.length; i++) total += chunks[i].length;
    const merged = new Float32Array(total);
    let offset = 0;
    for (let i = 0; i < chunks.length; i++) {
        merged.set(chunks[i], offset);
        offset += chunks[i].length;
    }

    const targetRate = 16000;
    const resampled = window.__appResampleFloat(merged, inputRate, targetRate);
    const wav = window.__appEncodeWav(resampled, targetRate);
    const b64 = window.__appArrayBufferToBase64(wav.buffer);

    return {
        ok: true,
        base64: b64,
        mimeType: 'audio/wav',
        sampleRate: targetRate,
        durationMs: Math.round((resampled.length / targetRate) * 1000)
    };
};

// Rolling STT windows (+ optional MediaRecorder archive for MAUI lecture audio).
window.__appMicRolling = window.__appMicRolling || {
    stream: null, ctx: null, processor: null, source: null,
    samples: [], recording: false, inputRate: 48000,
    windowSamples: 0, overlapSamples: 0, flushedMs: 0,
    sessionStart: 0, dotNet: null, archive: false,
    recorder: null, archiveChunks: [], archiveMime: 'audio/webm',
    silenceMs: 0, hadSpeech: false, pendingParagraph: false
};

window.appMicRollingStart = async function (dotNetRef, opts) {
    const state = window.__appMicRolling;
    if (state.recording) return { ok: true, already: true };
    opts = opts || {};
    const windowMs = Math.max(8000, opts.windowMs || 25000);
    const overlapMs = Math.max(0, opts.overlapMs || 2000);
    const archive = !!opts.archive;

    try {
        const stream = await navigator.mediaDevices.getUserMedia({
            audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true }
        });
        state.stream = stream;
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        const ctx = new AudioCtx();
        state.ctx = ctx;
        state.inputRate = ctx.sampleRate;
        state.windowSamples = Math.round((windowMs / 1000) * ctx.sampleRate);
        state.overlapSamples = Math.round((overlapMs / 1000) * ctx.sampleRate);
        state.samples = [];
        state.flushedMs = 0;
        state.sessionStart = Date.now();
        state.dotNet = dotNetRef;
        state.archive = archive;
        state.archiveChunks = [];
        state.silenceMs = 0;
        state.hadSpeech = false;
        state.pendingParagraph = false;

        const source = ctx.createMediaStreamSource(stream);
        const processor = ctx.createScriptProcessor(4096, 1, 1);
        state.source = source;
        state.processor = processor;
        processor.onaudioprocess = function (e) {
            if (!state.recording) return;
            const input = e.inputBuffer.getChannelData(0);
            let sum = 0;
            for (let i = 0; i < input.length; i++) sum += input[i] * input[i];
            const rms = Math.sqrt(sum / Math.max(1, input.length));
            const dtMs = (input.length / state.inputRate) * 1000;
            if (rms >= 0.04) {
                state.hadSpeech = true;
                state.silenceMs = 0;
            } else {
                state.silenceMs += dtMs;
            }
            state.samples.push(new Float32Array(input));
            let total = 0;
            for (let i = 0; i < state.samples.length; i++) total += state.samples[i].length;
            const minPauseSamples = Math.round(2.0 * state.inputRate);
            const pauseFlush = state.hadSpeech && state.silenceMs >= 3000 && total >= minPauseSamples
                && total < state.windowSamples;
            if (pauseFlush)
                window.__appMicRollingFlush(false, true);
            else if (total >= state.windowSamples)
                window.__appMicRollingFlush(false, false);
        };
        source.connect(processor);
        var silent = ctx.createGain();
        silent.gain.value = 0;
        processor.connect(silent);
        silent.connect(ctx.destination);

        if (archive && typeof MediaRecorder !== 'undefined') {
            const mime = MediaRecorder.isTypeSupported('audio/webm;codecs=opus')
                ? 'audio/webm;codecs=opus'
                : (MediaRecorder.isTypeSupported('audio/webm') ? 'audio/webm' : '');
            try {
                state.recorder = mime
                    ? new MediaRecorder(stream, { mimeType: mime })
                    : new MediaRecorder(stream);
                state.archiveMime = state.recorder.mimeType || mime || 'audio/webm';
                state.recorder.ondataavailable = function (ev) {
                    if (ev.data && ev.data.size > 0) state.archiveChunks.push(ev.data);
                };
                state.recorder.start(5000);
            } catch (recErr) {
                console.warn('MediaRecorder start failed', recErr);
                state.recorder = null;
            }
        }

        state.recording = true;
        return { ok: true, sampleRate: ctx.sampleRate, archive: !!state.recorder };
    } catch (e) {
        console.warn('appMicRollingStart failed', e);
        await window.appMicRollingCancel();
        return { ok: false, error: (e && e.message) ? e.message : String(e) };
    }
};

window.__appMicRollingFlush = function (finalFlush, pauseFlush) {
    const state = window.__appMicRolling;
    if (!state.samples || state.samples.length === 0) return;
    let total = 0;
    for (let i = 0; i < state.samples.length; i++) total += state.samples[i].length;
    if (!finalFlush && !pauseFlush && total < state.windowSamples) return;
    if (finalFlush && total < Math.round(0.25 * state.inputRate)) {
        state.samples = [];
        return;
    }

    const merged = new Float32Array(total);
    let offset = 0;
    for (let i = 0; i < state.samples.length; i++) {
        merged.set(state.samples[i], offset);
        offset += state.samples[i].length;
    }

    const keep = (!pauseFlush && !finalFlush) ? Math.min(state.overlapSamples || 0, merged.length) : 0;
    if (keep > 0) {
        const tail = merged.subarray(merged.length - keep);
        state.samples = [new Float32Array(tail)];
    } else {
        state.samples = [];
    }

    const newParagraph = !!state.pendingParagraph;
    state.pendingParagraph = !!pauseFlush;
    state.hadSpeech = false;
    state.silenceMs = 0;

    const startMs = state.flushedMs;
    const durationMs = Math.round((merged.length / state.inputRate) * 1000);
    state.flushedMs = startMs + Math.max(0, durationMs - Math.round((keep / state.inputRate) * 1000));

    const targetRate = 16000;
    const resampled = window.__appResampleFloat(merged, state.inputRate, targetRate);
    const wav = window.__appEncodeWav(resampled, targetRate);
    const b64 = window.__appArrayBufferToBase64(wav.buffer);
    const dn = state.dotNet;
    if (dn) {
        try {
            return dn.invokeMethodAsync(
                'OnNotesMicChunk',
                b64,
                Math.round((resampled.length / targetRate) * 1000),
                startMs,
                newParagraph);
        } catch (e) { console.warn('OnNotesMicChunk failed', e); }
    }
    return Promise.resolve();
};

window.appMicRollingStop = async function () {
    const state = window.__appMicRolling;
    if (!state.recording && (!state.samples || state.samples.length === 0) && !state.recorder) {
        await window.appMicRollingCancel();
        return { ok: false, error: 'Not recording.' };
    }
    state.recording = false;
    try { await window.__appMicRollingFlush(true); } catch (e) { }

    let archiveOk = false;
    const durationMs = Date.now() - (state.sessionStart || Date.now());
    const mime = state.archiveMime || 'audio/webm';
    const dn = state.dotNet;
    const recorder = state.recorder;
    const chunks = state.archiveChunks || [];

    const finishRecorder = new Promise(function (resolve) {
        if (!recorder || recorder.state === 'inactive') {
            resolve();
            return;
        }
        recorder.onstop = function () { resolve(); };
        try { recorder.stop(); } catch (e) { resolve(); }
    });
    await finishRecorder;

    if (dn && chunks.length > 0) {
        try {
            const blob = new Blob(chunks, { type: mime });
            const buf = await blob.arrayBuffer();
            const bytes = new Uint8Array(buf);
            const chunkSize = 196608;
            const total = Math.max(1, Math.ceil(bytes.length / chunkSize));
            for (let i = 0; i < total; i++) {
                const slice = bytes.subarray(i * chunkSize, Math.min(bytes.length, (i + 1) * chunkSize));
                const copy = new Uint8Array(slice.byteLength);
                copy.set(slice);
                const b64 = window.__appArrayBufferToBase64(copy.buffer);
                await dn.invokeMethodAsync(
                    'OnNotesMicArchiveChunk', b64, i, i === total - 1, mime, durationMs, bytes.length);
            }
            archiveOk = true;
        } catch (e) {
            console.warn('archive transfer failed', e);
        }
    }

    await window.appMicRollingCancel();
    return { ok: true, archive: archiveOk, durationMs: durationMs };
};

window.appMicRollingCancel = async function () {
    const state = window.__appMicRolling;
    state.recording = false;
    try {
        if (state.recorder && state.recorder.state !== 'inactive') state.recorder.stop();
    } catch (e) { }
    try {
        if (state.processor) { state.processor.disconnect(); state.processor.onaudioprocess = null; }
        if (state.source) state.source.disconnect();
        if (state.ctx && state.ctx.state !== 'closed') await state.ctx.close();
        if (state.stream) state.stream.getTracks().forEach(t => t.stop());
    } catch (e) { }
    state.processor = null;
    state.source = null;
    state.ctx = null;
    state.stream = null;
    state.samples = [];
    state.dotNet = null;
    state.recorder = null;
    state.archiveChunks = [];
};

window.appNotesAudioSeek = function (audioEl, seconds) {
    if (!audioEl) return;
    try {
        audioEl.currentTime = Math.max(0, Number(seconds) || 0);
        audioEl.play();
    } catch (e) { }
};

window.appNotesAudioSeekClip = function (container, clipId, seconds) {
    if (!container) return;
    let audio = null;
    if (clipId)
        audio = container.querySelector('audio[data-clip-id="' + clipId + '"]');
    if (!audio)
        audio = container.querySelector('audio');
    window.appNotesAudioSeek(audio, seconds);
};

window.appNotesAudioBindSeek = function (container) {
    if (!container || container.__notesSeekBound) return;
    container.__notesSeekBound = true;
    container.addEventListener('click', function (e) {
        const seg = e.target && e.target.closest && e.target.closest('.note-stt-seg');
        if (!seg) return;
        const t = parseFloat(seg.getAttribute('data-t'));
        if (isNaN(t)) return;
        const audioId = seg.getAttribute('data-note-audio');
        const wrap = seg.closest('.note-entry-wrap') || container;
        let audio = null;
        if (audioId)
            audio = wrap.querySelector('audio[data-clip-id="' + audioId + '"]');
        if (!audio)
            audio = wrap.querySelector('audio');
        if (!audio)
            audio = container.querySelector('audio');
        if (!audio) return;
        window.appNotesAudioSeek(audio, t);
    });
};

window.__appArrayBufferToBase64 = window.__appArrayBufferToBase64 || function (buffer) {
    let binary = '';
    const bytes = new Uint8Array(buffer);
    const chunk = 0x8000;
    for (let i = 0; i < bytes.length; i += chunk) {
        binary += String.fromCharCode.apply(null, bytes.subarray(i, i + chunk));
    }
    return window.btoa(binary);
};

window.__appResampleFloat = function (input, fromRate, toRate) {
    if (fromRate === toRate) return input;
    const ratio = fromRate / toRate;
    const newLen = Math.max(1, Math.round(input.length / ratio));
    const output = new Float32Array(newLen);
    for (let i = 0; i < newLen; i++) {
        const src = i * ratio;
        const i0 = Math.floor(src);
        const i1 = Math.min(i0 + 1, input.length - 1);
        const t = src - i0;
        output[i] = input[i0] * (1 - t) + input[i1] * t;
    }
    return output;
};

window.__appEncodeWav = function (samples, sampleRate) {
    const numChannels = 1;
    const bitsPerSample = 16;
    const blockAlign = numChannels * bitsPerSample / 8;
    const byteRate = sampleRate * blockAlign;
    const dataSize = samples.length * blockAlign;
    const buffer = new ArrayBuffer(44 + dataSize);
    const view = new DataView(buffer);

    function writeString(offset, str) {
        for (let i = 0; i < str.length; i++) view.setUint8(offset + i, str.charCodeAt(i));
    }

    writeString(0, 'RIFF');
    view.setUint32(4, 36 + dataSize, true);
    writeString(8, 'WAVE');
    writeString(12, 'fmt ');
    view.setUint32(16, 16, true);
    view.setUint16(20, 1, true); // PCM
    view.setUint16(22, numChannels, true);
    view.setUint32(24, sampleRate, true);
    view.setUint32(28, byteRate, true);
    view.setUint16(32, blockAlign, true);
    view.setUint16(34, bitsPerSample, true);
    writeString(36, 'data');
    view.setUint32(40, dataSize, true);

    let offset = 44;
    for (let i = 0; i < samples.length; i++, offset += 2) {
        let s = Math.max(-1, Math.min(1, samples[i]));
        view.setInt16(offset, s < 0 ? s * 0x8000 : s * 0x7FFF, true);
    }
    return new Uint8Array(buffer);
};

window.appendChatTextareaText = function (el, text) {
    if (!el || typeof text !== 'string') return;
    const cur = (typeof el.value === 'string') ? el.value : '';
    const sep = cur.length > 0 && !/\s$/.test(cur) ? ' ' : '';
    el.value = cur + sep + text;
    el.dispatchEvent(new Event('input', { bubbles: true }));
    try { el.focus(); } catch (e) { }
};

window.appCalendarPlaySound = async function (id) {
    try {
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        if (!AudioCtx) return 0;
        if (!window.__appCalAudioCtx) window.__appCalAudioCtx = new AudioCtx();
        const ctx = window.__appCalAudioCtx;
        if (ctx.state === 'suspended') {
            try { await ctx.resume(); } catch (e) {}
        }
        const now = ctx.currentTime;
        const kind = (id || 'chime').toLowerCase();
        let len = 0.45;
        const beep = (freq, t0, dur, type, gain) => {
            const o = ctx.createOscillator();
            const g = ctx.createGain();
            o.type = type || 'sine';
            o.frequency.setValueAtTime(freq, t0);
            g.gain.setValueAtTime(0.0001, t0);
            g.gain.exponentialRampToValueAtTime(gain || 0.18, t0 + 0.02);
            g.gain.exponentialRampToValueAtTime(0.0001, t0 + dur);
            o.connect(g);
            g.connect(ctx.destination);
            o.start(t0);
            o.stop(t0 + dur + 0.02);
            len = Math.max(len, (t0 - now) + dur);
        };
        if (kind === 'ping') {
            beep(1320, now, 0.18, 'sine', 0.16);
        } else if (kind === 'bell') {
            beep(660, now, 0.7, 'sine', 0.2);
            beep(990, now, 0.55, 'sine', 0.08);
            beep(1320, now, 0.4, 'sine', 0.05);
        } else if (kind === 'glass') {
            beep(1760, now, 0.35, 'triangle', 0.12);
            beep(2637, now + 0.04, 0.28, 'sine', 0.08);
        } else if (kind === 'wood') {
            beep(220, now, 0.08, 'square', 0.12);
            beep(140, now + 0.06, 0.1, 'square', 0.08);
        } else if (kind === 'soft') {
            beep(392, now, 0.45, 'sine', 0.1);
            beep(494, now + 0.12, 0.4, 'sine', 0.08);
        } else {
            beep(784, now, 0.22, 'sine', 0.16);
            beep(1046, now + 0.16, 0.28, 'sine', 0.14);
        }
        return Math.round(len * 1000);
    } catch (e) {
        console.warn('appCalendarPlaySound failed', e);
        return 0;
    }
};

window.appCalendarStartAlarm = async function (id, durationMs, gapMs) {
    window.__appCalAlarmStop = false;
    const end = performance.now() + Math.max(1000, durationMs || 60000);
    const gap = gapMs == null ? 500 : gapMs;
    while (!window.__appCalAlarmStop && performance.now() < end) {
        const playedMs = await window.appCalendarPlaySound(id);
        const wait = (typeof playedMs === 'number' && playedMs > 0 ? playedMs : 400) + gap;
        await new Promise(function (resolve) { setTimeout(resolve, wait); });
    }
    return window.__appCalAlarmStop ? 'stopped' : 'done';
};

window.appCalendarStopAlarm = function () {
    window.__appCalAlarmStop = true;
    return true;
};

window.appPlayAudioBase64 = async function (base64, mimeType) {
    try {
        let b64 = base64 || '';
        let mime = mimeType || 'audio/mpeg';
        if (b64.indexOf('data:') === 0) {
            const comma = b64.indexOf(',');
            const header = b64.substring(0, comma);
            const m = /data:([^;]+)/.exec(header);
            if (m) mime = m[1];
            b64 = b64.substring(comma + 1);
        }
        const binary = atob(b64);
        const bytes = new Uint8Array(binary.length);
        for (let i = 0; i < binary.length; i++) bytes[i] = binary.charCodeAt(i);
        const blob = new Blob([bytes], { type: mime });
        const url = URL.createObjectURL(blob);
        if (window.__appAudioEl) {
            try { window.__appAudioEl.pause(); } catch (e) {}
            try { URL.revokeObjectURL(window.__appAudioEl.src); } catch (e) {}
        }
        const audio = new Audio(url);
        window.__appAudioEl = audio;
        audio.onended = function () {
            try { URL.revokeObjectURL(url); } catch (e) {}
            if (window.__appAudioEl === audio) window.__appAudioEl = null;
        };
        await audio.play();
        return 'ok';
    } catch (e) {
        console.warn('appPlayAudioBase64 failed', e);
        return (e && e.message) ? e.message : 'failed';
    }
};

window.appStopAudio = function () {
    try {
        if (window.__appAudioEl) {
            window.__appAudioEl.pause();
            try { URL.revokeObjectURL(window.__appAudioEl.src); } catch (e) {}
            window.__appAudioEl = null;
        }
        return true;
    } catch (e) {
        return false;
    }
};

window.appPlayAudioBase64Wait = function (base64, mimeType) {
    return new Promise(async function (resolve) {
        try {
            const play = await window.appPlayAudioBase64(base64, mimeType);
            if (play !== 'ok' || !window.__appAudioEl) {
                resolve(play);
                return;
            }
            const audio = window.__appAudioEl;
            const done = function () {
                audio.onended = null;
                audio.onerror = null;
                resolve('ok');
            };
            audio.addEventListener('ended', done, { once: true });
            audio.addEventListener('error', function () { resolve('playback error'); }, { once: true });
        } catch (e) {
            resolve((e && e.message) ? e.message : 'failed');
        }
    });
};

window.__appVoice = window.__appVoice || {
    stream: null, ctx: null, processor: null, source: null,
    listening: false, muted: false, speaking: false,
    chunks: [], lastLoudAt: 0, speechStartedAt: 0, dotNet: null,
    inputSampleRate: 48000
};

window.appVoiceListenStart = async function (dotNetRef, options) {
    const state = window.__appVoice;
    options = options || {};
    const silenceMs = options.silenceMs || 1100;
    const minSpeechMs = options.minSpeechMs || 350;
    const startRms = options.startRms || 0.02;
    const stopRms = options.stopRms || 0.011;

    if (state.listening) {
        state.dotNet = dotNetRef || state.dotNet;
        return { ok: true, already: true };
    }

    try {
        const stream = await navigator.mediaDevices.getUserMedia({
            audio: { channelCount: 1, echoCancellation: true, noiseSuppression: true }
        });
        const AudioCtx = window.AudioContext || window.webkitAudioContext;
        const ctx = new AudioCtx();
        const source = ctx.createMediaStreamSource(stream);
        const processor = ctx.createScriptProcessor(4096, 1, 1);
        state.stream = stream;
        state.ctx = ctx;
        state.source = source;
        state.processor = processor;
        state.inputSampleRate = ctx.sampleRate;
        state.dotNet = dotNetRef;
        state.listening = true;
        state.muted = false;
        state.speaking = false;
        state.chunks = [];
        state.lastLoudAt = 0;
        state.speechStartedAt = 0;

        processor.onaudioprocess = function (e) {
            if (!state.listening) return;
            const input = e.inputBuffer.getChannelData(0);
            if (state.muted) return;

            let sum = 0;
            for (let i = 0; i < input.length; i++) sum += input[i] * input[i];
            const rms = Math.sqrt(sum / input.length);
            const now = performance.now();

            if (rms >= startRms) {
                if (!state.speaking) {
                    state.speaking = true;
                    state.speechStartedAt = now;
                    state.chunks = [];
                    if (state.dotNet) {
                        try { state.dotNet.invokeMethodAsync('OnVoiceSpeechStart'); } catch (err) { }
                    }
                }
                state.lastLoudAt = now;
                state.chunks.push(new Float32Array(input));
                return;
            }

            if (!state.speaking) return;
            state.chunks.push(new Float32Array(input));
            if (rms >= stopRms)
                state.lastLoudAt = now;

            if (now - state.lastLoudAt < silenceMs) return;

            const durationMs = now - state.speechStartedAt;
            const chunks = state.chunks;
            state.speaking = false;
            state.chunks = [];
            if (durationMs < minSpeechMs || chunks.length === 0) return;
            flushVoiceUtterance(state, chunks, durationMs);
        };

        source.connect(processor);
        var silent = ctx.createGain();
        silent.gain.value = 0;
        processor.connect(silent);
        silent.connect(ctx.destination);
        return { ok: true, sampleRate: ctx.sampleRate };
    } catch (e) {
        console.warn('appVoiceListenStart failed', e);
        await window.appVoiceListenStop();
        return { ok: false, error: (e && e.message) ? e.message : String(e) };
    }
};

function flushVoiceUtterance(state, chunks, durationMs) {
    try {
        let total = 0;
        for (let i = 0; i < chunks.length; i++) total += chunks[i].length;
        const merged = new Float32Array(total);
        let offset = 0;
        for (let i = 0; i < chunks.length; i++) {
            merged.set(chunks[i], offset);
            offset += chunks[i].length;
        }
        const targetRate = 16000;
        const resampled = window.__appResampleFloat(merged, state.inputSampleRate || 48000, targetRate);
        const wav = window.__appEncodeWav(resampled, targetRate);
        const b64 = window.__appArrayBufferToBase64(wav.buffer);
        if (state.dotNet) {
            state.dotNet.invokeMethodAsync('OnVoiceUtterance', b64, Math.round((resampled.length / targetRate) * 1000));
        }
    } catch (e) {
        console.warn('flushVoiceUtterance failed', e);
    }
}

window.appVoiceSetMuted = function (muted) {
    const state = window.__appVoice;
    state.muted = !!muted;
    if (state.muted) {
        state.speaking = false;
        state.chunks = [];
    }
};

window.appVoiceListenStop = async function () {
    const state = window.__appVoice;
    state.listening = false;
    state.speaking = false;
    state.muted = false;
    state.dotNet = null;
    try {
        if (state.processor) {
            state.processor.disconnect();
            state.processor.onaudioprocess = null;
        }
        if (state.source) state.source.disconnect();
        if (state.ctx && state.ctx.state !== 'closed') await state.ctx.close();
        if (state.stream) state.stream.getTracks().forEach(t => t.stop());
    } catch (e) { }
    state.processor = null;
    state.source = null;
    state.ctx = null;
    state.stream = null;
    state.chunks = [];
};

// --- Feedback dialog image paste / drop / compression -----------------------
window.prepareFeedbackImage = async function (dataUrl, maxEdge, maxBytes) {
    const match = /^data:([^;,]+)[;,]/i.exec(dataUrl || '');
    const originalMime = (match && match[1] || 'image/png').toLowerCase();
    const comma = (dataUrl || '').indexOf(',');
    if (comma < 0) throw new Error('Invalid image data.');
    const originalBase64 = dataUrl.substring(comma + 1);
    const estimateBytes = function (b64) { return Math.floor((b64.length * 3) / 4); };

    const loadImage = function (src) {
        return new Promise(function (resolve, reject) {
            const img = new Image();
            img.onload = function () { resolve(img); };
            img.onerror = function () { reject(new Error('Could not read image.')); };
            img.src = src;
        });
    };

    const img = await loadImage(dataUrl);
    const longest = Math.max(img.naturalWidth || img.width, img.naturalHeight || img.height);
    const edge = maxEdge || 1920;
    const limit = maxBytes || 4000000;
    const originalSize = estimateBytes(originalBase64);
    if (longest <= edge && originalSize <= limit &&
        (originalMime === 'image/png' || originalMime === 'image/jpeg' || originalMime === 'image/webp')) {
        return { base64: originalBase64, mime: originalMime, size: originalSize };
    }

    const scale0 = Math.min(1, edge / Math.max(1, longest));
    let scale = scale0;
    let last = null;
    for (let attempt = 0; attempt < 4; attempt++) {
        const w = Math.max(1, Math.round((img.naturalWidth || img.width) * scale));
        const h = Math.max(1, Math.round((img.naturalHeight || img.height) * scale));
        const canvas = document.createElement('canvas');
        canvas.width = w;
        canvas.height = h;
        const ctx = canvas.getContext('2d');
        if (!ctx) throw new Error('Canvas is not available.');
        ctx.drawImage(img, 0, 0, w, h);
        for (const mime of ['image/webp', 'image/jpeg']) {
            for (const quality of [0.9, 0.8, 0.7, 0.6, 0.5]) {
                const out = canvas.toDataURL(mime, quality);
                if (mime === 'image/webp' && !out.startsWith('data:image/webp')) continue;
                const commaAt = out.indexOf(',');
                const b64 = out.substring(commaAt + 1);
                const size = estimateBytes(b64);
                last = { base64: b64, mime: out.substring(5, out.indexOf(';')), size: size };
                if (size <= limit) return last;
            }
        }
        scale *= 0.75;
    }
    if (last && last.size <= limit) return last;
    throw new Error('Image is too large to attach.');
};

window.setupFeedbackImagePaste = function (dotnetHelper, element) {
    if (!element || !dotnetHelper) return;
    if (element.__feedbackPasteBound) {
        element.__feedbackDotNet = dotnetHelper;
        return;
    }
    element.__feedbackPasteBound = true;
    element.__feedbackDotNet = dotnetHelper;

    const blobToDataUrl = function (blob) {
        return new Promise(function (resolve, reject) {
            const reader = new FileReader();
            reader.onload = function (e) { resolve(e.target.result); };
            reader.onerror = function () { reject(new Error('Could not read file.')); };
            reader.readAsDataURL(blob);
        });
    };

    const sendBlob = async function (blob, name) {
        try {
            const dataUrl = await blobToDataUrl(blob);
            const prepared = await window.prepareFeedbackImage(dataUrl, 1920, 4000000);
            const ext = (prepared.mime.split('/')[1] || 'png').replace('jpeg', 'jpg');
            const fileName = name || ('pasted-image-' + Date.now() + '.' + ext);
            await element.__feedbackDotNet.invokeMethodAsync(
                'OnFeedbackImageAdded', prepared.base64, prepared.mime, fileName, prepared.size);
        } catch (e) {
            console.warn('feedback image paste failed', e);
        }
    };

    const collectImages = function (dataTransfer) {
        const files = [];
        if (!dataTransfer) return files;
        if (dataTransfer.files && dataTransfer.files.length > 0) {
            for (let i = 0; i < dataTransfer.files.length; i++) {
                const f = dataTransfer.files[i];
                if (f && f.type && f.type.indexOf('image/') === 0) files.push(f);
            }
        }
        if (files.length === 0 && dataTransfer.items) {
            for (let i = 0; i < dataTransfer.items.length; i++) {
                const item = dataTransfer.items[i];
                if (item.type && item.type.indexOf('image/') === 0) {
                    const f = item.getAsFile && item.getAsFile();
                    if (f) files.push(f);
                }
            }
        }
        return files;
    };

    element.addEventListener('paste', function (ev) {
        const files = collectImages(ev.clipboardData);
        if (files.length === 0) return;
        ev.preventDefault();
        for (const file of files) sendBlob(file, file.name);
    });

    element.addEventListener('dragover', function (ev) {
        if (ev.dataTransfer && ev.dataTransfer.types &&
            Array.prototype.indexOf.call(ev.dataTransfer.types, 'Files') >= 0) {
            ev.preventDefault();
        }
    });

    element.addEventListener('drop', function (ev) {
        const files = collectImages(ev.dataTransfer);
        if (files.length === 0) return;
        ev.preventDefault();
        for (const file of files) sendBlob(file, file.name);
    });
};
