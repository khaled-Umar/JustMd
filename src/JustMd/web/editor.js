// JustMd edit mode (page side).
// Nothing here enters edit mode by itself: the editor is only shown in response to an "edit"
// message from the host, and the app bar's pencil button merely asks the host for one.
//
// Messages travel through host.js (window.JustMdHost); viewer.js passes on the ones meant for here.
//
// Host -> page: edit, exitEdit, editorCommand, requestContent, saved, documentRenamed,
// externalChange, imagePicked, imagePasted, spellResult, spellSuggestions, back. The page keeps one entry per editing
// tab (state, undo history, baseline), so background tabs can still be saved; only the shown tab
// has an EditorView.
//
// editorCommand { tabId, command, arg } names: the keys of JustMdEditor.commands listed in
// PLAIN_COMMANDS, setHeading (arg is the level as a string, "1" to "6"), and four that need the
// page's UI: setLink, insertImage and insertTable (open their popovers), toggleRtl.
//
// In the Android app the toolbar is a bar above the on-screen keyboard. What does not fit in it is in
// sheets (Style, Insert, Table, and the popovers turned into sheets), see "editing sheets". Their
// buttons carry the same data-cmd and data-table names as the toolbar's and run the same way.
//
// requestContent is answered with editorContent { tabId, requestId, markdown, rtl }, or, when
// there is nothing to hand over, with { tabId, requestId, error: 'tooLarge' | 'failed' } alone.
// With peek: true the host only looks: a later "saved" still means the last request without it.
//
// "edit" may carry draft and draftRtl, unsaved work the host has kept. The editor then starts with
// those, while markdown and rtl remain what is on disk, so the tab has unsaved changes at once. An
// entry that is still here at the same revision is shown as it is, draft or not.
//
// "edit" with plain: true is a plain-text document (Android only): markdown and draft are its text, and
// the entry is built from PM.plain. Nothing of the rich schema may then look at its state, so of the
// commands only undo and redo run. Another kind for the same tab ("Save as") is a new "edit" like any other.
//
// back { } is Android's system Back and does what Escape does. Without a shown editor it does nothing.
//
// Spelling exists only when "edit" says spelling: true. The page then sends spellCheck and, from
// its own menu, spellSuggest, spellIgnore and spellAdd; underlines change no text and no history.
// With nativeSpelling: true in "edit" the browser's own checker is left on.
//
// Page -> host for images: pickImage (the popover's Browse), and pasteImage on a Ctrl+V of an image.
// The host reads the clipboard itself and answers pasteImage with imagePasted { tabId, src } for
// saved bytes, or with imagePicked for files copied in Explorer. The Android app has no folder access
// for either, so neither is sent there.
(function () {
  'use strict';

  var viewer = window.JustMdViewer;
  var PM = window.JustMdEditor;
  var host = window.JustMdHost;

  if (!viewer) {
    return;
  }

  if (!PM) {
    // Bundle missing: stay a viewer. Hand any "edit" straight back so the host re-renders.
    document.body.classList.add('no-editor');
    viewer.setHooks({
      message: function (msg) {
        if (msg.type === 'edit' && msg.tabId > 0) {
          viewer.post({ type: 'exitEdit', tabId: msg.tabId });
        }
      },
      tabs: function () {},
      hidden: function () {}
    });
    return;
  }

  var ON_ANDROID = host.kind === 'android';
  var DIRTY_DELAY = 250;
  var SAVED_NOTE_TIME = 3000;
  // Must equal WebMessageParser.MaxMarkdownLength: the host rejects anything longer.
  var MAX_MARKDOWN_LENGTH = 8 * 1024 * 1024;
  // Must equal WebMessageParser.MaxSpellingBlocks, MaxSpellingBlockLength and MaxSpellingTextLength.
  var MAX_SPELLING_BLOCKS = 1000;
  var MAX_SPELLING_BLOCK_LENGTH = 64 * 1024;
  var MAX_SPELLING_TEXT_LENGTH = 128 * 1024;
  var SPELLING_RETRY_DELAY = 100;
  var ACTION_REPLACE = 2;
  var ACTION_DELETE = 3;
  var MIN_IMAGE_DRAG_WIDTH = 16;
  var MAX_IMAGE_WIDTH = 10000; // the size rule of insertImage and updateImage
  var PLAIN_COMMANDS = ['setParagraph', 'toggleBold', 'toggleItalic', 'toggleStrike', 'toggleCode',
    'toggleBulletList', 'toggleOrderedList', 'toggleTaskList', 'toggleBlockquote', 'setCodeBlock',
    'insertHorizontalRule', 'indent', 'outdent', 'undo', 'redo'];
  // Dry runs that tell whether the popover-opening buttons can apply at the cursor.
  var PROBES = {
    setLink: PM.commands.setLink({ href: 'x' }),
    insertImage: PM.commands.insertImage({ src: 'x' }),
    insertTable: PM.commands.insertTable(2, 2)
  };
  var MARK_BUTTONS = { toggleBold: 'strong', toggleItalic: 'em', toggleStrike: 'strike', toggleCode: 'code', setLink: 'link' };

  var el = {
    editor: document.getElementById('editor'),
    scroller: document.getElementById('scroller'),
    btnEdit: document.getElementById('btn-edit'),
    editbar: document.getElementById('editbar'),
    toolbar: document.getElementById('toolbar'),
    block: document.getElementById('tb-block'),
    tableBar: document.getElementById('table-bar'),
    banner: document.getElementById('external-banner'),
    popLink: document.getElementById('pop-link'),
    linkTextRow: document.getElementById('pop-link-text-row'),
    linkText: document.getElementById('pop-link-text'),
    linkHref: document.getElementById('pop-link-href'),
    linkTitle: document.getElementById('pop-link-title'),
    linkError: document.getElementById('pop-link-error'),
    linkOpen: document.getElementById('pop-link-open'),
    linkRemove: document.getElementById('pop-link-remove'),
    popImage: document.getElementById('pop-image'),
    imageSrc: document.getElementById('pop-image-src'),
    imageAlt: document.getElementById('pop-image-alt'),
    imageTitle: document.getElementById('pop-image-title'),
    imageWidth: document.getElementById('pop-image-width'),
    imageError: document.getElementById('pop-image-error'),
    imageRefused: document.getElementById('pop-image-refused'),
    imageApply: document.getElementById('pop-image-apply'),
    popTable: document.getElementById('pop-table'),
    tableRows: document.getElementById('pop-table-rows'),
    tableCols: document.getElementById('pop-table-cols'),
    popSpelling: document.getElementById('pop-spelling'),
    spellingItems: document.getElementById('pop-spelling-items'),
    spellingAdd: document.getElementById('pop-spelling-add'),
    // Android app only
    btnSave: document.getElementById('btn-save'),
    btnTable: document.getElementById('tb-table'),
    savedNote: document.getElementById('saved-note'),
    sheetStyle: document.getElementById('sheet-style'),
    sheetInsert: document.getElementById('sheet-insert'),
    sheetTable: document.getElementById('sheet-table'),
    sheetMore: document.getElementById('sheet-more'),
    moreRtl: document.getElementById('more-rtl')
  };
  var commandButtons = buttonsIn([el.toolbar, el.sheetStyle, el.sheetInsert], 'button[data-cmd]');
  var tableButtons = buttonsIn([el.tableBar, el.sheetTable], 'button[data-table]');

  var entries = new Map(); // tabId -> entry, see createEntry
  var activeId = 0;
  var view = null;
  var scrollerHeight = 0; // Android only, see keepCaretInView
  var editingSheet = null; // Android only, where to go on after the open sheet: { entry, doc, selection }
  var savedNoteTimer = 0;
  var openPopover = null;
  var spellMenu = null; // what #pop-spelling is showing: { tabId, error, rect, requestId }
  var spellRequests = 0; // page-global, so an id is never reused across edit sessions

  var post = viewer.post;

  function buttonsIn(parents, selector) {
    return parents.reduce(function (found, parent) {
      return found.concat(Array.prototype.slice.call(parent.querySelectorAll(selector)));
    }, []);
  }

  // ---------- entries ----------

  function parseText(text, plain) {
    return plain ? { doc: PM.plain.parse(text), baseline: null } : PM.parse(text);
  }

  function createEntry(msg) {
    var plain = msg.plain === true;
    var options = { onEscape: onEscape, underWebView: host.kind === 'webview2' };
    var parsed = parseText(typeof msg.markdown === 'string' ? msg.markdown : '', plain);
    var draft = parseDraft(msg);
    var start = draft || parsed;
    var state = PM.EditorState.create({
      schema: plain ? PM.plain.schema : PM.schema,
      doc: start.doc,
      plugins: plain ? PM.plain.plugins(options) : PM.basePlugins(options).concat(spellingPlugins(msg))
    });
    return {
      tabId: msg.tabId,
      revision: msg.revision,
      plain: plain,
      state: state,
      // Of the text the editor starts with: its blocks refer to their own source lines, not the saved file's.
      baseline: start.baseline,
      rtl: draft ? !!msg.draftRtl : !!msg.rtl,
      nativeSpelling: msg.nativeSpelling === true,
      // What is on disk. Kept apart from the baseline: serialising against the original baseline
      // stays correct after a save, and the undo history survives it.
      savedDoc: parsed.doc,
      savedRtl: !!msg.rtl,
      pendingSave: null,
      postedDirty: false,
      dirtyTimer: 0,
      scrollTop: 0,
      imageBase: typeof msg.imageBase === 'string' ? msg.imageBase : null,
      untitled: msg.untitled === true,
      externalChange: false,
      listed: false
    };
  }

  // The unsaved text to start with, or null to start with the saved one.
  function parseDraft(msg) {
    if (typeof msg.draft !== 'string') {
      return null;
    }
    if (msg.plain === true) {
      return parseText(msg.draft, true); // any text will do, so there is nothing to fall back to
    }
    try {
      return PM.parse(msg.draft);
    } catch (e) {
      console.error(e);
    }
    // Showing the saved text instead would look like "no unsaved changes", and the host would then
    // drop its only copy of the draft. Keep the words, as one code block, even if the formatting is lost.
    try {
      var fence = '`'.repeat(Math.max(3, longestRun(msg.draft, '`') + 1));
      return PM.parse(fence + '\n' + msg.draft + '\n' + fence + '\n');
    } catch (e) {
      console.error(e);
      return null;
    }
  }

  function longestRun(text, ch) {
    var longest = 0;
    var run = 0;
    for (var i = 0; i < text.length; i++) {
      run = text[i] === ch ? run + 1 : 0;
      longest = Math.max(longest, run);
    }
    return longest;
  }

  function spellingPlugins(msg) {
    if (msg.spelling !== true) {
      return [];
    }
    return [PM.spelling.plugin({
      request: function (blocks, scan) {
        var requestId = ++spellRequests;
        post({ type: 'spellCheck', tabId: msg.tabId, requestId: requestId, scan: scan, blocks: blocks });
        return requestId;
      },
      maxBlocks: MAX_SPELLING_BLOCKS,
      maxBlockLength: MAX_SPELLING_BLOCK_LENGTH,
      maxRequestLength: MAX_SPELLING_TEXT_LENGTH
    })];
  }

  function dropEntry(tabId) {
    var entry = entries.get(tabId);
    if (entry) {
      clearTimeout(entry.dirtyTimer);
      entries.delete(tabId);
    }
  }

  function isDirty(entry) {
    return entry.rtl !== entry.savedRtl || !entry.state.doc.eq(entry.savedDoc);
  }

  function reportDirty(entry, always) {
    clearTimeout(entry.dirtyTimer);
    entry.dirtyTimer = 0;
    var dirty = isDirty(entry);
    if (always || dirty !== entry.postedDirty) {
      entry.postedDirty = dirty;
      post({ type: 'editorDirty', tabId: entry.tabId, dirty: dirty });
      syncSaveState();
    }
  }

  // Becoming dirty is reported at once: the host decides from this flag whether closing the tab
  // needs a prompt, so a debounce here could lose the last keystrokes. Only the way back waits.
  function noteChange(entry) {
    if (!entry.postedDirty) {
      reportDirty(entry);
      return;
    }
    clearTimeout(entry.dirtyTimer);
    entry.dirtyTimer = setTimeout(function () { reportDirty(entry); }, DIRTY_DELAY);
  }

  // ---------- the view ----------

  function attach(entry, top, placeCursor) {
    detach();
    activeId = entry.tabId;
    viewer.showEditor(entry.tabId, entry.imageBase);
    var attributes = { 'aria-label': 'Document editor', spellcheck: entry.nativeSpelling ? 'true' : 'false' };
    if (entry.plain) {
      attributes.class = 'plain-text';
    }
    view = new PM.EditorView({ mount: el.editor }, {
      state: entry.state,
      dispatchTransaction: dispatchTransaction,
      nodeViews: entry.plain ? undefined : nodeViews,
      // A tap only places the cursor; on a phone the Link and Insert buttons open the forms.
      handleClick: ON_ANDROID || entry.plain ? undefined : onEditorClick,
      handlePaste: entry.plain ? undefined : onPaste,
      attributes: attributes
    });
    applyDirection(entry);
    el.scroller.scrollTop = top;
    if (placeCursor && top > 0) {
      placeCursorInView();
    }
    syncBanner();
    syncToolbar();
    syncSaveState();
    view.focus();
  }

  // Stores the tab's scroll position and removes the view. The entry itself stays.
  function detach() {
    closePopover(false);
    dropEditingSheet();
    showSavedNote(false);
    viewer.setUnsaved(false);
    el.tableBar.hidden = true;
    el.banner.hidden = true;
    if (!view) {
      return;
    }
    var entry = entries.get(activeId);
    if (entry) {
      entry.scrollTop = el.scroller.scrollTop;
      if (entry.dirtyTimer) {
        reportDirty(entry);
      }
    }
    view.destroy();
    view = null;
    activeId = 0;
  }

  // Entered from a scrolled view: the first keystroke must not jump back to the top of the document.
  function placeCursorInView() {
    var box = el.editor.getBoundingClientRect();
    var top = el.scroller.getBoundingClientRect().top;
    var found = view.posAtCoords({ left: box.left + box.width / 2, top: top + 24 });
    if (found) {
      view.dispatch(view.state.tr.setSelection(PM.TextSelection.near(view.state.doc.resolve(found.pos))));
    }
  }

  // The on-screen keyboard and the banner shrink the document: a caret that was visible must not
  // end up behind them. One the user had scrolled away from stays where it is.
  function keepCaretInView() {
    var box = el.scroller.getBoundingClientRect();
    var previous = scrollerHeight;
    scrollerHeight = box.height;
    if (!view || !view.hasFocus() || box.height >= previous) {
      return;
    }
    var caret = caretRect();
    if (caret.top - box.top < previous && caret.bottom > box.bottom) {
      view.dispatch(view.state.tr.scrollIntoView());
    }
  }

  function applyDirection(entry) {
    if (entry.rtl) {
      el.editor.setAttribute('dir', 'rtl');
    } else {
      el.editor.removeAttribute('dir');
    }
  }

  function dispatchTransaction(tr) {
    var entry = entries.get(activeId);
    var previous = view.state;
    var next = previous.apply(tr);
    view.updateState(next);
    if (!entry) {
      return;
    }
    entry.state = next;
    if (next.doc !== previous.doc) {
      noteChange(entry);
    }
    if (next.doc !== previous.doc || next.selection !== previous.selection) {
      closeStalePopover(next, next.doc !== previous.doc);
    }
    syncToolbar();
  }

  function onEditorClick(editorView, pos, event) {
    var target = event.target;
    // The selection settles after this handler returns.
    setTimeout(function () { showContextPopover(target); }, 0);
    return false;
  }

  function showContextPopover(target) {
    if (!view || openPopover || !target || !target.closest) {
      return;
    }
    if (target.closest('a') && view.state.selection.empty && PM.queries.linkAt(view.state)) {
      openLinkPopover(caretRect(), false);
    } else if (target.tagName === 'IMG' && selectedImage()) {
      openImagePopover(target.getBoundingClientRect(), false);
    }
  }

  // A file item with no type is one the browser has no MIME type for: the host decides by extension.
  function isImageFile(file) {
    return !file.type || /^image\//.test(file.type);
  }

  function clipboardHasImage(data) {
    var items = Array.prototype.slice.call(data.items || []);
    return items.some(function (item) { return item.kind === 'file' && isImageFile(item); })
      || Array.prototype.slice.call(data.files || []).some(isImageFile);
  }

  // An image is pasted as a file only when there is no text next to it, so that a selection copied
  // from Excel or Word (which also offer a picture of it) keeps pasting as text.
  function onPaste(editorView, event) {
    if (ON_ANDROID) {
      return false;
    }
    var data = event.clipboardData;
    if (!data || (data.getData('text/plain') || '').trim() !== '' || !clipboardHasImage(data) || !PROBES.insertImage(editorView.state)) {
      return false;
    }
    // Otherwise a copied file, which comes back as imagePicked, would land in the popover's Source field.
    closePopover(false);
    post({ type: 'pasteImage', tabId: activeId });
    return true;
  }

  // ---------- node views ----------

  // The URL to show for a raw Markdown image source, or null for a placeholder.
  function displayUrl(raw) {
    if (!raw || !PM.isSafeImageSrc(raw)) {
      return null;
    }
    var url = viewer.localImageUrl(raw);
    if (url === undefined) {
      return /^https?:/i.test(raw) ? raw : null;
    }
    return url;
  }

  function withAttrs(node, changes) {
    return Object.assign({}, node.attrs, changes);
  }

  // updateImage replaces the node, which on its own would turn a selected image back into a caret.
  function updateImageAt(editorView, pos, attrs) {
    var state = editorView.state;
    return PM.commands.updateImage(pos, attrs)(state, function (tr) {
      editorView.dispatch(tr.setSelection(state.selection.getBookmark().resolve(tr.doc)));
    });
  }

  function ImageView(node, editorView, getPos) {
    var self = this;
    var box = document.createElement('span');
    box.className = 'image-box';
    var img = document.createElement('img');
    img.setAttribute('decoding', 'async');
    img.setAttribute('referrerpolicy', 'no-referrer');
    img.addEventListener('error', function () { img.classList.add('image-missing'); });
    var handle = document.createElement('span');
    handle.className = 'image-handle';
    handle.contentEditable = 'false';
    handle.setAttribute('aria-hidden', 'true');
    handle.title = 'Drag to resize, double-click for the original size';
    box.appendChild(img);
    box.appendChild(handle);
    this.dom = box;
    this.img = img;
    this.handle = handle;
    this.editorView = editorView;
    this.getPos = getPos;
    this.drag = null;
    this.url = null;

    handle.addEventListener('pointerdown', function (e) {
      if (e.button === 0) {
        e.preventDefault();
        self.startDrag(e);
      }
    });
    handle.addEventListener('pointermove', function (e) {
      if (self.drag && e.pointerId === self.drag.pointerId) {
        self.moveDrag(e);
      }
    });
    handle.addEventListener('pointerup', function (e) {
      if (self.drag && e.pointerId === self.drag.pointerId) {
        self.endDrag(true);
      }
    });
    handle.addEventListener('pointercancel', function (e) {
      if (self.drag && e.pointerId === self.drag.pointerId) {
        self.endDrag(false);
      }
    });
    handle.addEventListener('dblclick', function (e) {
      e.preventDefault();
      if (self.node.attrs.width !== null || self.node.attrs.height !== null) {
        self.resize({ width: null, height: null });
      }
    });
    // ProseMirror makes the selected box draggable, and the browser would move it instead.
    box.addEventListener('dragstart', function (e) {
      if (self.drag) {
        e.preventDefault();
      }
    });
    this.show(node);
  }
  ImageView.prototype.show = function (node) {
    var img = this.img;
    var raw = node.attrs.src || '';
    var url = displayUrl(raw);
    img.alt = node.attrs.alt || raw;
    img.title = node.attrs.title || raw;
    // Only for a new source: setting it again reloads the image, and a load that failed stays failed.
    if (url !== this.url || !this.node) {
      img.classList.toggle('image-missing', !url);
      if (url) {
        img.src = url;
      } else {
        img.removeAttribute('src');
      }
      this.url = url;
    }
    this.node = node;
    if (!this.drag) {
      this.showSize();
    }
  };
  ImageView.prototype.showSize = function () {
    var img = this.img;
    ['width', 'height'].forEach(function (name) {
      var value = this.node.attrs[name];
      if (value === null || value === undefined) {
        img.removeAttribute(name);
      } else {
        img.setAttribute(name, value);
      }
    }, this);
  };
  // The drag is measured from where it started, not from the image's left edge: in an RTL line (or
  // a centred one) the left edge moves as the image grows, and the width would run away from the pointer.
  ImageView.prototype.startDrag = function (e) {
    closePopover(false); // the cancelled pointerdown means the document's mousedown listener hears nothing
    this.handle.setPointerCapture(e.pointerId);
    this.drag = {
      pointerId: e.pointerId,
      startX: e.clientX,
      startWidth: parseFloat(getComputedStyle(this.img).width) || this.img.getBoundingClientRect().width,
      width: null
    };
  };
  ImageView.prototype.moveDrag = function (e) {
    var drag = this.drag;
    if (drag.width === null && e.clientX === drag.startX) {
      return;
    }
    drag.width = Math.max(MIN_IMAGE_DRAG_WIDTH, Math.min(MAX_IMAGE_WIDTH, Math.round(drag.startWidth + e.clientX - drag.startX)));
    this.img.setAttribute('width', drag.width);
  };
  ImageView.prototype.endDrag = function (commit) {
    var drag = this.drag;
    this.drag = null;
    if (this.handle.hasPointerCapture(drag.pointerId)) {
      this.handle.releasePointerCapture(drag.pointerId);
    }
    // Past the column max-width caps what is shown: store what the user saw, not where the pointer went.
    var width = drag.width === null ? null : Math.min(drag.width, Math.round(parseFloat(getComputedStyle(this.img).width)) || drag.width);
    if (commit && width !== null && width !== this.node.attrs.width) {
      this.resize({ width: width, height: null });
    }
    // After a commit this.node is the new node; after a refusal or a cancel it undoes the live width.
    this.showSize();
  };
  ImageView.prototype.resize = function (attrs) {
    var pos = this.getPos();
    return typeof pos === 'number' && updateImageAt(this.editorView, pos, attrs);
  };
  ImageView.prototype.update = function (node) {
    if (node.type !== this.node.type) {
      return false;
    }
    this.show(node);
    return true;
  };
  ImageView.prototype.stopEvent = function (e) {
    return e.target === this.handle;
  };
  ImageView.prototype.ignoreMutation = function () { return true; };
  ImageView.prototype.destroy = function () {
    this.drag = null;
  };

  function htmlSource(node) {
    return typeof node.attrs.source === 'string' ? node.attrs.source : node.textContent;
  }

  // Read-only preview of a raw HTML block; the source stays verbatim in the node.
  function HtmlBlockView(node) {
    var dom = document.createElement('div');
    dom.className = 'editor-html-block';
    dom.contentEditable = 'false';
    var label = document.createElement('span');
    label.className = 'editor-html-label';
    label.textContent = 'HTML';
    var preview = document.createElement('div');
    dom.appendChild(label);
    dom.appendChild(preview);
    this.dom = dom;
    this.preview = preview;
    this.show(node);
  }
  HtmlBlockView.prototype.show = function (node) {
    var source = htmlSource(node);
    var fragment = viewer.sanitize(source);
    if (fragment && fragment.hasChildNodes()) {
      this.preview.className = '';
      this.preview.replaceChildren(fragment);
    } else {
      // Nothing visible survives (a comment, say), or no sanitiser: show the source as text.
      this.preview.className = 'editor-html-source';
      this.preview.textContent = source;
    }
    this.node = node;
  };
  HtmlBlockView.prototype.update = function (node) {
    if (node.type !== this.node.type) {
      return false;
    }
    if (htmlSource(node) !== htmlSource(this.node)) {
      this.show(node);
    }
    this.node = node;
    return true;
  };
  HtmlBlockView.prototype.ignoreMutation = function () { return true; };

  function HtmlInlineView(node) {
    var dom = document.createElement('span');
    dom.className = 'editor-html-chip';
    dom.contentEditable = 'false';
    dom.dir = 'ltr';
    dom.textContent = htmlSource(node);
    this.dom = dom;
  }
  HtmlInlineView.prototype.ignoreMutation = function () { return true; };

  function ListItemView(node, editorView, getPos) {
    var li = document.createElement('li');
    this.dom = li;
    this.node = node;
    if (node.attrs.checked === null || node.attrs.checked === undefined) {
      this.contentDOM = li;
      return;
    }

    var self = this;
    var check = document.createElement('input');
    check.type = 'checkbox';
    check.contentEditable = 'false';
    check.checked = !!node.attrs.checked;
    check.setAttribute('aria-label', 'Done');
    // Keeps the focus in the document. The click itself is not cancelled: that would make the
    // browser restore the old checked value after this handler has updated it.
    check.addEventListener('mousedown', function (e) { e.preventDefault(); });
    check.addEventListener('click', function () {
      var pos = getPos();
      if (typeof pos === 'number') {
        editorView.dispatch(editorView.state.tr.setNodeMarkup(pos, null, withAttrs(self.node, { checked: !self.node.attrs.checked })));
      }
    });
    var body = document.createElement('div');
    body.className = 'task-body';
    li.className = 'task-list-item';
    li.appendChild(check);
    li.appendChild(body);
    this.check = check;
    this.contentDOM = body;
  }
  ListItemView.prototype.update = function (node) {
    var wasTask = !!this.check;
    var isTask = node.attrs.checked !== null && node.attrs.checked !== undefined;
    if (node.type !== this.node.type || wasTask !== isTask) {
      return false;
    }
    if (this.check) {
      this.check.checked = !!node.attrs.checked;
    }
    this.node = node;
    return true;
  };
  ListItemView.prototype.stopEvent = function (e) {
    return !!this.check && e.target === this.check;
  };

  function CodeBlockView(node, editorView, getPos) {
    var self = this;
    var wrap = document.createElement('div');
    wrap.className = 'code-block';
    var pre = document.createElement('pre');
    var code = document.createElement('code');
    pre.appendChild(code);
    var field = document.createElement('input');
    field.type = 'text';
    field.className = 'code-lang-field';
    field.dir = 'ltr';
    field.placeholder = 'language';
    field.spellcheck = false;
    field.autocomplete = 'off';
    field.setAttribute('aria-label', 'Code language');
    field.value = node.attrs.params || '';
    field.addEventListener('change', function () {
      var params = field.value.replace(/[`\r\n]/g, '').trim();
      var pos = getPos();
      if (typeof pos === 'number' && params !== (self.node.attrs.params || '')) {
        editorView.dispatch(editorView.state.tr.setNodeMarkup(pos, null, withAttrs(self.node, { params: params })));
      }
    });
    field.addEventListener('keydown', function (e) {
      if (e.key === 'Enter') {
        e.preventDefault();
        field.blur();
        editorView.focus();
      }
    });
    wrap.appendChild(pre);
    wrap.appendChild(field);
    this.dom = wrap;
    this.contentDOM = code;
    this.field = field;
    this.node = node;
  }
  CodeBlockView.prototype.update = function (node) {
    if (node.type !== this.node.type) {
      return false;
    }
    if (document.activeElement !== this.field) {
      this.field.value = node.attrs.params || '';
    }
    this.node = node;
    return true;
  };
  CodeBlockView.prototype.stopEvent = function (e) {
    return e.target === this.field;
  };

  var nodeViews = {
    image: function (node, editorView, getPos) { return new ImageView(node, editorView, getPos); },
    html_block: function (node) { return new HtmlBlockView(node); },
    html_inline: function (node) { return new HtmlInlineView(node); },
    list_item: function (node, editorView, getPos) { return new ListItemView(node, editorView, getPos); },
    code_block: function (node, editorView, getPos) { return new CodeBlockView(node, editorView, getPos); }
  };

  // ---------- commands ----------

  function plainCommand(name, arg) {
    if (name === 'setHeading') {
      var level = parseInt(arg, 10); // HostMessage.Arg is a string
      return level >= 1 && level <= 6 ? PM.commands.setHeading(level) : null;
    }
    return PLAIN_COMMANDS.indexOf(name) >= 0 ? PM.commands[name] : null;
  }

  function isPlainShown() {
    var entry = entries.get(activeId);
    return !!entry && entry.plain;
  }

  function runCommand(name, arg, trigger) {
    if (isPlainShown() && name !== 'undo' && name !== 'redo') {
      return;
    }
    if (!view || (PROBES[name] && !PROBES[name](view.state))) {
      return;
    }
    switch (name) {
      case 'setLink':
        openLinkPopover(trigger ? trigger.getBoundingClientRect() : caretRect(), true);
        return;
      case 'insertImage':
        openImagePopover(trigger ? trigger.getBoundingClientRect() : caretRect(), true);
        return;
      case 'insertTable':
        openTablePopover(trigger ? trigger.getBoundingClientRect() : caretRect());
        return;
      case 'toggleRtl':
        toggleRtl();
        return;
    }
    var command = plainCommand(name, arg);
    if (command) {
      closePopover(false);
      command(view.state, view.dispatch, view);
      view.focus();
    }
  }

  function runTableCommand(name) {
    if (view) {
      PM.commands.table[name](view.state, view.dispatch, view);
      view.focus();
    }
  }

  function onEditorCommand(msg) {
    if (!view || (msg.tabId && msg.tabId !== activeId)) {
      return;
    }
    // A text field has the focus: the shortcut is meant for the field, not the document.
    var focused = document.activeElement;
    if (focused && focused.tagName === 'INPUT' && focused.type !== 'checkbox') {
      if (msg.command === 'undo' || msg.command === 'redo') {
        document.execCommand(msg.command);
      }
      return;
    }
    runCommand(msg.command, msg.arg, null);
  }

  function toggleRtl() {
    var entry = entries.get(activeId);
    if (entry) {
      entry.rtl = !entry.rtl;
      applyDirection(entry);
      noteChange(entry);
      syncToolbar();
      if (!viewer.sheets.current()) { // the Android app's switch for this is in a sheet, which stays open
        view.focus();
      }
    }
  }

  // Runs against the shown view, or directly against a background tab's state.
  function execOn(entry, command) {
    if (entry.tabId === activeId && view) {
      return command(view.state, view.dispatch, view);
    }
    return command(entry.state, function (tr) {
      entry.state = entry.state.apply(tr);
      noteChange(entry);
    });
  }

  // Like execOn for what changes no text, so it never counts as a change to the tab. Waits out an
  // IME composition: redrawing around the text being composed can disturb it.
  function proofOn(entry, make) {
    var tr;
    if (entry.tabId !== activeId || !view) {
      tr = make(entry.state);
      if (tr) {
        entry.state = entry.state.apply(tr);
      }
    } else if (view.composing) {
      setTimeout(function () {
        if (entries.get(entry.tabId) === entry) {
          proofOn(entry, make);
        }
      }, SPELLING_RETRY_DELAY);
    } else {
      tr = make(view.state);
      if (tr) {
        view.dispatch(tr);
      }
    }
  }

  // ---------- toolbar ----------

  function nearest(state, test) {
    var $from = state.selection.$from;
    for (var depth = $from.depth; depth > 0; depth--) {
      var node = $from.node(depth);
      if (test(node)) {
        return node;
      }
    }
    return null;
  }

  function syncToolbar() {
    if (!view) {
      return;
    }
    var state = view.state;
    var entry = entries.get(activeId);
    var plain = isPlainShown();
    el.toolbar.classList.toggle('plain', plain);
    if (plain) {
      commandButtons.forEach(function (button) {
        var name = button.dataset.cmd;
        button.disabled = (name !== 'undo' && name !== 'redo') || !PM.commands[name](state);
      });
      el.btnTable.hidden = true;
      return;
    }
    var marks = PM.queries.activeMarks(state);
    var blockType = PM.queries.blockType(state);
    var list = nearest(state, function (n) { return n.type.name === 'bullet_list' || n.type.name === 'ordered_list'; });
    var item = nearest(state, function (n) { return n.type.name === 'list_item'; });
    var task = !!item && item.attrs.checked !== null && item.attrs.checked !== undefined;
    var pressed = {
      toggleBulletList: !!list && list.type.name === 'bullet_list' && !task,
      toggleOrderedList: !!list && list.type.name === 'ordered_list',
      toggleTaskList: task,
      toggleBlockquote: !!nearest(state, function (n) { return n.type.name === 'blockquote'; }),
      setCodeBlock: blockType === 'code_block',
      toggleRtl: !!entry && entry.rtl
    };

    commandButtons.forEach(function (button) {
      var name = button.dataset.cmd;
      var command = plainCommand(name, button.dataset.arg) || PROBES[name];
      if (command) {
        button.disabled = !command(state);
      }
      if (name === 'setParagraph' || name === 'setHeading') {
        var current = blockType === (name === 'setHeading' ? 'heading-' + button.dataset.arg : 'paragraph');
        button.setAttribute('aria-pressed', current ? 'true' : 'false');
        button.disabled = button.disabled && !current; // the command has nothing to do there, but it is the answer
      }
      if (MARK_BUTTONS[name]) {
        button.setAttribute('aria-pressed', marks.has(MARK_BUTTONS[name]) ? 'true' : 'false');
      } else if (name in pressed) {
        button.setAttribute('aria-pressed', pressed[name] ? 'true' : 'false');
      }
    });

    el.block.value = /^(paragraph|heading-[1-6])$/.test(blockType) ? blockType : '';

    var inTable = PM.queries.inTable(state);
    el.tableBar.hidden = ON_ANDROID || !inTable;
    if (inTable && el.btnTable.hidden) {
      el.toolbar.scrollLeft = 0; // where the button for it appears
    }
    el.btnTable.hidden = !inTable;
    if (inTable) {
      tableButtons.forEach(function (button) {
        button.disabled = !PM.commands.table[button.dataset.table](state);
      });
    }
  }

  function syncBanner() {
    var entry = entries.get(activeId);
    el.banner.hidden = !entry || !entry.externalChange;
  }

  // The Android app's top bar: a dot before the name, and Save filled while there is something to save.
  function syncSaveState() {
    var entry = entries.get(activeId);
    if (ON_ANDROID && entry) {
      viewer.setUnsaved(entry.postedDirty);
      el.btnSave.classList.toggle('btn-primary', entry.postedDirty || entry.untitled);
    }
  }

  function showSavedNote(show) {
    clearTimeout(savedNoteTimer);
    el.savedNote.textContent = show ? 'Saved' : '';
    if (show) {
      savedNoteTimer = setTimeout(function () { showSavedNote(false); }, SAVED_NOTE_TIME);
    }
  }

  // ---------- popovers ----------

  function caretRect() {
    try {
      return view.coordsAtPos(view.state.selection.from);
    } catch (e) {
      return el.toolbar.getBoundingClientRect();
    }
  }

  function showPopover(popover, rect, focusTarget) {
    closePopover(false);
    if (ON_ANDROID && popover !== el.popSpelling) {
      openEditingSheet(popover, true, focusTarget);
    } else {
      popover.hidden = false;
      openPopover = popover;
      placePopover(popover, rect);
    }
    if (focusTarget) {
      focusTarget.focus();
      focusTarget.select();
    }
  }

  function placePopover(popover, rect) {
    var width = popover.offsetWidth;
    var height = popover.offsetHeight;
    var left = Math.max(8, Math.min(rect.left, window.innerWidth - width - 8));
    var top = rect.bottom + 6;
    if (top + height > window.innerHeight - 8) {
      top = Math.max(8, rect.top - height - 6);
    }
    popover.style.left = Math.round(left) + 'px';
    popover.style.top = Math.round(top) + 'px';
  }

  function closePopover(refocus) {
    if (openPopover) {
      openPopover.hidden = true;
      openPopover = null;
      if (refocus && view) {
        view.focus();
      }
    }
  }

  // After a button of a form has done its work.
  function closeForm() {
    if (!ON_ANDROID) {
      closePopover(true);
    } else if (editingSheet) {
      viewer.sheets.close('pick');
    }
  }

  function showFormError(error, field) {
    error.hidden = false;
    if (field) {
      field.focus();
    }
    if (ON_ANDROID) {
      error.scrollIntoView({ block: 'nearest' }); // above the keyboard a form shows little more than one field
    }
  }

  function popoverHasFocus() {
    return !!openPopover && openPopover.contains(document.activeElement);
  }

  // A popover opened by clicking a link or image goes away once the cursor has moved on.
  function closeStalePopover(state, docChanged) {
    if (!openPopover || popoverHasFocus()) {
      return;
    }
    var stale = docChanged
      || (openPopover === el.popLink && !PM.queries.linkAt(state))
      || (openPopover === el.popImage && !PM.queries.imageAt(state))
      || openPopover === el.popTable
      || (openPopover === el.popSpelling && !isWordSelected(state));
    if (stale) {
      closePopover(false);
    }
  }

  function openLinkPopover(rect, focus) {
    var link = PM.queries.linkAt(view.state);
    var askText = !link && view.state.selection.empty;
    el.linkHref.value = link ? link.href || '' : '';
    el.linkTitle.value = link ? link.title || '' : '';
    el.linkText.value = '';
    el.linkTextRow.hidden = !askText;
    el.linkError.hidden = true;
    el.linkOpen.hidden = !link;
    el.linkRemove.hidden = !link;
    showPopover(el.popLink, rect, focus ? (askText ? el.linkText : el.linkHref) : null);
  }

  function applyLink() {
    var href = el.linkHref.value.trim();
    if (!href || !PM.isSafeHref(href)) {
      showFormError(el.linkError, el.linkHref);
      return;
    }
    var attrs = { href: href, title: el.linkTitle.value.trim() || null };
    var link = PM.queries.linkAt(view.state);
    var selection = view.state.selection;

    if (!link && selection.empty) {
      // One transaction, so a single undo removes the text together with its link.
      var marks = PM.schema.marks.link.create(attrs).addToSet(selection.$from.marks());
      view.dispatch(view.state.tr.insert(selection.from, PM.schema.text(el.linkText.value || href, marks)));
    } else {
      PM.commands.setLink(attrs)(view.state, view.dispatch, view);
    }
    closeForm();
  }

  function removeLink() {
    PM.commands.removeLink(view.state, view.dispatch, view);
    closeForm();
  }

  // The existing "link" message: LinkClassifier and ExternalLinkDialog stay the only way out.
  function openLink() {
    var link = PM.queries.linkAt(view.state);
    closeForm();
    if (link && link.href) {
      post({ type: 'link', href: link.href });
    }
  }

  // queries.imageAt also answers for a caret next to an image, where the button must still insert.
  function selectedImage() {
    return view.state.selection.node ? PM.queries.imageAt(view.state) : null;
  }

  function openImagePopover(rect, focus) {
    var image = selectedImage();
    el.imageSrc.value = image ? image.attrs.src || '' : '';
    el.imageAlt.value = image ? image.attrs.alt || '' : '';
    el.imageTitle.value = image ? image.attrs.title || '' : '';
    el.imageWidth.value = image && image.attrs.width !== null ? image.attrs.width : '';
    el.imageError.hidden = true;
    el.imageRefused.hidden = true;
    el.imageApply.textContent = image ? 'Apply' : 'Insert';
    showPopover(el.popImage, rect, focus ? el.imageSrc : null);
  }

  function applyImage() {
    var src = el.imageSrc.value.trim();
    el.imageRefused.hidden = true;
    el.imageError.hidden = true;
    if (!src || !PM.isSafeImageSrc(src)) {
      showFormError(el.imageError, el.imageSrc);
      return;
    }
    var image = selectedImage();
    var width = el.imageWidth.value === '' ? null : clampField(el.imageWidth, 1, MAX_IMAGE_WIDTH, null);
    var attrs = { src: src, alt: el.imageAlt.value.trim() || null, title: el.imageTitle.value.trim() || null, width: width };
    if (width !== (image ? image.attrs.width : null)) {
      attrs.height = null;
    }
    var done = image ? updateImageAt(view, image.pos, attrs) : PM.commands.insertImage(attrs)(view.state, view.dispatch, view);
    if (!done) {
      // The popover stays open with everything the user typed.
      showFormError(el.imageRefused, null);
      return;
    }
    closeForm();
  }

  function onImagePicked(msg) {
    var entry = entries.get(msg.tabId || activeId);
    if (!entry || entry.plain || typeof msg.src !== 'string' || !msg.src) {
      return;
    }
    if (entry.tabId === activeId && openPopover === el.popImage) {
      el.imageSrc.value = msg.src;
      if (!el.imageAlt.value && msg.alt) {
        el.imageAlt.value = msg.alt;
      }
      el.imageSrc.focus();
      return;
    }
    if (PM.isSafeImageSrc(msg.src)) {
      execOn(entry, PM.commands.insertImage({ src: msg.src, alt: msg.alt || null, title: null }));
    }
  }

  function onImagePasted(msg) {
    var entry = entries.get(msg.tabId);
    if (!entry || entry.plain || typeof msg.src !== 'string' || !PM.isSafeImageSrc(msg.src)) {
      return;
    }
    var shown = entry.tabId === activeId && !!view;
    if (shown) {
      closePopover(false);
    }
    execOn(entry, PM.commands.insertImage({ src: msg.src, alt: null, title: null }));
    if (shown) {
      view.focus();
    }
  }

  function openTablePopover(rect) {
    showPopover(el.popTable, rect, el.tableRows);
  }

  function clampField(input, min, max, fallback) {
    var value = parseInt(input.value, 10);
    return isNaN(value) ? fallback : Math.max(min, Math.min(max, value));
  }

  function applyTable() {
    var rows = clampField(el.tableRows, 1, 100, 3);
    var cols = clampField(el.tableCols, 1, 30, 3);
    PM.commands.insertTable(rows, cols)(view.state, view.dispatch, view);
    closeForm();
  }

  // ---------- editing sheets (Android app only) ----------

  // A sheet takes the focus from the text, which hides the on-screen keyboard. Closing it, in whatever
  // way, goes back to the same selection, and with the focus the keyboard returns. One sheet may open
  // the next (Insert, then Image): the way back stays that of the first.
  function rememberEditing() {
    editingSheet = { entry: entries.get(activeId), doc: view.state.doc, selection: view.state.selection };
  }

  function openEditingSheet(element, form, focusTarget) {
    if (!viewer.sheets.current()) {
      rememberEditing();
    }
    viewer.sheets.open(element, { form: form, focus: focusTarget, returnFocus: resumeEditing });
  }

  function resumeEditing() {
    var from = editingSheet;
    editingSheet = null;
    if (!from || !view || entries.get(activeId) !== from.entry) {
      return; // the sheet belonged to another document
    }
    // A changed document has moved the selection along already.
    if (view.state.doc === from.doc && !view.state.selection.eq(from.selection)) {
      view.dispatch(view.state.tr.setSelection(from.selection));
    }
    view.focus();
  }

  // The editor goes away. The Documents sheet may stay: it is where the user switches and closes documents.
  function dropEditingSheet() {
    if (editingSheet || (view && viewer.sheets.current() === el.sheetMore)) {
      editingSheet = null;
      viewer.sheets.close('gone');
    }
  }

  // Takes the place of the More sheet, but goes back to the text like the editing sheets: as with Save,
  // the document stays open. If the kind changes, the host sends an "edit" for it.
  function chooseSaveAs() {
    var entry = entries.get(activeId);
    if (!entry) {
      return;
    }
    rememberEditing();
    viewer.chooseFormat('Save as',
      { label: 'Markdown (.md)', note: entry.plain ? 'The text can then be formatted' : 'Keeps the formatting' },
      { label: 'Plain text (.txt)', note: entry.plain ? 'Only text, as it is now' : 'The formatting is removed' },
      function (format) { post({ type: 'saveAs', tabId: entry.tabId, format: format }); },
      resumeEditing);
  }

  function onSheetClick(e) {
    var button = e.target.closest('button[data-cmd], button[data-table]');
    if (!button || !view) {
      return;
    }
    if (PROBES[button.dataset.cmd]) {
      runCommand(button.dataset.cmd, null, button); // opens a form, which replaces this sheet
      return;
    }
    viewer.sheets.close('pick'); // first, so that the command finds the selection in place
    if (button.dataset.table) {
      runTableCommand(button.dataset.table);
    } else {
      runCommand(button.dataset.cmd, button.dataset.arg, button);
    }
  }

  // Turns a popover into a sheet: a heading, the fields in a part that scrolls, and the buttons in
  // one that stays in view, with Cancel in front.
  function makeFormSheet(popover) {
    var title = document.createElement('h2');
    title.id = popover.id + '-heading';
    title.className = 'sheet-title';
    title.textContent = popover.getAttribute('aria-label');
    var head = document.createElement('div');
    head.className = 'sheet-head';
    head.appendChild(title);

    var body = document.createElement('div');
    body.className = 'sheet-body';
    var foot = popover.children[popover.children.length - 1];
    Array.prototype.slice.call(popover.children, 0, -1).forEach(function (child) { body.appendChild(child); });
    var cancel = document.createElement('button');
    cancel.type = 'button';
    cancel.className = 'btn';
    cancel.textContent = 'Cancel';
    cancel.setAttribute('data-sheet-close', '');
    foot.insertBefore(cancel, foot.children[0]);
    foot.className = 'sheet-foot';

    popover.insertBefore(head, foot);
    popover.insertBefore(body, foot);
    popover.className = 'sheet sheet-form';
    popover.tabIndex = -1;
    popover.setAttribute('aria-modal', 'true');
    popover.removeAttribute('aria-label');
    popover.setAttribute('aria-labelledby', title.id);
  }

  // ---------- spelling menu ----------

  // The menu selects its word, and the browser reports selections late: only a different one is news.
  function isWordSelected(state) {
    return !!spellMenu && state.selection.from === spellMenu.error.from && state.selection.to === spellMenu.error.to;
  }

  function wordRect(error) {
    var start = view.coordsAtPos(error.from);
    var end = view.coordsAtPos(error.to);
    return {
      left: Math.min(start.left, end.left),
      right: Math.max(start.right, end.right),
      top: Math.min(start.top, end.top),
      bottom: Math.max(start.bottom, end.bottom)
    };
  }

  // The caret rule hides the underline of a word the caret stands at the end of, and that word is
  // still misspelled: there the mouse position decides, as there is no element to go by.
  function spellingErrorFor(event) {
    var selection = view.state.selection;
    var target = event.target && event.target.closest ? event.target.closest('.spell-error') : null;
    if (target) {
      // One position in: at the boundary of two flagged words, errorAt would return the left one.
      var flagged = PM.spelling.errorAt(view.state, view.posAtDOM(target, 0) + 1);
      // Inside a selection of anything but this word the browser's menu stays, so Cut and Copy do.
      // A click outside the selection has already collapsed it in the DOM; the state hears later.
      var collapsed = selection.empty || document.getSelection().isCollapsed;
      return flagged && (collapsed || (selection.from === flagged.from && selection.to === flagged.to)) ? flagged : null;
    }
    var error = selection.empty ? PM.spelling.errorAt(view.state, selection.head) : null;
    if (!error || error.to !== selection.head) {
      return null;
    }
    var rect = wordRect(error);
    var over = event.clientX >= rect.left && event.clientX <= rect.right && event.clientY >= rect.top && event.clientY <= rect.bottom;
    return over ? error : null;
  }

  function menuItem(text, action) {
    var button = document.createElement('button');
    button.type = 'button';
    button.className = 'menu-item';
    button.setAttribute('role', 'menuitem');
    button.dir = 'auto';
    button.textContent = text; // text from the host is only ever text
    button.addEventListener('click', action);
    return button;
  }

  function menuNote(text) {
    var note = document.createElement('div');
    note.className = 'menu-note';
    note.textContent = text;
    return note;
  }

  function showSuggestions(list, note) {
    var items = list.map(function (text) {
      return menuItem(text, function () { replaceWord(text); });
    });
    el.spellingItems.replaceChildren.apply(el.spellingItems, items.length ? items : [menuNote(note)]);
  }

  function openSpellingMenu(error) {
    view.dispatch(view.state.tr.setSelection(PM.TextSelection.create(view.state.doc, error.from, error.to)));
    spellMenu = { tabId: activeId, error: error, rect: wordRect(error), requestId: 0 };
    el.spellingAdd.hidden = error.action === ACTION_DELETE;
    if (error.action === ACTION_DELETE) {
      el.spellingItems.replaceChildren(menuItem('Delete repeated word', function () { replaceWord(''); }));
    } else {
      showSuggestions(error.action === ACTION_REPLACE ? [error.replacement] : [], 'Looking for suggestions\u2026');
      spellMenu.requestId = ++spellRequests;
      post({ type: 'spellSuggest', tabId: activeId, requestId: spellMenu.requestId, language: error.language, word: error.word });
    }
    showPopover(el.popSpelling, spellMenu.rect, null);
  }

  function onSpellSuggestions(msg) {
    if (openPopover !== el.popSpelling || !spellMenu || msg.tabId !== spellMenu.tabId || msg.requestId !== spellMenu.requestId) {
      return;
    }
    var list = PM.spelling.suggestions(msg.suggestions);
    var first = spellMenu.error.replacement;
    if (first) {
      list = [first].concat(list.filter(function (text) { return text !== first; })).slice(0, 8);
    }
    showSuggestions(list, 'No suggestions');
    placePopover(el.popSpelling, spellMenu.rect);
  }

  function replaceWord(text) {
    var tr = view && spellMenu ? PM.spelling.replace(view.state, spellMenu.error, text) : null;
    if (tr) {
      view.dispatch(tr);
    }
    closePopover(true);
  }

  // The host's checkers are shared, so the word is settled for every tab, not only this one.
  function forgetWord(type) {
    if (!spellMenu) {
      return;
    }
    var word = spellMenu.error.word;
    var language = spellMenu.error.language;
    post({ type: type, tabId: spellMenu.tabId, language: language, word: word });
    entries.forEach(function (entry) {
      proofOn(entry, function (state) { return PM.spelling.clearWord(state, word, language); });
    });
    closePopover(true);
  }

  // ---------- leaving ----------

  // Used by the editor's keymap (which marks the key press as handled) and, for focus outside the
  // document, by the listener in init.
  function onEscape() {
    if (openPopover) {
      closePopover(true);
    } else {
      requestExit();
    }
  }

  // The host decides (it may prompt); the editor stays up until it answers with "exitEdit".
  function requestExit() {
    var entry = entries.get(activeId);
    if (entry) {
      reportDirty(entry);
      post({ type: 'exitEdit', tabId: entry.tabId });
    }
  }

  // ---------- host messages ----------

  function onEdit(msg) {
    if (!(msg.tabId > 0)) {
      return;
    }

    var sameTabShown = viewer.currentTabId() === msg.tabId;
    var entry = entries.get(msg.tabId);
    var top = sameTabShown ? el.scroller.scrollTop : (entry ? entry.scrollTop : 0);

    if (entry && entry.revision === msg.revision) {
      if (msg.tabId !== activeId) {
        attach(entry, entry.scrollTop, false);
      }
      return;
    }

    var created;
    try {
      created = createEntry(msg);
    } catch (e) {
      // Never leave the user in a half-built editor; the host goes back to view mode.
      console.error(e);
      post({ type: 'exitEdit', tabId: msg.tabId });
      return;
    }

    if (msg.tabId === activeId) {
      detach();
    }
    dropEntry(msg.tabId);
    entries.set(msg.tabId, created);
    created.listed = !!entry && entry.listed;
    attach(created, top, !entry);
    // A rebuild replaces whatever the host believed about this tab.
    reportDirty(created, true);
  }

  function onExitEdit(msg) {
    var tabId = msg.tabId || activeId;
    dropEntry(tabId); // first: discarded changes must not be reported as dirty on the way out
    if (tabId === activeId) {
      viewer.leaveEditor();
    }
  }

  function onRequestContent(msg) {
    var entry = entries.get(msg.tabId);
    if (!entry) {
      return;
    }
    var markdown;
    try {
      markdown = entry.plain ? PM.plain.serialize(entry.state.doc) : PM.serialize(entry.state.doc, entry.baseline);
    } catch (e) {
      console.error(e);
      post({ type: 'editorContent', tabId: entry.tabId, requestId: msg.requestId, error: 'failed' });
      return;
    }
    if (markdown.length > MAX_MARKDOWN_LENGTH) {
      post({ type: 'editorContent', tabId: entry.tabId, requestId: msg.requestId, error: 'tooLarge' });
      return;
    }
    // Typing can continue while the host writes the file; "saved" refers to this snapshot.
    if (msg.peek !== true) {
      entry.pendingSave = { doc: entry.state.doc, rtl: entry.rtl };
    }
    post({ type: 'editorContent', tabId: entry.tabId, requestId: msg.requestId, markdown: markdown, rtl: entry.rtl });
  }

  function onSaved(msg) {
    var entry = entries.get(msg.tabId);
    if (!entry) {
      return;
    }
    if (typeof msg.revision === 'number') {
      entry.revision = msg.revision;
    }
    entry.savedDoc = entry.pendingSave ? entry.pendingSave.doc : entry.state.doc;
    entry.savedRtl = entry.pendingSave ? entry.pendingSave.rtl : entry.rtl;
    entry.pendingSave = null;
    entry.externalChange = false;
    entry.untitled = false;
    syncBanner();
    reportDirty(entry, true);
    if (ON_ANDROID && entry.tabId === activeId) {
      showSavedNote(true);
    }
  }

  function onDocumentRenamed(msg) {
    var entry = entries.get(msg.tabId);
    if (!entry) {
      return;
    }
    entry.imageBase = typeof msg.imageBase === 'string' ? msg.imageBase : null;
    if (entry.tabId === activeId) {
      // Rebuild the node views so image previews resolve against the new folder.
      attach(entry, el.scroller.scrollTop, false);
    }
  }

  function onExternalChange(msg) {
    var entry = entries.get(msg.tabId);
    if (entry) {
      entry.externalChange = true;
      syncBanner();
    }
  }

  function onSpellResult(msg) {
    var entry = entries.get(msg.tabId);
    if (entry) {
      proofOn(entry, function (state) { return PM.spelling.results(state, msg.requestId, msg.blocks); });
    }
  }

  function onBack() {
    if (view) {
      onEscape();
    }
  }

  function onHostMessage(msg) {
    switch (msg.type) {
      case 'edit': onEdit(msg); break;
      case 'exitEdit': onExitEdit(msg); break;
      case 'editorCommand': onEditorCommand(msg); break;
      case 'requestContent': onRequestContent(msg); break;
      case 'saved': onSaved(msg); break;
      case 'documentRenamed': onDocumentRenamed(msg); break;
      case 'externalChange': onExternalChange(msg); break;
      case 'imagePicked': onImagePicked(msg); break;
      case 'imagePasted': onImagePasted(msg); break;
      case 'spellResult': onSpellResult(msg); break;
      case 'spellSuggestions': onSpellSuggestions(msg); break;
      case 'back': onBack(); break;
    }
  }

  // Forgets tabs that have gone from the strip. Only tabs the strip has already listed: an "edit"
  // for a new file may overtake the "tabs" message that announces it.
  function onTabs(tabs) {
    var ids = new Set(tabs.map(function (t) { return t.id; }));
    entries.forEach(function (entry, tabId) {
      if (ids.has(tabId)) {
        entry.listed = true;
      } else if (entry.listed) {
        if (tabId === activeId) {
          detach();
        }
        dropEntry(tabId);
      }
    });
  }

  // ---------- wiring ----------

  function onEnterKey(input, action) {
    input.addEventListener('keydown', function (e) {
      if (e.key === 'Enter') {
        e.preventDefault();
        action();
      }
    });
  }

  function bind(id, action) {
    document.getElementById(id).addEventListener('click', action);
  }

  // Losing the focus for a moment hides the on-screen keyboard. So nothing in the format bar may take
  // it, not even a near miss between two buttons, nor Save; nor may the buttons of a form take it from
  // the field being filled in. On mousedown, as cancelling touchstart would stop the bar from scrolling.
  function initTouch() {
    [el.editbar, el.btnSave].forEach(function (part) {
      part.addEventListener('mousedown', function (e) { e.preventDefault(); });
    });
    [el.popLink, el.popImage, el.popTable].forEach(function (popover) {
      makeFormSheet(popover);
      popover.addEventListener('mousedown', function (e) {
        if (e.target.closest('button')) {
          e.preventDefault();
        }
      });
    });
    // Right below the field each is about, as the rest of the form may be out of view.
    el.linkTitle.parentNode.parentNode.insertBefore(el.linkError, el.linkTitle.parentNode);
    el.imageAlt.parentNode.parentNode.insertBefore(el.imageError, el.imageAlt.parentNode);

    [['tb-style', el.sheetStyle], ['tb-insert', el.sheetInsert], ['tb-table', el.sheetTable]].forEach(function (pair) {
      bind(pair[0], function () {
        if (view) {
          openEditingSheet(pair[1], false, null);
        }
      });
      pair[1].addEventListener('click', onSheetClick);
    });
    bind('btn-finish', requestExit);
    bind('btn-save', currentTab('save'));
    bind('more-save-as', chooseSaveAs);
    bind('more-rtl', function () {
      runCommand('toggleRtl', null, null);
      syncMoreSheet();
    });
    new ResizeObserver(keepCaretInView).observe(el.scroller);
  }

  function syncMoreSheet() {
    var entry = entries.get(activeId);
    el.moreRtl.hidden = isPlainShown(); // each line has its own direction there
    el.moreRtl.setAttribute('aria-checked', entry && entry.rtl ? 'true' : 'false');
  }

  function currentTab(type) {
    return function () {
      if (activeId) {
        post({ type: type, tabId: activeId });
      }
    };
  }

  function init() {
    viewer.setHooks({ message: onHostMessage, tabs: onTabs, hidden: detach, moreOpening: syncMoreSheet });

    function toggleEditing() {
      if (view) {
        requestExit();
      } else if (viewer.currentTabId()) {
        post({ type: 'enterEdit', tabId: viewer.currentTabId() });
      }
    }
    el.btnEdit.addEventListener('click', toggleEditing);
    bind('btn-edit-float', toggleEditing);

    // Buttons must not take the focus (and with it the selection) away from the document.
    [el.toolbar, el.tableBar].forEach(function (bar) {
      bar.addEventListener('mousedown', function (e) {
        if (e.target.closest('button')) {
          e.preventDefault();
        }
      });
    });
    el.toolbar.addEventListener('click', function (e) {
      var button = e.target.closest('button[data-cmd]');
      if (button) {
        runCommand(button.dataset.cmd, null, button);
      }
    });
    el.tableBar.addEventListener('click', function (e) {
      var button = e.target.closest('button[data-table]');
      if (button) {
        runTableCommand(button.dataset.table);
      }
    });
    el.block.addEventListener('change', function () {
      if (!view || !el.block.value) {
        return;
      }
      var heading = /^heading-([1-6])$/.exec(el.block.value);
      runCommand(heading ? 'setHeading' : 'setParagraph', heading ? heading[1] : null, null);
    });

    bind('tb-save', currentTab('save'));
    bind('tb-save-as', currentTab('saveAs'));
    bind('tb-done', requestExit);
    bind('banner-reload', currentTab('reloadFromDisk'));
    bind('banner-keep', function () {
      // The host keeps its own flag, so saving still asks before overwriting the newer file.
      var entry = entries.get(activeId);
      if (entry) {
        entry.externalChange = false;
      }
      syncBanner();
    });

    bind('pop-link-apply', applyLink);
    bind('pop-link-remove', removeLink);
    bind('pop-link-open', openLink);
    bind('pop-image-apply', applyImage);
    if (!ON_ANDROID) {
      bind('pop-image-browse', currentTab('pickImage'));
    }
    bind('pop-table-apply', applyTable);
    bind('pop-spelling-ignore', function () { forgetWord('spellIgnore'); });
    bind('pop-spelling-add', function () { forgetWord('spellAdd'); });
    [el.linkText, el.linkHref, el.linkTitle].forEach(function (i) { onEnterKey(i, applyLink); });
    [el.imageSrc, el.imageAlt, el.imageTitle, el.imageWidth].forEach(function (i) { onEnterKey(i, applyImage); });
    [el.tableRows, el.tableCols].forEach(function (i) { onEnterKey(i, applyTable); });

    el.editor.addEventListener('contextmenu', function (e) {
      var error = view ? spellingErrorFor(e) : null;
      if (error) {
        e.preventDefault();
        openSpellingMenu(error);
      }
    });

    document.addEventListener('mousedown', function (e) {
      if (openPopover && !openPopover.contains(e.target)) {
        closePopover(false);
      }
    }, true);
    document.addEventListener('keydown', function (e) {
      if (e.key !== 'Escape' || e.isComposing || !view || e.defaultPrevented) {
        return;
      }
      e.preventDefault();
      onEscape();
    });
    el.scroller.addEventListener('scroll', function () {
      if (openPopover && !popoverHasFocus()) {
        closePopover(false);
      }
    }, { passive: true });
    if (ON_ANDROID) {
      initTouch();
    }
  }

  // ---------- dev only: plain browser, never inside a host app ----------

  var DEV_FIXTURE = [
    '# Edit mode fixture',
    '',
    'A paragraph with **bold**, _emphasis_, ~~strike~~, `code` and a [link](https://example.com).',
    '',
    '- [ ] open task',
    '- [x] done task',
    '',
    '| Name | Value |',
    '|------|------:|',
    '| a    | 1     |',
    '',
    '```js',
    'var answer = 42;',
    '```',
    '',
    '<div class="note">Raw <em>HTML</em> block</div>',
    '',
    'Inline <kbd>Ctrl</kbd> and an image: ![alt](images/missing.png)',
    '',
    '<img src="images/missing.png" width="200">',
    ''
  ].join('\n');

  // ?devEdit=1 gives the page a stand-in for the host: outgoing messages are collected in
  // JustMdDev.sent and host messages can be fed in through JustMdDev.receive.
  function startDevMode() {
    var sent = [];
    viewer.setDevSink(function (message) {
      sent.push(message);
      console.debug('page -> host', message);
    });
    window.JustMdDev = { sent: sent, receive: viewer.receive };
    viewer.receive({ type: 'tabs', tabs: [{ id: 1, name: 'fixture.md', path: 'C:\\fixture.md' }], activeTabId: 1 });
    viewer.receive({ type: 'edit', tabId: 1, revision: 1, markdown: DEV_FIXTURE, rtl: false, fileName: 'fixture.md', filePath: 'C:\\fixture.md', imageBase: null, untitled: false });
  }

  init();
  if (!host.present && new URLSearchParams(window.location.search).has('devEdit')) {
    startDevMode();
  }
})();
