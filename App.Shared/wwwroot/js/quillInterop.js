(function () {
    let resizeModuleRegistered = false;

    let sttBlotRegistered = false;
    let noteCopyToast = null;
    let noteCopyToastTimer = null;

    function showNoteCopyStatus(message, isError) {
        if (!noteCopyToast) {
            noteCopyToast = document.createElement('div');
            noteCopyToast.className = 'note-copy-toast';
            noteCopyToast.setAttribute('role', 'status');
            noteCopyToast.setAttribute('aria-live', 'polite');
            noteCopyToast.setAttribute('aria-atomic', 'true');
            document.body.appendChild(noteCopyToast);
        }

        noteCopyToast.textContent = message || '';
        noteCopyToast.classList.toggle('is-error', !!isError);
        if (noteCopyToastTimer) clearTimeout(noteCopyToastTimer);
        noteCopyToastTimer = setTimeout(function () {
            if (noteCopyToast) noteCopyToast.remove();
            noteCopyToast = null;
            noteCopyToastTimer = null;
        }, 2400);
    }

    window.showNoteCopyStatus = showNoteCopyStatus;

    function copyText(text) {
        if (typeof window.appCopyText !== 'function') return Promise.resolve(false);
        try {
            return Promise.resolve(window.appCopyText(text)).catch(function () { return false; });
        } catch (_) {
            return Promise.resolve(false);
        }
    }

    function insertPlainText(quill, text) {
        if (!quill || !text) return false;
        const range = quill.getSelection(true);
        if (range && range.length > 0) quill.deleteText(range.index, range.length, 'user');
        const index = range ? range.index : Math.max(0, quill.getLength() - 1);
        quill.insertText(index, text, 'user');
        quill.setSelection(index + text.length, 0, 'user');
        return true;
    }

    function copyRange(quill, range) {
        if (!range || range.length <= 0) {
            showNoteCopyStatus('Select text to copy.', true);
            return Promise.resolve(false);
        }

        const text = quill.getText(range.index, range.length);
        if (!text) {
            showNoteCopyStatus('Select text to copy.', true);
            return Promise.resolve(false);
        }

        return copyText(text).then(function (copied) {
            showNoteCopyStatus(copied ? 'Copied to clipboard.' : 'Copy failed. Select the text and try Ctrl+C.', !copied);
            return copied;
        });
    }

    function copyFormattedRange(quill, range) {
        if (!range || range.length <= 0) {
            showNoteCopyStatus('Select text to copy.', true);
            return Promise.resolve(false);
        }

        const text = quill.getText(range.index, range.length) || '';
        let html = '';
        try {
            if (typeof quill.getSemanticHTML === 'function') {
                html = quill.getSemanticHTML(range.index, range.length) || '';
            }
        } catch (_) {
            html = '';
        }

        if (!text && !html) {
            showNoteCopyStatus('Select text to copy.', true);
            return Promise.resolve(false);
        }

        function plainTextFallback() {
            if (!text) {
                showNoteCopyStatus('Formatted copy is not supported here.', true);
                return Promise.resolve(false);
            }

            return copyText(text).then(function (copied) {
                showNoteCopyStatus(
                    copied ? 'Copied as plain text (formatted copy unavailable).' : 'Copy failed. Select the text and try Ctrl+C.',
                    !copied);
                return copied;
            });
        }

        if (!html || !navigator.clipboard || typeof navigator.clipboard.write !== 'function' ||
            typeof window.ClipboardItem === 'undefined') {
            return plainTextFallback();
        }

        try {
            const item = new window.ClipboardItem({
                'text/html': new Blob([html], { type: 'text/html' }),
                'text/plain': new Blob([text], { type: 'text/plain' })
            });
            return navigator.clipboard.write([item]).then(function () {
                showNoteCopyStatus('Copied formatted text to clipboard.', false);
                return true;
            }).catch(plainTextFallback);
        } catch (_) {
            return plainTextFallback();
        }
    }

    function registerSelectionCopy(quill, editorElement) {
        if (editorElement.__noteSelectionCopyCleanup) return;

        let menu = null;
        let savedRange = null;
        const root = quill.root;

        function closeMenu() {
            if (menu) {
                menu.remove();
                menu = null;
            }
            savedRange = null;
            document.removeEventListener('click', onDocumentClick, true);
            document.removeEventListener('keydown', onKeyDown, true);
        }

        function onDocumentClick(event) {
            if (menu && !menu.contains(event.target)) closeMenu();
        }

        function onKeyDown(event) {
            if (event.key === 'Escape') closeMenu();
        }

        function onContextMenu(event) {
            const range = quill.getSelection();
            if (!range || range.length <= 0) return;

            event.preventDefault();
            closeMenu();
            savedRange = range;
            menu = document.createElement('div');
            menu.className = 'note-selection-menu';
            menu.setAttribute('role', 'menu');
            menu.setAttribute('aria-label', 'Note selection actions');

            function addButton(text, copy) {
                const button = document.createElement('button');
                button.type = 'button';
                button.setAttribute('role', 'menuitem');
                button.textContent = text;
                button.addEventListener('click', function (clickEvent) {
                    clickEvent.preventDefault();
                    clickEvent.stopPropagation();
                    const rangeToCopy = savedRange;
                    closeMenu();
                    if (rangeToCopy) {
                        try {
                            Promise.resolve(copy(quill, rangeToCopy)).then(function () {
                                quill.setSelection(rangeToCopy.index, rangeToCopy.length, 'user');
                            }).catch(function () {
                                showNoteCopyStatus('Copy failed. Select the text and try Ctrl+C.', true);
                            });
                        } catch (_) {
                            showNoteCopyStatus('Copy failed. Select the text and try Ctrl+C.', true);
                        }
                    }
                });
                menu.appendChild(button);
                return button;
            }

            const plainButton = addButton('Copy as plain text', copyRange);
            addButton('Copy as formatted text', copyFormattedRange);
            document.body.appendChild(menu);
            const left = Math.min(event.clientX, window.innerWidth - menu.offsetWidth - 8);
            const top = Math.min(event.clientY, window.innerHeight - menu.offsetHeight - 8);
            menu.style.left = Math.max(8, left) + 'px';
            menu.style.top = Math.max(8, top) + 'px';
            setTimeout(function () { plainButton.focus(); }, 0);
            document.addEventListener('click', onDocumentClick, true);
            document.addEventListener('keydown', onKeyDown, true);
        }

        root.addEventListener('contextmenu', onContextMenu);
        editorElement.__noteSelectionCopyCleanup = function () {
            closeMenu();
            root.removeEventListener('contextmenu', onContextMenu);
            delete editorElement.__noteSelectionCopyCleanup;
        };
    }

    function registerPlainTextPaste(quill, editorElement) {
        if (editorElement.__notePlainTextPasteCleanup) return;

        const root = quill.root;
        const onPaste = function (event) {
            if (!editorElement.__notePlainTextPasteNext) return;
            event.preventDefault();
            event.stopImmediatePropagation();
            editorElement.__notePlainTextPasteNext = false;
            if (editorElement.__notePlainTextPasteTimer) {
                clearTimeout(editorElement.__notePlainTextPasteTimer);
                editorElement.__notePlainTextPasteTimer = null;
            }
            const text = event.clipboardData ? event.clipboardData.getData('text/plain') : '';
            if (!text) {
                showNoteCopyStatus('No plain text was found on the clipboard.', true);
                return;
            }

            insertPlainText(quill, text);
            showNoteCopyStatus('Pasted as plain text.', false);
        };

        root.addEventListener('paste', onPaste, true);
        editorElement.__notePlainTextPasteCleanup = function () {
            root.removeEventListener('paste', onPaste, true);
            editorElement.__notePlainTextPasteNext = false;
            if (editorElement.__notePlainTextPasteTimer) {
                clearTimeout(editorElement.__notePlainTextPasteTimer);
                editorElement.__notePlainTextPasteTimer = null;
            }
            delete editorElement.__notePlainTextPasteCleanup;
        };
    }

    function registerResizeModule() {
        if (resizeModuleRegistered || typeof Quill === 'undefined') return;
        if (typeof window.QuillResizeImage === 'undefined') {
            console.warn('[QuillFunctions] QuillResizeImage not loaded; image resize disabled.');
            return;
        }

        Quill.register('modules/resize', window.QuillResizeImage);
        resizeModuleRegistered = true;
    }

    function registerSttBlot() {
        if (sttBlotRegistered || typeof Quill === 'undefined') return;
        const Inline = Quill.import('blots/inline');
        class NoteSttSegBlot extends Inline {
            static blotName = 'noteSttSeg';
            static tagName = 'SPAN';
            static className = 'note-stt-seg';
            static create(value) {
                const node = super.create();
                const v = value && typeof value === 'object' ? value : {};
                if (v.t != null && v.t !== '') node.setAttribute('data-t', String(v.t));
                if (v.audio) node.setAttribute('data-note-audio', String(v.audio));
                return node;
            }
            static formats(node) {
                return {
                    t: node.getAttribute('data-t') || '',
                    audio: node.getAttribute('data-note-audio') || ''
                };
            }
        }
        Quill.register(NoteSttSegBlot, true);
        sttBlotRegistered = true;
    }

    function getQuillInstance(element) {
        if (!element) return null;
        if (typeof Quill !== 'undefined' && typeof Quill.find === 'function') {
            const found = Quill.find(element);
            if (found) return found;
        }
        return element.__quill || null;
    }

    window.QuillFunctions = {
        createQuill: function (editorElement, toolbarElement, readOnly, placeholder, theme, dotNetHelper, textChangeMethod) {
            if (!editorElement || typeof Quill === 'undefined') return;

            const existing = getQuillInstance(editorElement);
            if (existing) return;

            registerResizeModule();
            registerSttBlot();

            const modules = { toolbar: toolbarElement };
            if (resizeModuleRegistered) {
                modules.resize = {
                    locale: {
                        floatLeft: 'Float left',
                        floatRight: 'Float right',
                        center: 'Center',
                        restore: 'Restore',
                        altTip: 'Hold Alt to lock aspect ratio',
                        inputTip: 'Press Enter to apply'
                    }
                };
            }

            const options = {
                modules: modules,
                placeholder: placeholder || 'Insert text here...',
                readOnly: !!readOnly,
                theme: theme || 'snow'
            };

            const quill = new Quill(editorElement, options);
            registerSelectionCopy(quill, editorElement);
            registerPlainTextPaste(quill, editorElement);

            quill.clipboard.addMatcher('SPAN', function (node, delta) {
                if (!node.classList || !node.classList.contains('note-stt-seg'))
                    return delta;
                const t = node.getAttribute('data-t') || '';
                const audio = node.getAttribute('data-note-audio') || '';
                delta.ops.forEach(function (op) {
                    if (typeof op.insert === 'string') {
                        op.attributes = op.attributes || {};
                        op.attributes.noteSttSeg = { t: t, audio: audio };
                    }
                });
                return delta;
            });

            if (dotNetHelper && textChangeMethod) {
                const notify = function () {
                    dotNetHelper.invokeMethodAsync(textChangeMethod, quill.root.innerHTML);
                };
                quill.on('text-change', function (_delta, _old, source) {
                    if (source === 'silent') return;
                    notify();
                });
                // setContents during new Quill() already ran, before this listener.
                // Without this snapshot the first user edit (a paste is often just
                // one event) is stored as the baseline and then discarded on save.
                notify();
                quill.root.addEventListener('paste', function () {
                    setTimeout(notify, 0);
                });
            }
        },

        getQuillHTML: function (editorElement) {
            const quill = getQuillInstance(editorElement);
            return quill ? quill.root.innerHTML : null;
        },

        getQuillText: function (editorElement) {
            const quill = getQuillInstance(editorElement);
            return quill ? quill.getText() : '';
        },

        insertText: function (editorElement, text) {
            const quill = getQuillInstance(editorElement);
            if (!quill || text == null || text === '') return;
            const range = quill.getSelection(true);
            const index = range ? range.index : Math.max(0, quill.getLength() - 1);
            quill.insertText(index, text, 'user');
            quill.setSelection(index + String(text).length, 0, 'user');
        },

        insertHtml: function (editorElement, html) {
            const quill = getQuillInstance(editorElement);
            if (!quill || !html) return;
            const range = quill.getSelection(true);
            const index = range ? range.index : Math.max(0, quill.getLength() - 1);
            quill.clipboard.dangerouslyPasteHTML(index, html, 'user');
        },

        insertSttSeg: function (editorElement, text, startSeconds, audioId, newParagraph) {
            const quill = getQuillInstance(editorElement);
            if (!quill || text == null || text === '') return;
            const range = quill.getSelection(true);
            let index = range ? range.index : Math.max(0, quill.getLength() - 1);
            if (newParagraph) {
                quill.insertText(index, '\n\n', 'user');
                index += 2;
            }
            const payload = { t: String(startSeconds ?? 0), audio: audioId || '' };
            const insert = String(text) + ' ';
            quill.insertText(index, insert, { noteSttSeg: payload }, 'user');
            quill.setSelection(index + insert.length, 0, 'user');
        },

        getSttCueAtCursor: function (editorElement) {
            const quill = getQuillInstance(editorElement);
            if (!quill) return null;
            const range = quill.getSelection(true);
            let index = range ? range.index : 0;
            for (let i = index; i >= 0; i--) {
                const f = quill.getFormat(Math.max(0, i), 1);
                if (f && f.noteSttSeg) {
                    const v = f.noteSttSeg;
                    const t = parseFloat(v && v.t != null ? v.t : v);
                    if (!isNaN(t))
                        return { t: t, audio: (v && v.audio) || '' };
                }
            }
            return null;
        },

        copySelection: async function (editorElement) {
            const quill = getQuillInstance(editorElement);
            if (!quill) {
                showNoteCopyStatus('The editor is not available.', true);
                return false;
            }

            return await copyRange(quill, quill.getSelection(true));
        },

        pastePlainText: async function (editorElement) {
            const quill = getQuillInstance(editorElement);
            if (!quill) {
                showNoteCopyStatus('The editor is not available.', true);
                return false;
            }

            try {
                if (navigator.clipboard && navigator.clipboard.readText) {
                    const text = await navigator.clipboard.readText();
                    if (text) {
                        insertPlainText(quill, text);
                        showNoteCopyStatus('Pasted as plain text.', false);
                        return true;
                    }
                }
            } catch (_) {
                // Clipboard reading can be blocked; use the next paste event instead.
            }

            if (editorElement.__notePlainTextPasteTimer) clearTimeout(editorElement.__notePlainTextPasteTimer);
            editorElement.__notePlainTextPasteNext = true;
            editorElement.__notePlainTextPasteTimer = setTimeout(function () {
                editorElement.__notePlainTextPasteNext = false;
                editorElement.__notePlainTextPasteTimer = null;
            }, 10000);
            showNoteCopyStatus('Press Ctrl+V to paste as plain text.', false);
            return false;
        },

        destroyQuill: function (editorElement) {
            const quill = getQuillInstance(editorElement);
            if (editorElement.__noteSelectionCopyCleanup) editorElement.__noteSelectionCopyCleanup();
            if (editorElement.__notePlainTextPasteCleanup) editorElement.__notePlainTextPasteCleanup();
            if (!quill) return;

            if (typeof quill.off === 'function') {
                quill.off('text-change');
            }
            if (typeof quill.disable === 'function') {
                quill.disable();
            }

            delete editorElement.__quill;
        }
    };
})();