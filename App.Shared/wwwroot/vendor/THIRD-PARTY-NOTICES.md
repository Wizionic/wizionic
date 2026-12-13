# Third-party notices

The following assets are bundled locally so the desktop app does not depend on a CDN
for editor or icon rendering. They are unmodified npm distribution files, except where
noted below.

| Asset | Version | License |
|-------|---------|---------|
| Bootstrap Icons | 1.11.3 | MIT — see `bootstrap-icons/LICENSE` |
| Quill | 2.0.3 | BSD-3-Clause — see `quill/LICENSE` |
| quill-resize-image | 1.0.11 | MIT |

Local edit: in `bootstrap-icons/bootstrap-icons.css` the two `@font-face` URLs are
declared without npm's cache-busting query strings (`?dd6703…`). The desktop shell
serves files through a custom `app://` scheme whose file lookup keeps the query, so the
hashed URLs 404 and the icon font never loads. The font files themselves are unchanged.

`quill-resize-image.min.js` is loaded after `quill.js` and is used only by the Notes
editor.
