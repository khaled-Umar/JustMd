// JustMd page script.
// The host (C#) sends rendered Markdown as HTML via messages; host.js (window.JustMdHost) carries
// them in both directions, whatever the platform. That HTML comes from an
// untrusted document, so it is always sanitised with DOMPurify before it touches the DOM.
// Links never navigate: every click is reported to the host, which decides what to do.
(function () {
  'use strict';

  var host = window.JustMdHost;
  var ON_ANDROID = host.kind === 'android';

  // Must match MarkdownRenderer.HeadingIdPrefix in JustMd.Core.
  var HEADING_ID_PREFIX = 'user-content-';
  var OUTLINE_MIN = 160;
  var OUTLINE_MAX = 640;
  var OUTLINE_DEFAULT = 264;

  var el = {
    root: document.documentElement,
    body: document.body,
    content: document.getElementById('content'),
    editor: document.getElementById('editor'),
    scroller: document.getElementById('scroller'),
    welcome: document.getElementById('welcome'),
    error: document.getElementById('error'),
    errorMessage: document.getElementById('error-message'),
    errorPath: document.getElementById('error-path'),
    tabs: document.getElementById('tabs'),
    appTitle: document.getElementById('app-title'),
    outline: document.getElementById('outline'),
    outlineTree: document.getElementById('outline-tree'),
    outlineEmpty: document.getElementById('outline-empty'),
    outlineResizer: document.getElementById('outline-resizer'),
    btnOutline: document.getElementById('btn-outline'),
    btnTheme: document.getElementById('btn-theme'),
    btnEdit: document.getElementById('btn-edit'),
    btnRecent: document.getElementById('btn-recent'),
    popRecent: document.getElementById('pop-recent'),
    recentItems: document.getElementById('pop-recent-items'),
    recentClear: document.getElementById('pop-recent-clear'),
    selectionCopy: document.getElementById('selection-copy'),
    dropOverlay: document.getElementById('drop-overlay'),
    // Android app only
    docName: document.getElementById('btn-doc-name'),
    docNameDot: document.getElementById('doc-name-dot'),
    docNameText: document.getElementById('doc-name-text'),
    btnDocs: document.getElementById('btn-docs'),
    docsCount: document.getElementById('docs-count'),
    docsDot: document.getElementById('docs-dot'),
    btnMore: document.getElementById('btn-more'),
    btnEditFloat: document.getElementById('btn-edit-float'),
    welcomeRecent: document.getElementById('welcome-recent'),
    scrim: document.getElementById('scrim'),
    sheetDocs: document.getElementById('sheet-docs'),
    docsList: document.getElementById('docs-list'),
    sheetMore: document.getElementById('sheet-more'),
    moreEditing: document.getElementById('more-editing'),
    moreOutline: document.getElementById('btn-more-outline'),
    moreTooLarge: document.getElementById('more-too-large'),
    sheetFormat: document.getElementById('sheet-format'),
    formatTitle: document.getElementById('sheet-format-title'),
    zoomOut: document.getElementById('btn-zoom-out'),
    zoomIn: document.getElementById('btn-zoom-in'),
    zoomValue: document.getElementById('zoom-value'),
    themeChoice: document.getElementById('theme-choice')
  };

  var imageBase = null;
  var copyCounter = 0;
  var pendingCopies = Object.create(null);
  var dragDepth = 0;

  // The host owns the tabs; the page shows one tab at a time and reports its view state
  // (scroll, outline) so the host can restore it exactly when the tab is shown again.
  var currentTabId = 0;
  var contentTabId = 0; // tab whose document is in #content (and whose headings fill the outline)
  var editExit = null;  // { tabId, scrollTop } from leaving the editor, applied by the next render
  var contentPlain = false; // whether #content shows a plain-text document (Android only)
  var tooLargeToEdit = false;
  var editorHooks = null; // set by editor.js: { message(msg), tabs(tabs), hidden(), moreOpening() (optional) }
  var devSink = null;     // dev-only stand-in for the host in a plain browser (see editor.js)
  var reportTimer = 0;
  var pendingRestore = null; // { top, until } re-applied while images load, until the user scrolls

  // Outline state. It lives here (not in the DOM) so hiding the panel or re-rendering the
  // same document never loses expanded/collapsed nodes, scroll position or the active item.
  var outline = {
    visible: false,
    width: OUTLINE_DEFAULT,
    collapsed: new Set(),// node keys (heading id or text path)
    nodes: [],           // flat list in document order: { key, heading, li, row, parent, children }
    byHeading: new Map(),
    activeNode: null,
    focusNode: null,
    observer: null,
    savedScrollTop: 0
  };

  // The host owns the list. The page answers with an index into the revision it was sent, never a path.
  var recent = { revision: 0, files: [], returnFocus: null };

  // Android app only. Zoom steps are in percent; the messages carry them as a factor (1.15).
  var ZOOM_STEPS = [85, 100, 115, 130, 150, 175];
  var phone = { tabs: [], activeId: 0, zoom: 100, unsaved: false };
  var sheet = null;            // the open overlay: { element, form, returnFocus, onClose, covered }
  var pickFormat = null;       // what the open format chooser does with the choice, see chooseFormat
  var overlayReported = false; // what the last "overlay" message said

  // The floating Copy button. "dismissed" keeps it away until the selection changes.
  var SELECTION_COPY_DELAY = 200;
  var selectionCopy = { enabled: false, pointerDown: false, dismissed: false, timer: 0 };

  var THEME_LABELS = { system: 'System', light: 'Light', dark: 'Dark' };
  var COPY_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><rect x="9" y="9" width="11" height="11" rx="2"/><path d="M5 15V6a2 2 0 0 1 2-2h8"/></svg>';
  var CHECK_ICON = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M5 12.5l4.5 4.5L19 7.5"/></svg>';
  var CHEVRON_ICON = '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M6 4l4 4-4 4"/></svg>';

  // Tags that never make sense in a viewed document. DOMPurify's html profile already drops
  // script, svg and math; this list removes the rest of the interactive / embedding surface.
  var PURIFY_CONFIG = {
    USE_PROFILES: { html: true },
    FORBID_TAGS: ['style', 'script', 'noscript', 'template', 'form', 'button', 'select', 'option',
      'optgroup', 'textarea', 'datalist', 'output', 'fieldset', 'iframe', 'frame', 'frameset',
      'object', 'embed', 'applet', 'base', 'meta', 'link', 'dialog', 'video', 'audio', 'source',
      'track', 'canvas', 'portal', 'slot', 'marquee'],
    FORBID_ATTR: ['style', 'target', 'formaction', 'form', 'srcset', 'ping', 'action', 'autofocus',
      'contenteditable', 'popover', 'accesskey', 'tabindex', 'background', 'xmlns'],
    ALLOW_DATA_ATTR: false,
    ALLOW_ARIA_ATTR: true,
    RETURN_DOM_FRAGMENT: true
  };

  // ---------- host messaging ----------

  function post(message) {
    if (host.present) {
      host.post(message);
    } else if (devSink) {
      devSink(message);
    }
  }

  function onHostMessage(msg) {
    if (!msg || typeof msg.type !== 'string') {
      return;
    }

    switch (msg.type) {
      case 'render': render(msg); break;
      case 'welcome': showWelcome(); break;
      case 'error': showError(msg); break;
      case 'tabs':
        renderTabs(msg.tabs || [], msg.activeTabId || 0);
        if (editorHooks) {
          editorHooks.tabs(msg.tabs || []);
        }
        if (ON_ANDROID) {
          updateDocuments(msg.tabs || [], msg.activeTabId || 0);
        }
        break;
      case 'theme': applyTheme(msg.theme, msg.mode); break;
      case 'outline':
        if (ON_ANDROID) {
          break; // a panel over the text there, which never opens by itself
        }
        setOutlineWidth(msg.width, false);
        setOutlineVisible(!!msg.visible, false);
        break;
      case 'toggleOutline': toggleOutline(); break;
      case 'copied': onCopied(msg.id, !!msg.ok); break;
      case 'scrollTo': scrollToFragment(msg.fragment); break;
      case 'selectAll': selectAllContent(); break;
      case 'recent': updateRecent(msg); break;
      case 'toggleRecent': toggleRecentMenu(); break;
      case 'back':
        // Android's Back closes what lies on top first, as Escape does: a sheet or the outline panel
        // (only one is ever open), then this menu. Otherwise it is the editor's to handle.
        if (closeSheet('back')) {
          break;
        }
        if (!el.popRecent.hidden) {
          closeRecentMenu(true);
        } else if (editorHooks) {
          editorHooks.message(msg);
        }
        break;
      case 'selectionCopy':
        selectionCopy.enabled = !!msg.visible;
        refreshSelectionCopy();
        break;
      case 'zoom':
        if (ON_ANDROID) {
          applyZoom(msg.zoom);
        }
        break;
      default:
        // edit, exitEdit, editorCommand, ... belong to editor.js.
        if (editorHooks) {
          editorHooks.message(msg);
        }
    }
  }

  // ---------- states ----------

  function showOnly(section) {
    var wasEditing = !el.editor.hidden;
    var editing = section === el.editor;
    if (wasEditing && !editing && editorHooks) {
      editorHooks.hidden(); // still laid out here, so the editor can read its scroll position
    }

    el.content.hidden = section !== el.content;
    el.editor.hidden = !editing;
    el.welcome.hidden = section !== el.welcome;
    el.error.hidden = section !== el.error;
    // No document, no outline (the user's show/hide preference is left untouched).
    el.body.classList.toggle('no-document', section !== el.content && !editing);
    el.body.classList.toggle('editing', editing);
    el.btnOutline.disabled = editing;
    if (wasEditing && !editing && outline.visible) {
      el.outline.scrollTop = outline.savedScrollTop; // display:none dropped it
    }
    updateEditButton();
    refreshSelectionCopy();
    if (ON_ANDROID) {
      updatePhoneBar();
      closeOrphanedSheet();
    }
  }

  function updateEditButton() {
    var editing = !el.editor.hidden;
    el.btnEdit.hidden = el.content.hidden && !editing;
    el.btnEdit.disabled = tooLargeToEdit && !editing;
    el.btnEdit.setAttribute('aria-pressed', editing ? 'true' : 'false');
    el.btnEdit.title = editing ? 'Finish editing (F2)' : (tooLargeToEdit ? 'Too large to edit' : 'Edit (F2)');
    el.btnEditFloat.hidden = editing || el.btnEdit.hidden || el.btnEdit.disabled;
  }

  // Shows the editor root in place of #content. Only editor.js calls this, and only in response
  // to an "edit" message from the host.
  function showEditor(tabId, base) {
    if (!el.content.hidden) {
      flushTabState();
      outline.savedScrollTop = el.outline.scrollTop;
    }
    switchToTab(tabId);
    imageBase = base;
    editExit = null;
    tooLargeToEdit = false;
    showOnly(el.editor);
  }

  // The host ended editing for the shown tab; its "render" (or "welcome") follows straight away.
  function leaveEditor() {
    if (el.editor.hidden) {
      return;
    }
    editExit = { tabId: currentTabId, scrollTop: el.scroller.scrollTop };
    if (contentTabId !== currentTabId) {
      el.content.replaceChildren(); // a different tab's document: never show it, even briefly
    }
    showOnly(el.content);
  }

  // Called before the page switches to another tab: send the old tab's view state now.
  function switchToTab(tabId) {
    if (tabId === currentTabId) {
      return false;
    }
    if (currentTabId) {
      flushTabState();
    }
    currentTabId = tabId;
    return true;
  }

  function clearDocument() {
    imageBase = null;
    pendingRestore = null;
    editExit = null;
    contentTabId = 0;
    tooLargeToEdit = false;
    el.content.replaceChildren();
    outline.collapsed.clear();
    outline.savedScrollTop = 0;
    buildOutline(false);
    el.scroller.scrollTop = 0;
  }

  function showWelcome() {
    clearTimeout(reportTimer);
    currentTabId = 0; // the tab was closed; nothing to report
    clearDocument();
    showOnly(el.welcome);
  }

  function showError(msg) {
    switchToTab(msg.tabId || 0);
    clearDocument();
    el.errorMessage.textContent = msg.message || 'The file could not be read.';
    el.errorPath.textContent = msg.filePath || '';
    showOnly(el.error);
  }

  // ---------- tab view state ----------

  function currentTabState() {
    return {
      type: 'tabState',
      tabId: currentTabId,
      scrollTop: Math.round(el.scroller.scrollTop),
      outlineScrollTop: Math.round(outline.visible ? el.outline.scrollTop : outline.savedScrollTop),
      collapsed: Array.from(outline.collapsed)
    };
  }

  function flushTabState() {
    clearTimeout(reportTimer);
    reportTimer = 0;
    if (currentTabId && !el.content.hidden) {
      post(currentTabState());
    }
  }

  function scheduleTabState() {
    if (!currentTabId) {
      return;
    }
    clearTimeout(reportTimer);
    reportTimer = setTimeout(flushTabState, 500);
  }

  function restoreScroll(top) {
    el.scroller.scrollTop = top;
    // Images finishing loading can still shift the layout; re-apply briefly unless the user scrolls.
    pendingRestore = top > 0 ? { top: top, until: Date.now() + 2000 } : null;
  }

  function onContentLoad(e) {
    if (pendingRestore && e.target && e.target.tagName === 'IMG') {
      if (Date.now() > pendingRestore.until) {
        pendingRestore = null;
      } else {
        el.scroller.scrollTop = pendingRestore.top;
      }
    }
  }

  function cancelPendingRestore() {
    pendingRestore = null;
  }

  // ---------- tab strip ----------

  var CLOSE_ICON = '<svg viewBox="0 0 16 16" aria-hidden="true"><path d="M4.5 4.5l7 7M11.5 4.5l-7 7"/></svg>';

  var activeTab = null; // the element of the active tab

  function renderTabs(tabs, activeId) {
    el.tabs.replaceChildren();
    el.appTitle.hidden = tabs.length > 0;
    var activeElement = null;

    tabs.forEach(function (tab) {
      var item = document.createElement('div');
      item.className = 'tab';
      item.setAttribute('role', 'tab');
      item.dataset.id = String(tab.id);
      item.title = tab.untitled ? '' : (tab.path || tab.name);
      item.classList.toggle('editing', !!tab.editing);
      var active = tab.id === activeId;
      item.setAttribute('aria-selected', active ? 'true' : 'false');
      item.tabIndex = active ? 0 : -1;
      if (active) {
        item.classList.add('active');
        activeElement = item;
      }

      var dot = document.createElement('span');
      dot.className = tab.dirty ? 'tab-dot dirty' : 'tab-dot';
      dot.hidden = !tab.updated && !tab.dirty;
      dot.title = tab.dirty ? 'Unsaved changes' : 'Updated on disk';

      var name = document.createElement('span');
      name.className = 'tab-name';
      name.textContent = tab.name;

      var close = document.createElement('button');
      close.type = 'button';
      close.className = 'tab-close';
      close.tabIndex = -1;
      close.title = 'Close (Ctrl+W)';
      close.setAttribute('aria-label', 'Close ' + tab.name);
      close.innerHTML = CLOSE_ICON;
      close.addEventListener('click', function (e) {
        e.stopPropagation();
        post({ type: 'closeTab', tabId: tab.id });
      });

      item.appendChild(dot);
      item.appendChild(name);
      item.appendChild(close);

      item.addEventListener('click', function () {
        if (tab.id !== activeId) {
          post({ type: 'activateTab', tabId: tab.id });
        }
      });
      item.addEventListener('mousedown', function (e) {
        if (e.button === 1) {
          e.preventDefault(); // no autoscroll cursor
        }
      });
      item.addEventListener('auxclick', function (e) {
        if (e.button === 1) {
          e.preventDefault();
          post({ type: 'closeTab', tabId: tab.id });
        }
      });

      el.tabs.appendChild(item);
    });

    activeTab = activeElement;
    showActiveTab();
  }

  function showActiveTab() {
    if (activeTab) {
      scrollTabIntoView(activeTab);
    }
  }

  function scrollTabIntoView(item) {
    var strip = el.tabs;
    var left = item.offsetLeft - strip.offsetLeft;
    var right = left + item.offsetWidth;
    if (left < strip.scrollLeft) {
      strip.scrollLeft = left - 8;
    } else if (right > strip.scrollLeft + strip.clientWidth) {
      strip.scrollLeft = right - strip.clientWidth + 8;
    }
  }

  function onTabsKeyDown(e) {
    var items = Array.prototype.slice.call(el.tabs.querySelectorAll('.tab'));
    var index = items.indexOf(document.activeElement);
    if (index < 0) {
      return;
    }
    var target = null;
    if (e.key === 'ArrowRight') {
      target = items[(index + 1) % items.length];
    } else if (e.key === 'ArrowLeft') {
      target = items[(index - 1 + items.length) % items.length];
    } else if (e.key === 'Home') {
      target = items[0];
    } else if (e.key === 'End') {
      target = items[items.length - 1];
    } else if (e.key === 'Delete') {
      post({ type: 'closeTab', tabId: Number(items[index].dataset.id) });
      e.preventDefault();
      return;
    } else {
      return;
    }
    e.preventDefault();
    items.forEach(function (t) { t.tabIndex = t === target ? 0 : -1; });
    target.focus();
    post({ type: 'activateTab', tabId: Number(target.dataset.id) });
  }

  // ---------- recent files ----------

  function updateRecent(msg) {
    recent.revision = msg.revision || 0;
    recent.files = Array.isArray(msg.recent) ? msg.recent : [];
    if (ON_ANDROID) {
      refreshDocumentLists();
    }
    if (el.popRecent.hidden) {
      return;
    }

    var hadFocus = el.popRecent.contains(document.activeElement);
    var onClear = document.activeElement === el.recentClear;
    var index = Math.max(0, focusedRecentRow());
    buildRecentMenu();
    placeRecentMenu();
    if (hadFocus) {
      focusRecentItem(onClear ? recent.files.length : Math.min(index, recent.files.length - 1));
    }
  }

  function buildRecentMenu() {
    var empty = recent.files.length === 0;
    el.recentItems.replaceChildren();
    el.recentClear.hidden = empty;
    el.popRecent.classList.toggle('is-empty', empty);
    if (empty) {
      var note = document.createElement('div');
      note.className = 'menu-note';
      note.textContent = 'No recent files yet';
      el.recentItems.appendChild(note);
      return;
    }

    // File names are untrusted: text only.
    recent.files.forEach(function (file, index) {
      var row = document.createElement('div');
      row.className = 'recent-row';
      row.setAttribute('role', 'none');

      var item = document.createElement('button');
      item.type = 'button';
      item.className = 'menu-item recent-item';
      item.setAttribute('role', 'menuitem');
      item.setAttribute('aria-keyshortcuts', 'Delete');
      item.tabIndex = -1;
      item.title = file.path;
      item.addEventListener('click', function () { openRecentFile(index); });

      var name = document.createElement('span');
      name.className = 'recent-name';
      name.dir = 'auto';
      name.textContent = file.name;

      var folder = document.createElement('span');
      folder.className = 'recent-folder';
      folder.dir = 'ltr';
      folder.textContent = folderOf(file.path);

      item.appendChild(name);
      item.appendChild(folder);

      var remove = document.createElement('button');
      remove.type = 'button';
      remove.className = 'recent-remove';
      remove.tabIndex = -1;
      remove.title = 'Remove from the list (Delete)';
      remove.setAttribute('aria-label', 'Remove ' + file.name + ' from the list');
      remove.innerHTML = CLOSE_ICON;
      remove.addEventListener('mousedown', function (e) {
        e.preventDefault();
        item.focus({ preventScroll: true }); // the focus stays at this position once the row is gone
      });
      remove.addEventListener('click', function () { removeRecentFile(index); });

      row.appendChild(item);
      row.appendChild(remove);
      el.recentItems.appendChild(row);
    });
  }

  function folderOf(path) {
    var folder = path.slice(0, path.lastIndexOf('\\') + 1);
    return folder.length > 3 ? folder.slice(0, -1) : folder; // a drive root keeps its backslash
  }

  function recentRows() {
    return Array.prototype.slice.call(el.recentItems.querySelectorAll('.recent-row'));
  }

  // The items the arrow keys move through: one per file, then "Clear recent files".
  function recentMenuItems() {
    return recent.files.length
      ? recentRows().map(function (row) { return row.firstChild; }).concat(el.recentClear)
      : [];
  }

  function focusedRecentRow() {
    return recentRows().findIndex(function (row) { return row.contains(document.activeElement); });
  }

  function focusRecentItem(index) {
    (recentMenuItems()[index] || el.popRecent).focus();
  }

  function toggleRecentMenu() {
    if (el.popRecent.hidden) {
      openRecentMenu();
    } else {
      closeRecentMenu(true);
    }
  }

  function openRecentMenu() {
    recent.returnFocus = document.activeElement;
    buildRecentMenu();
    el.popRecent.hidden = false;
    el.btnRecent.setAttribute('aria-expanded', 'true');
    placeRecentMenu();
    focusRecentItem(0);
  }

  function placeRecentMenu() {
    var rect = el.btnRecent.getBoundingClientRect();
    var top = Math.round(rect.bottom + 6);
    var left = Math.max(8, Math.min(rect.left, window.innerWidth - el.popRecent.offsetWidth - 8));
    el.popRecent.style.left = Math.round(left) + 'px';
    el.popRecent.style.top = top + 'px';
    el.popRecent.style.maxHeight = (window.innerHeight - top - 8) + 'px';
  }

  function closeRecentMenu(restoreFocus) {
    if (el.popRecent.hidden) {
      return;
    }
    el.popRecent.hidden = true;
    el.btnRecent.setAttribute('aria-expanded', 'false');
    var target = recent.returnFocus;
    recent.returnFocus = null;
    if (restoreFocus) {
      returnFocusTo(target);
    }
  }

  function returnFocusTo(target) {
    if (target && target !== el.body) {
      target.focus({ preventScroll: true });
      if (document.activeElement === target) {
        return;
      }
    }
    el.scroller.focus({ preventScroll: true }); // nothing to go back to: let the keys scroll the document
  }

  function openRecentFile(index) {
    closeRecentMenu(true);
    post({ type: 'openRecent', index: index, revision: recent.revision });
  }

  function removeRecentFile(index) {
    post({ type: 'removeRecent', index: index, revision: recent.revision });
  }

  // Runs in the capture phase, ahead of every other handler, so that Escape never also leaves edit mode.
  function onRecentKeyDown(e) {
    if (el.popRecent.hidden || e.ctrlKey || e.altKey || e.metaKey) {
      return;
    }
    var items = recentMenuItems();
    var index = items.indexOf(document.activeElement);

    switch (e.key) {
      case 'ArrowDown':
        focusRecentItem(index + 1 < items.length ? index + 1 : 0);
        break;
      case 'ArrowUp':
        focusRecentItem(index > 0 ? index - 1 : items.length - 1);
        break;
      case 'Home':
        focusRecentItem(0);
        break;
      case 'End':
        focusRecentItem(items.length - 1);
        break;
      case 'Enter':
        // A repeat is the key press that opened the menu, still held down.
        if (!e.repeat && index >= 0) {
          items[index].click();
        }
        break;
      case 'Delete':
        if (!e.repeat && index >= 0 && index < recent.files.length) {
          removeRecentFile(index);
        }
        break;
      case 'Escape':
      case 'Tab':
        closeRecentMenu(true);
        break;
      default:
        return;
    }
    e.preventDefault();
    e.stopPropagation();
  }

  function initRecentMenu() {
    // Keep the focus where it is, so closing the menu can return to it.
    el.btnRecent.addEventListener('mousedown', function (e) { e.preventDefault(); });
    el.btnRecent.addEventListener('click', toggleRecentMenu);
    el.recentClear.addEventListener('click', function () { post({ type: 'clearRecent' }); });
    document.addEventListener('keydown', onRecentKeyDown, true);
    document.addEventListener('mousedown', function (e) {
      if (!el.popRecent.contains(e.target) && !el.btnRecent.contains(e.target)) {
        closeRecentMenu(false);
      }
    }, true);
    window.addEventListener('resize', function () {
      if (!ON_ANDROID) {
        closeRecentMenu(true);
      } else if (!el.popRecent.hidden) {
        // Opening the menu takes the focus from the editor, which hides the on-screen keyboard and
        // resizes the page: closing here would make the menu vanish as soon as it is opened.
        placeRecentMenu();
      }
    });
  }

  function selectAllContent() {
    var target = !el.content.hidden ? el.content : (!el.editor.hidden ? el.editor : (!el.welcome.hidden ? el.welcome : el.error));
    var range = document.createRange();
    range.selectNodeContents(target);
    var selection = window.getSelection();
    selection.removeAllRanges();
    selection.addRange(range);
  }

  // ---------- images in raw HTML ----------

  // Returns the URL to use for an <img src>: a string to replace it, null to drop it, or
  // undefined to leave it alone (web URLs, data: URIs). Mirrors LocalImageUrls in Core.
  function localImageUrl(src) {
    if (!src || src.charAt(0) === '#') {
      return undefined;
    }

    var driveAbsolute = /^[a-zA-Z]:[\\/]/.test(src);
    if (!driveAbsolute && (/^[a-z][a-z0-9+.\-]*:/i.test(src) || /^[\\/]{2}/.test(src))) {
      return undefined;
    }

    if (!imageBase) {
      return null;
    }

    try {
      var base = new URL(imageBase);
      var path = src.replace(/[?#].*$/, '');
      if (driveAbsolute) {
        var segments = path.split(/[\\/]+/).filter(Boolean).map(encodeURIComponent);
        return new URL(base.origin + '/f/' + segments.join('/')).href;
      }

      if (src.charAt(0) === '/' || src.charAt(0) === '\\') {
        // Root-relative: resolve on the document's drive (or UNC share).
        var parts = base.pathname.split('/').filter(Boolean);
        var keep = parts[1] === 'UNC' ? 4 : 2;
        var root = base.origin + '/' + parts.slice(0, keep).join('/') + '/';
        return new URL(path.replace(/^[\\/]+/, ''), root).href;
      }

      return new URL(path, imageBase).href;
    } catch (e) {
      return null;
    }
  }

  function installSanitizerHooks() {
    window.DOMPurify.addHook('afterSanitizeAttributes', function (node) {
      var tag = node.nodeName;
      if (tag === 'IMG') {
        // Rewritten inside DOMPurify's inert document, so nothing is fetched early.
        var rewritten = localImageUrl(node.getAttribute('src'));
        if (rewritten === null) {
          node.removeAttribute('src');
        } else if (rewritten !== undefined) {
          node.setAttribute('src', rewritten);
        }
        // Not lazy: restoring a tab's scroll position needs the layout above it to be final.
        node.setAttribute('decoding', 'async');
        node.setAttribute('referrerpolicy', 'no-referrer');
      } else if (tag === 'INPUT') {
        node.setAttribute('disabled', '');
        node.removeAttribute('name');
        node.removeAttribute('value');
      } else if (tag === 'A') {
        node.setAttribute('rel', 'noopener noreferrer');
      }
    });
  }

  // ---------- rendering ----------

  function decorate(fragment) {
    // Only read-only task-list checkboxes survive.
    fragment.querySelectorAll('input').forEach(function (input) {
      if ((input.getAttribute('type') || '').toLowerCase() !== 'checkbox') {
        input.remove();
      }
    });

    fragment.querySelectorAll('table').forEach(function (table) {
      var wrap = document.createElement('div');
      wrap.className = 'table-wrap';
      table.parentNode.insertBefore(wrap, table);
      wrap.appendChild(table);
    });

    fragment.querySelectorAll('pre').forEach(function (pre) {
      var code = pre.querySelector('code');
      var lang = '';
      if (code) {
        var match = /(?:^|\s)language-([\w#+.\-]+)/.exec(code.className || '');
        if (match) {
          lang = match[1];
          highlight(code, lang);
        }
      }
      wrapCodeBlock(pre, code || pre, lang);
    });
  }

  function highlight(code, lang) {
    var hljs = window.hljs;
    if (!hljs || !hljs.getLanguage(lang)) {
      return;
    }
    try {
      hljs.highlightElement(code);
    } catch (e) {
      // Leave the block as plain text.
    }
  }

  function wrapCodeBlock(pre, source, lang) {
    var wrap = document.createElement('div');
    wrap.className = 'code-block';
    pre.parentNode.insertBefore(wrap, pre);
    wrap.appendChild(pre);

    var tools = document.createElement('div');
    tools.className = 'code-tools';

    if (lang) {
      var label = document.createElement('span');
      label.className = 'code-lang';
      label.textContent = lang;
      tools.appendChild(label);
    }

    var button = document.createElement('button');
    button.type = 'button';
    button.className = 'code-copy';
    button.title = 'Copy code';
    setCopyButton(button, 'Copy', COPY_ICON);
    button.addEventListener('click', function (event) {
      event.preventDefault();
      event.stopPropagation();
      // Fenced code ends with the newline Markdig keeps before the closing fence.
      copyCode(button, (source.textContent || '').replace(/\r?\n$/, ''));
    });
    tools.appendChild(button);
    wrap.appendChild(tools);
  }

  function setCopyButton(button, text, icon) {
    // Static, app-owned markup only (no document content).
    button.innerHTML = icon;
    var span = document.createElement('span');
    span.textContent = text;
    button.appendChild(span);
  }

  function render(msg) {
    var purify = window.DOMPurify;
    if (!purify || !purify.isSupported) {
      // Never insert unsanitised HTML.
      showError({ tabId: msg.tabId, message: 'The viewer could not start its HTML sanitiser.', fileName: msg.fileName, filePath: msg.filePath });
      return;
    }

    var previousScroll = el.scroller.scrollTop;
    var showingContent = !el.content.hidden;
    var exit = editExit && editExit.tabId === (msg.tabId || 0) ? editExit : null;
    editExit = null;
    var switching = switchToTab(msg.tabId || 0);
    var sameTab = !switching && showingContent && contentTabId === (msg.tabId || 0);
    if (!sameTab) {
      // Another tab: take its remembered outline state, or start fully expanded.
      outline.collapsed = new Set(msg.restoreView && Array.isArray(msg.collapsed) ? msg.collapsed : []);
      outline.savedScrollTop = msg.restoreView ? (msg.outlineScrollTop || 0) : 0;
    }

    imageBase = typeof msg.imageBase === 'string' ? msg.imageBase : null;
    var fragment = purify.sanitize(String(msg.html || ''), PURIFY_CONFIG);
    decorate(fragment);
    if (!fragment.hasChildNodes() || (msg.plain === true && !fragment.textContent)) {
      var hint = document.createElement('p');
      hint.className = 'empty-hint';
      hint.textContent = 'This document is empty.';
      fragment.replaceChildren(hint);
    }
    el.content.replaceChildren(fragment);
    contentTabId = msg.tabId || 0;
    contentPlain = msg.plain === true;
    tooLargeToEdit = !!msg.tooLarge;

    showOnly(el.content);
    buildOutline(sameTab);

    pendingRestore = null;
    if (exit && !msg.fragment) {
      restoreScroll(exit.scrollTop); // back from the editor: stay where the user was
    } else if (msg.preserveScroll && sameTab) {
      restoreScroll(previousScroll);
    } else if (msg.fragment) {
      el.scroller.scrollTop = 0;
      scrollToFragment(msg.fragment);
    } else if (msg.restoreView) {
      restoreScroll(msg.scrollTop || 0);
    } else {
      el.scroller.scrollTop = 0;
    }
  }

  // ---------- anchors ----------

  function byIdInContent(id) {
    if (!id) {
      return null;
    }
    try {
      return el.content.querySelector('#' + CSS.escape(id));
    } catch (e) {
      return null;
    }
  }

  // Looks only inside the document, never at the viewer's own elements. Heading ids carry
  // HEADING_ID_PREFIX; footnotes and raw-HTML anchors keep their original ids.
  function findTarget(fragment) {
    if (!fragment) {
      return null;
    }
    var lower = fragment.toLowerCase();
    var candidates = [HEADING_ID_PREFIX + fragment, fragment, HEADING_ID_PREFIX + lower, lower];
    for (var i = 0; i < candidates.length; i++) {
      var target = byIdInContent(candidates[i]);
      if (target) {
        return target;
      }
    }
    var named = el.content.querySelectorAll('a[name]');
    for (var j = 0; j < named.length; j++) {
      var name = named[j].getAttribute('name');
      if (name === fragment || name === HEADING_ID_PREFIX + fragment) {
        return named[j];
      }
    }
    return null;
  }

  function scrollToFragment(fragment) {
    if (fragment === '' || fragment === 'top') {
      el.scroller.scrollTo({ top: 0 });
      return;
    }
    var target = findTarget(fragment);
    if (target) {
      scrollToElement(target);
    }
  }

  function scrollToElement(target) {
    target.scrollIntoView({ block: 'start' });
    target.classList.remove('flash');
    void target.offsetWidth;
    target.classList.add('flash');
  }

  // ---------- outline tree ----------

  function headingLevel(h) {
    return Number(h.tagName.charAt(1));
  }

  function buildOutline(keepState) {
    if (outline.observer) {
      outline.observer.disconnect();
      outline.observer = null;
    }

    var savedScroll = keepState && outline.visible ? el.outline.scrollTop : outline.savedScrollTop;
    var previousActiveKey = keepState && outline.activeNode ? outline.activeNode.key : null;
    var previousFocusKey = keepState && outline.focusNode ? outline.focusNode.key : null;

    el.outlineTree.replaceChildren();
    outline.nodes = [];
    outline.byHeading = new Map();
    outline.activeNode = null;
    outline.focusNode = null;

    var headings = Array.prototype.filter.call(
      el.content.querySelectorAll('h1, h2, h3, h4, h5, h6'),
      function (h) { return h.textContent.trim().length > 0; });

    el.outlineEmpty.hidden = headings.length > 0;
    if (!headings.length) {
      outline.savedScrollTop = 0;
      return;
    }

    // Build the hierarchy: each heading nests under the nearest previous heading of a higher level.
    var stack = [];
    var seen = Object.create(null);
    headings.forEach(function (h) {
      var level = headingLevel(h);
      while (stack.length && stack[stack.length - 1].level >= level) {
        stack.pop();
      }
      var parent = stack.length ? stack[stack.length - 1] : null;
      var text = h.textContent.trim().replace(/\s+/g, ' ');
      var key = (parent ? parent.key + '\u001f' : '') + (h.id || 'text:' + text);
      seen[key] = (seen[key] || 0) + 1;
      if (seen[key] > 1) {
        key += '\u001e' + seen[key];
      }

      var node = { key: key, heading: h, level: level, text: text, parent: parent, children: [], li: null, row: null, group: null };
      if (parent) {
        parent.children.push(node);
      }
      outline.nodes.push(node);
      outline.byHeading.set(h, node);
      stack.push(node);
    });

    // Forget collapsed keys that no longer exist.
    var keys = new Set(outline.nodes.map(function (n) { return n.key; }));
    outline.collapsed.forEach(function (k) {
      if (!keys.has(k)) {
        outline.collapsed.delete(k);
      }
    });

    var depthOf = function (node) {
      var d = 1;
      for (var p = node.parent; p; p = p.parent) {
        d++;
      }
      return d;
    };

    outline.nodes.forEach(function (node) {
      var li = document.createElement('li');
      li.setAttribute('role', 'treeitem');
      li.setAttribute('aria-level', String(depthOf(node)));
      li.setAttribute('aria-selected', 'false');
      li.tabIndex = -1;
      li.className = 'tree-item';

      var row = document.createElement('div');
      row.className = 'tree-row';
      row.style.setProperty('--depth', String(depthOf(node) - 1));

      var toggle = document.createElement('span');
      toggle.className = 'tree-toggle';
      toggle.setAttribute('aria-hidden', 'true');
      if (node.children.length) {
        toggle.innerHTML = CHEVRON_ICON;
        toggle.addEventListener('click', function (e) {
          e.stopPropagation();
          setCollapsed(node, !outline.collapsed.has(node.key));
          focusNode(node);
        });
      }

      var label = document.createElement('span');
      label.className = 'tree-label';
      label.textContent = node.text;
      label.title = node.text;
      if (ON_ANDROID) {
        label.dir = 'auto';
      }

      row.appendChild(toggle);
      row.appendChild(label);
      row.addEventListener('click', function () {
        focusNode(node);
        activateNode(node);
      });
      li.appendChild(row);

      if (node.children.length) {
        var group = document.createElement('ul');
        group.setAttribute('role', 'group');
        group.className = 'tree-group';
        li.appendChild(group);
        node.group = group;
      }

      node.li = li;
      node.row = row;
      (node.parent ? node.parent.group : el.outlineTree).appendChild(li);
      applyCollapsed(node);
    });

    var restoredFocus = previousFocusKey && findNodeByKey(previousFocusKey);
    setFocusable(restoredFocus || outline.nodes[0]);

    observeHeadings();
    if (previousActiveKey) {
      var active = findNodeByKey(previousActiveKey);
      if (active) {
        setActive(active, false);
      }
    }

    outline.savedScrollTop = savedScroll;
    if (outline.visible) {
      el.outline.scrollTop = savedScroll;
    }
  }

  function findNodeByKey(key) {
    for (var i = 0; i < outline.nodes.length; i++) {
      if (outline.nodes[i].key === key) {
        return outline.nodes[i];
      }
    }
    return null;
  }

  function applyCollapsed(node) {
    if (!node.children.length) {
      node.li.removeAttribute('aria-expanded');
      return;
    }
    var collapsed = outline.collapsed.has(node.key);
    node.li.setAttribute('aria-expanded', collapsed ? 'false' : 'true');
    node.group.hidden = collapsed;
  }

  function setCollapsed(node, collapsed) {
    if (!node.children.length) {
      return;
    }
    if (collapsed) {
      outline.collapsed.add(node.key);
    } else {
      outline.collapsed.delete(node.key);
    }
    applyCollapsed(node);
    refreshActiveDisplay();
    scheduleTabState();
  }

  function isNodeVisible(node) {
    for (var p = node.parent; p; p = p.parent) {
      if (outline.collapsed.has(p.key)) {
        return false;
      }
    }
    return true;
  }

  function visibleNodes() {
    return outline.nodes.filter(isNodeVisible);
  }

  function setFocusable(node) {
    if (outline.focusNode && outline.focusNode.li) {
      outline.focusNode.li.tabIndex = -1;
    }
    outline.focusNode = node || null;
    if (node) {
      node.li.tabIndex = 0;
    }
  }

  function focusNode(node) {
    if (!node) {
      return;
    }
    setFocusable(node);
    node.li.focus({ preventScroll: true });
    keepRowInView(node.row);
  }

  function activateNode(node) {
    if (ON_ANDROID) {
      closeSheet('pick');
      scrollToElement(node.heading);
      return;
    }
    scrollToElement(node.heading);
    if (window.matchMedia('(max-width: 860px)').matches) {
      setOutlineVisible(false, true);
    }
  }

  function onTreeKeyDown(e) {
    var node = outline.focusNode;
    if (!node) {
      return;
    }
    var list = visibleNodes();
    var index = list.indexOf(node);
    var handled = true;

    switch (e.key) {
      case 'ArrowDown':
        focusNode(list[Math.min(list.length - 1, index + 1)]);
        break;
      case 'ArrowUp':
        focusNode(list[Math.max(0, index - 1)]);
        break;
      case 'Home':
        focusNode(list[0]);
        break;
      case 'End':
        focusNode(list[list.length - 1]);
        break;
      case 'ArrowRight':
        if (node.children.length && outline.collapsed.has(node.key)) {
          setCollapsed(node, false);
        } else if (node.children.length) {
          focusNode(node.children[0]);
        }
        break;
      case 'ArrowLeft':
        if (node.children.length && !outline.collapsed.has(node.key)) {
          setCollapsed(node, true);
        } else if (node.parent) {
          focusNode(node.parent);
        }
        break;
      case 'Enter':
      case ' ':
        activateNode(node);
        break;
      case '*':
        // Expand all siblings, as in the WAI-ARIA tree pattern.
        (node.parent ? node.parent.children : outline.nodes.filter(function (n) { return !n.parent; }))
          .forEach(function (n) { setCollapsed(n, false); });
        break;
      default:
        handled = false;
    }

    if (handled) {
      e.preventDefault();
      e.stopPropagation();
    }
  }

  function observeHeadings() {
    if (!outline.nodes.length) {
      return;
    }
    var headings = outline.nodes.map(function (n) { return n.heading; });
    var visible = new Set();
    var initial = true; // the first callback after a (re)build must not move the outline scroll

    outline.observer = new IntersectionObserver(function (entries) {
      entries.forEach(function (entry) {
        if (entry.isIntersecting) {
          visible.add(entry.target);
        } else {
          visible.delete(entry.target);
        }
      });

      var active = null;
      for (var i = 0; i < headings.length; i++) {
        if (visible.has(headings[i])) {
          active = headings[i];
          break;
        }
      }
      if (!active) {
        // Between headings: the last one above the top of the viewport.
        var top = el.scroller.getBoundingClientRect().top;
        for (var j = headings.length - 1; j >= 0; j--) {
          if (headings[j].getBoundingClientRect().top < top) {
            active = headings[j];
            break;
          }
        }
      }
      setActive(active ? outline.byHeading.get(active) : outline.nodes[0], !initial);
      initial = false;
    }, { root: el.scroller, rootMargin: '0px 0px -70% 0px' });

    headings.forEach(function (h) { outline.observer.observe(h); });
  }

  function setActive(node, follow) {
    outline.activeNode = node || null;
    refreshActiveDisplay(follow);
  }

  // Highlights the active heading, or its nearest visible ancestor if it sits in a collapsed node.
  function refreshActiveDisplay(follow) {
    var shown = outline.activeNode;
    while (shown && !isNodeVisible(shown)) {
      shown = shown.parent;
    }
    outline.nodes.forEach(function (n) {
      var on = n === shown;
      n.row.classList.toggle('active', on);
      n.li.setAttribute('aria-selected', on ? 'true' : 'false');
    });
    if (follow && shown && outline.visible) {
      keepRowInView(shown.row);
    }
  }

  function keepRowInView(row) {
    if (!row || !outline.visible) {
      return;
    }
    // Adjust only the outline's own scroll position (scrollIntoView would also move the document).
    var box = el.outline.getBoundingClientRect();
    var r = row.getBoundingClientRect();
    var margin = 24;
    var topMargin = ON_ANDROID ? 72 : margin; // the panel's heading stays in view there
    if (r.top < box.top + topMargin) {
      el.outline.scrollTop -= (box.top + topMargin) - r.top;
    } else if (r.bottom > box.bottom - margin) {
      el.outline.scrollTop += r.bottom - (box.bottom - margin);
    }
  }

  // ---------- outline visibility & width ----------

  // First top-level block at or below the top of the viewport, with its offset, so the reading
  // position can be restored after the content column changes width.
  function captureReadingAnchor() {
    return el.content.hidden ? null : readingAnchorIn(el.content);
  }

  function readingAnchorIn(root) {
    var top = el.scroller.getBoundingClientRect().top;
    var children = root.children;
    for (var i = 0; i < children.length; i++) {
      var r = children[i].getBoundingClientRect();
      if (r.bottom > top) {
        return { element: children[i], offset: r.top - top };
      }
    }
    return null;
  }

  function restoreReadingAnchor(anchor) {
    if (!anchor || !anchor.element.isConnected) {
      return;
    }
    var top = el.scroller.getBoundingClientRect().top;
    el.scroller.scrollTop += (anchor.element.getBoundingClientRect().top - top) - anchor.offset;
  }

  function setOutlineVisible(visible, notifyHost) {
    if (visible === outline.visible && el.body.classList.contains('outline-open') === visible) {
      return;
    }

    var anchor = captureReadingAnchor();
    if (!visible) {
      // display:none drops the scroll offset; remember it for when the panel comes back.
      outline.savedScrollTop = el.outline.scrollTop;
    }

    outline.visible = visible;
    el.body.classList.toggle('outline-open', visible);
    if (!ON_ANDROID) {
      el.btnOutline.setAttribute('aria-pressed', visible ? 'true' : 'false');
    }
    el.btnOutline.setAttribute('aria-expanded', visible ? 'true' : 'false');

    if (visible) {
      el.outline.scrollTop = outline.savedScrollTop;
    } else if (el.outline.contains(document.activeElement)) {
      el.btnOutline.focus();
    }
    restoreReadingAnchor(anchor);
    refreshSelectionCopy();

    if (notifyHost) {
      post({ type: 'outline', visible: visible });
    }
  }

  function toggleOutline() {
    if (!ON_ANDROID) {
      setOutlineVisible(!outline.visible, true);
    } else if (sheet && sheet.element === el.outline) {
      closeSheet('close');
    } else {
      openOutlinePanel();
    }
  }

  function clampWidth(width) {
    var w = Number(width);
    if (!isFinite(w) || w <= 0) {
      w = OUTLINE_DEFAULT;
    }
    var max = Math.max(OUTLINE_MIN, Math.min(OUTLINE_MAX, Math.round(window.innerWidth * 0.6)));
    return Math.round(Math.max(OUTLINE_MIN, Math.min(max, w)));
  }

  function setOutlineWidth(width, notifyHost) {
    var w = clampWidth(width);
    var anchor = outline.visible ? captureReadingAnchor() : null;
    outline.width = w;
    el.body.style.setProperty('--outline-width', w + 'px');
    el.outlineResizer.setAttribute('aria-valuenow', String(w));
    restoreReadingAnchor(anchor);
    refreshSelectionCopy();
    if (notifyHost) {
      post({ type: 'outlineWidth', width: w });
    }
  }

  function initResizer() {
    var startX = 0;
    var startWidth = 0;
    var dragging = false;

    el.outlineResizer.setAttribute('aria-valuemin', String(OUTLINE_MIN));
    el.outlineResizer.setAttribute('aria-valuemax', String(OUTLINE_MAX));

    el.outlineResizer.addEventListener('pointerdown', function (e) {
      if (e.button !== 0) {
        return;
      }
      dragging = true;
      startX = e.clientX;
      startWidth = outline.width;
      el.outlineResizer.setPointerCapture(e.pointerId);
      el.body.classList.add('resizing');
      e.preventDefault();
    });

    el.outlineResizer.addEventListener('pointermove', function (e) {
      if (dragging) {
        setOutlineWidth(startWidth + (e.clientX - startX), false);
      }
    });

    function endDrag(e) {
      if (!dragging) {
        return;
      }
      dragging = false;
      el.body.classList.remove('resizing');
      if (el.outlineResizer.hasPointerCapture(e.pointerId)) {
        el.outlineResizer.releasePointerCapture(e.pointerId);
      }
      post({ type: 'outlineWidth', width: outline.width });
    }

    el.outlineResizer.addEventListener('pointerup', endDrag);
    el.outlineResizer.addEventListener('pointercancel', endDrag);
    el.outlineResizer.addEventListener('dblclick', function () {
      setOutlineWidth(OUTLINE_DEFAULT, true);
    });
    el.outlineResizer.addEventListener('keydown', function (e) {
      var step = e.shiftKey ? 64 : 16;
      if (e.key === 'ArrowLeft' || e.key === 'ArrowRight') {
        setOutlineWidth(outline.width + (e.key === 'ArrowRight' ? step : -step), true);
        e.preventDefault();
      }
    });
  }

  // ---------- theme ----------

  function applyTheme(theme, mode) {
    el.root.setAttribute('data-theme', theme === 'dark' ? 'dark' : 'light');
    var m = THEME_LABELS[mode] ? mode : 'system';
    el.root.setAttribute('data-mode', m);
    el.btnTheme.title = 'Theme: ' + THEME_LABELS[m] + ' (Ctrl+T)';
    el.btnTheme.setAttribute('aria-label', 'Theme: ' + THEME_LABELS[m] + '. Click to change.');
    el.themeChoice.querySelectorAll('input').forEach(function (input) { input.checked = input.value === m; });
  }

  // ---------- copy ----------

  function copyCode(button, text) {
    var id = ++copyCounter;
    pendingCopies[id] = button;
    if (host.present) {
      post({ type: 'copy', id: id, text: text });
    } else if (navigator.clipboard) {
      navigator.clipboard.writeText(text).then(
        function () { onCopied(id, true); },
        function () { onCopied(id, false); });
    } else {
      onCopied(id, false);
    }
  }

  function onCopied(id, ok) {
    var button = pendingCopies[id];
    delete pendingCopies[id];
    if (!button) {
      return;
    }

    if (button === el.selectionCopy) {
      onSelectionCopied(ok);
      return;
    }

    var tools = button.parentElement;
    if (tools) {
      tools.classList.add('show');
    }
    showCopyResult(button, ok, 1600, function () {
      if (tools) {
        tools.classList.remove('show');
      }
    });
  }

  function showCopyResult(button, ok, duration, done) {
    clearTimeout(button._resetTimer);
    button.classList.toggle('copied', ok);
    button.classList.toggle('failed', !ok);
    setCopyButton(button, ok ? 'Copied' : 'Copy failed', ok ? CHECK_ICON : COPY_ICON);
    button._resetTimer = setTimeout(function () {
      resetCopyButton(button);
      done();
    }, duration);
  }

  function resetCopyButton(button) {
    clearTimeout(button._resetTimer);
    button.classList.remove('copied', 'failed');
    setCopyButton(button, 'Copy', COPY_ICON);
  }

  // ---------- copy button on the selection ----------

  // The part of the selection inside the document, or null when there is no text to copy.
  function selectedContentRange() {
    var selection = window.getSelection();
    if (!selectionCopy.enabled || el.content.hidden || !selection.rangeCount || selection.isCollapsed) {
      return null;
    }
    var range = selection.getRangeAt(0).cloneRange();
    if (!range.intersectsNode(el.content)) {
      return null;
    }
    if (!el.content.contains(range.startContainer)) {
      range.setStart(el.content, 0);
    }
    if (!el.content.contains(range.endContainer)) {
      range.setEnd(el.content, el.content.childNodes.length);
    }
    return range.toString().trim() ? range : null;
  }

  function hideSelectionCopy() {
    if (!el.selectionCopy.hidden) {
      el.selectionCopy.hidden = true;
      resetCopyButton(el.selectionCopy);
    }
  }

  // Hides the button and brings it back once whatever moved the selection has settled.
  function refreshSelectionCopy() {
    hideSelectionCopy();
    scheduleSelectionCopy();
  }

  function scheduleSelectionCopy() {
    clearTimeout(selectionCopy.timer);
    selectionCopy.timer = setTimeout(showSelectionCopy, SELECTION_COPY_DELAY);
  }

  function showSelectionCopy() {
    if (selectionCopy.pointerDown || selectionCopy.dismissed) {
      return;
    }
    var range = selectedContentRange();
    if (range) {
      placeSelectionCopy(range);
    } else {
      hideSelectionCopy();
    }
  }

  // Centred above the visible part of the selection; without room there, below it or inside its top.
  function placeSelectionCopy(range) {
    var gap = 8;
    var box = el.scroller.getBoundingClientRect();
    var areaLeft = box.left + el.scroller.clientLeft; // the client area leaves out the scrollbars
    var areaTop = box.top + el.scroller.clientTop;
    var areaRight = areaLeft + el.scroller.clientWidth;
    var areaBottom = areaTop + el.scroller.clientHeight;

    var rect = range.getBoundingClientRect();
    var selLeft = Math.max(rect.left, areaLeft);
    var selTop = Math.max(rect.top, areaTop);
    var selRight = Math.min(rect.right, areaRight);
    var selBottom = Math.min(rect.bottom, areaBottom);
    if (selBottom <= selTop || selRight <= selLeft) {
      hideSelectionCopy(); // scrolled out of view
      return;
    }

    el.selectionCopy.hidden = false; // it has no size until it is shown
    var width = el.selectionCopy.offsetWidth;
    var height = el.selectionCopy.offsetHeight;
    var top = selTop - gap - height;
    if (top < areaTop) {
      top = selBottom + gap;
      if (top + height > areaBottom) {
        top = areaTop + gap;
      }
    }
    var left = Math.max(areaLeft + gap, Math.min((selLeft + selRight - width) / 2, areaRight - width - gap));
    el.selectionCopy.style.left = Math.round(left) + 'px';
    el.selectionCopy.style.top = Math.round(top) + 'px';
  }

  function copySelection() {
    var copied = false;
    try {
      copied = document.execCommand('copy'); // the same result as Ctrl+C, formatting included
    } catch (e) {
      // Falls back to plain text through the host.
    }
    if (copied) {
      onSelectionCopied(true);
    } else {
      copyCode(el.selectionCopy, window.getSelection().toString());
    }
  }

  // The browser puts an empty line between two paragraphs, but those of a plain-text document are its lines.
  function onPlainCopy(e) {
    var selection = window.getSelection();
    if (!contentPlain || !selection.rangeCount || selection.isCollapsed) {
      return;
    }
    var part = selection.getRangeAt(0).cloneContents();
    var lines = Array.prototype.map.call(part.querySelectorAll('p'), function (line) { return line.textContent; });
    e.clipboardData.setData('text/plain', lines.length ? lines.join('\n') : part.textContent);
    e.preventDefault();
  }

  function onSelectionCopied(ok) {
    if (el.selectionCopy.hidden) {
      return;
    }
    selectionCopy.dismissed = true;
    showCopyResult(el.selectionCopy, ok, 1200, hideSelectionCopy);
    var range = selectedContentRange();
    if (range) {
      placeSelectionCopy(range); // the new label has another width
    }
  }

  function initSelectionCopy() {
    setCopyButton(el.selectionCopy, 'Copy', COPY_ICON);
    // Neither the selection nor the focus may move to the button.
    el.selectionCopy.addEventListener('mousedown', function (e) { e.preventDefault(); });
    el.selectionCopy.addEventListener('click', copySelection);

    document.addEventListener('selectionchange', function () {
      selectionCopy.dismissed = false;
      refreshSelectionCopy();
    });

    function release() {
      if (selectionCopy.pointerDown) {
        selectionCopy.pointerDown = false;
        scheduleSelectionCopy();
      }
    }
    window.addEventListener('pointerdown', function (e) {
      if (e.button === 0 && !el.selectionCopy.contains(e.target)) {
        selectionCopy.pointerDown = true;
      }
    }, true);
    window.addEventListener('pointerup', release, true);
    window.addEventListener('pointercancel', release, true);
    window.addEventListener('blur', release);
    // The end of a scrollbar drag, or a release outside the window, may never be reported.
    window.addEventListener('pointermove', function (e) {
      if (!(e.buttons & 1)) {
        release();
      }
    }, { capture: true, passive: true });

    // Capturing also hears code blocks and tables scrolling sideways.
    el.scroller.addEventListener('scroll', refreshSelectionCopy, { capture: true, passive: true });
    window.addEventListener('resize', refreshSelectionCopy);
  }

  // ---------- links: never navigate ----------

  function onLinkActivate(event) {
    var target = event.target;
    var anchor = target && target.closest ? target.closest('a[href], area[href]') : null;
    if (!anchor) {
      return;
    }

    event.preventDefault();
    event.stopPropagation();

    // While editing a click only places the cursor; the editor's link popover offers "Open".
    if (event.type !== 'click' || event.button !== 0 || !el.editor.hidden || !el.content.contains(anchor)) {
      return;
    }

    var href = anchor.getAttribute('href') || '';
    if (href.charAt(0) === '#') {
      var fragment = href.slice(1);
      try {
        fragment = decodeURIComponent(fragment);
      } catch (e) {
        // Keep the raw fragment.
      }
      scrollToFragment(fragment);
      return;
    }

    post({ type: 'link', href: href });
  }

  // ---------- drag & drop ----------

  function hasFiles(event) {
    var types = event.dataTransfer && event.dataTransfer.types;
    return !!types && Array.prototype.indexOf.call(types, 'Files') >= 0;
  }

  function onDragEnter(event) {
    if (!hasFiles(event)) {
      return;
    }
    event.preventDefault();
    dragDepth++;
    el.dropOverlay.hidden = false;
  }

  function onDragOver(event) {
    if (!hasFiles(event)) {
      return;
    }
    event.preventDefault();
    event.dataTransfer.dropEffect = 'copy';
  }

  function onDragLeave(event) {
    if (!hasFiles(event)) {
      return;
    }
    dragDepth = Math.max(0, dragDepth - 1);
    if (dragDepth === 0) {
      el.dropOverlay.hidden = true;
    }
  }

  function onDrop(event) {
    event.preventDefault();
    dragDepth = 0;
    el.dropOverlay.hidden = true;
    var files = event.dataTransfer && event.dataTransfer.files;
    if (files && files.length) {
      host.postWithFiles({ type: 'drop' }, files);
    }
  }

  // ---------- sheets (Android app only) ----------

  // One overlay at a time: a bottom sheet or the outline panel. Everything behind it is inert, the
  // focus moves into it and goes back to where it was, and the host's "back" closes it.
  //
  // The element is a child of <body> with class "sheet", role="dialog", aria-modal, aria-labelledby,
  // tabindex="-1" and hidden. A click on anything with [data-sheet-close] closes the open sheet.
  //
  // options, all optional:
  //   form         true: a tap on the dimmed area does not close it
  //   focus        the element to focus first (default: the sheet, so that its heading is read out)
  //   returnFocus  an element, or a function that puts the focus back itself (default: what had the
  //                focus; for a sheet opened from another sheet, whatever that one would go back to)
  //   onClose      called with the reason: 'close', 'scrim', 'back', 'escape', 'replaced', or what
  //                the caller gave to close()
  // Returns false when there are no sheets (Windows) or this one is already open.
  function openSheet(element, options) {
    if (!ON_ANDROID || (sheet && sheet.element === element)) {
      return false;
    }
    options = options || {};
    var returnFocus = options.returnFocus || (sheet ? sheet.returnFocus : document.activeElement);
    if (sheet) {
      endSheet('replaced');
    }

    sheet = { element: element, form: !!options.form, returnFocus: returnFocus, onClose: options.onClose, covered: cover(element) };
    el.body.classList.add('overlay-open');
    el.scrim.hidden = false;
    element.hidden = false;
    (options.focus || element).focus({ preventScroll: true });
    reportOverlay();
    return true;
  }

  // Returns whether there was a sheet to close.
  function closeSheet(reason) {
    if (!sheet) {
      return false;
    }
    var closed = endSheet(reason || 'close');
    if (!sheet) { // onClose may have opened the next one
      if (typeof closed.returnFocus === 'function') {
        closed.returnFocus();
      } else {
        returnFocusTo(closed.returnFocus);
      }
    }
    reportOverlay();
    return true;
  }

  function endSheet(reason) {
    var closed = sheet;
    sheet = null;
    closed.covered.forEach(function (item) {
      item.element.removeAttribute('inert');
      if (item.ariaHidden === null) {
        item.element.removeAttribute('aria-hidden');
      } else {
        item.element.setAttribute('aria-hidden', item.ariaHidden);
      }
    });
    el.body.classList.remove('overlay-open');
    el.scrim.hidden = true;
    if (closed.element !== el.outline) { // setOutlineVisible hides that one, and first notes its scroll position
      closed.element.hidden = true;
    }
    if (closed.onClose) {
      closed.onClose(reason);
    }
    return closed;
  }

  // Takes everything but the overlay and the dimmed area out of reach.
  function cover(element) {
    var covered = [];
    for (var node = element; node !== el.body; node = node.parentNode) {
      Array.prototype.forEach.call(node.parentNode.children, function (other) {
        if (other !== node && other !== el.scrim) {
          covered.push({ element: other, ariaHidden: other.getAttribute('aria-hidden') });
          other.setAttribute('inert', '');
          other.setAttribute('aria-hidden', 'true');
        }
      });
    }
    return covered;
  }

  // The host forwards Back while something is open.
  function reportOverlay() {
    if (overlayReported !== !!sheet) {
      overlayReported = !!sheet;
      post({ type: 'overlay', open: overlayReported });
    }
  }

  // The outline without its document, or the list of documents on the welcome screen.
  function closeOrphanedSheet() {
    if (sheet && ((sheet.element === el.outline && el.content.hidden) || (sheet.element === el.sheetDocs && !el.welcome.hidden))) {
      closeSheet('gone');
    }
  }

  function initSheets() {
    el.scrim.addEventListener('click', function () {
      if (sheet && !sheet.form) {
        closeSheet('scrim');
      }
    });
    document.addEventListener('click', function (e) {
      if (sheet && e.target.closest && e.target.closest('[data-sheet-close]')) {
        closeSheet('close');
      }
    });
    // In the capture phase, so that Escape never also leaves edit mode.
    document.addEventListener('keydown', function (e) {
      if (sheet && e.key === 'Escape' && !e.isComposing) {
        e.preventDefault();
        e.stopPropagation();
        closeSheet('escape');
      }
    }, true);
  }

  // ---------- phone layout (Android app only) ----------

  function updateDocuments(tabs, activeId) {
    phone.tabs = tabs;
    phone.activeId = activeId;
    updatePhoneBar();
    refreshDocumentLists();
  }

  function updatePhoneBar() {
    // Nothing to name or to list: the welcome screen, or the moment before the first document.
    var bare = !el.welcome.hidden || (!phone.tabs.length && el.error.hidden);
    var active = phone.tabs.find(function (tab) { return tab.id === phone.activeId; });
    var name = active ? active.name : 'JustMd';
    el.appTitle.hidden = !bare;
    el.docName.hidden = bare;
    el.docNameText.textContent = name;
    el.docNameDot.hidden = !phone.unsaved;
    el.docName.setAttribute('aria-label', name + (phone.unsaved ? ', unsaved changes' : '') + ', open documents');

    var count = phone.tabs.length;
    var unsaved = phone.tabs.some(function (tab) { return tab.dirty && tab.id !== phone.activeId; });
    el.btnDocs.hidden = bare;
    el.btnDocs.setAttribute('aria-label', 'Open documents, ' + count + ' open' + (unsaved ? ', another document has unsaved changes' : ''));
    el.docsCount.textContent = String(count);
    el.docsDot.hidden = !unsaved;
  }

  // Whether the document in the editor has unsaved changes. editor.js knows first.
  function setUnsaved(unsaved) {
    if (ON_ANDROID && phone.unsaved !== unsaved) {
      phone.unsaved = unsaved;
      updatePhoneBar();
    }
  }

  function openDocumentsSheet(opener) {
    var current = buildDocumentsList();
    openSheet(el.sheetDocs, { returnFocus: opener });
    if (current) {
      el.docsList.scrollTop = Math.max(0, current.offsetTop - (el.docsList.clientHeight - current.offsetHeight) / 2);
    }
  }

  // Rebuilds what is on screen after new "tabs" or "recent".
  function refreshDocumentLists() {
    keepListPlace(el.welcomeRecent, el.scroller, el.scroller, buildWelcomeRecent);
    if (sheet && sheet.element === el.sheetDocs) {
      keepListPlace(el.docsList, el.docsList, el.sheetDocs, buildDocumentsList);
    }
  }

  // The focus stays at its position in the list when the row it was on is gone.
  function keepListPlace(list, scroller, fallback, build) {
    var index = Array.prototype.indexOf.call(list.querySelectorAll('button'), document.activeElement);
    var top = scroller.scrollTop;
    build();
    if (index >= 0) {
      var buttons = list.querySelectorAll('button');
      (buttons[Math.min(index, buttons.length - 1)] || fallback).focus({ preventScroll: true });
      scroller.scrollTop = top;
    }
  }

  // Returns the row of the current document.
  function buildDocumentsList() {
    var currentRow = null;
    el.docsList.replaceChildren();
    if (phone.tabs.length) {
      var rows = phone.tabs.map(function (tab) {
        var current = tab.id === phone.activeId;
        var row = documentRow({
          name: tab.name,
          // The host sends the name again when it does not know the location.
          location: tab.path !== tab.name ? tab.path : '',
          state: tab.dirty ? 'Unsaved' : (tab.editing ? 'Editing' : ''),
          open: function () {
            closeSheet('pick');
            if (!current) {
              post({ type: 'activateTab', tabId: tab.id });
            }
          },
          removeLabel: 'Close ' + tab.name,
          remove: function () { post({ type: 'closeTab', tabId: tab.id }); }
        });
        if (current) {
          row.classList.add('current');
          row.firstChild.setAttribute('aria-current', 'true');
          currentRow = row;
        }
        return row;
      });
      addSection(el.docsList, 'Open', rows);
    }
    addRecentSection(el.docsList);
    return currentRow;
  }

  function buildWelcomeRecent() {
    el.welcomeRecent.replaceChildren();
    el.welcomeRecent.hidden = !addRecentSection(el.welcomeRecent);
  }

  // The files that are not open now. Each keeps its index in the list the host sent.
  function addRecentSection(container) {
    var rows = [];
    recent.files.forEach(function (file, index) {
      if (file.open) {
        return;
      }
      rows.push(documentRow({
        name: file.name,
        location: file.path.slice(0, Math.max(0, file.path.lastIndexOf('\\'))),
        state: '',
        open: function () {
          closeSheet('pick');
          openRecentFile(index);
        },
        removeLabel: 'Remove ' + file.name + ' from recent files',
        remove: function () { removeRecentFile(index); }
      }));
    });
    if (!rows.length) {
      return false;
    }
    addSection(container, 'Recent', rows);

    var clear = document.createElement('button');
    clear.type = 'button';
    clear.className = 'sheet-row clear-recent';
    clear.textContent = 'Clear recent files';
    clear.addEventListener('click', function () { post({ type: 'clearRecent' }); });
    container.appendChild(clear);
    return true;
  }

  function addSection(container, title, rows) {
    var heading = document.createElement('h3');
    heading.className = 'list-heading';
    heading.textContent = title;
    var list = document.createElement('ul');
    list.className = 'doc-list';
    list.setAttribute('role', 'list');
    list.setAttribute('aria-label', title);
    rows.forEach(function (row) { list.appendChild(row); });
    container.appendChild(heading);
    container.appendChild(list);
  }

  // Names and locations are untrusted: text only.
  function documentRow(options) {
    var row = document.createElement('li');
    row.className = 'doc-row';

    var open = document.createElement('button');
    open.type = 'button';
    open.className = 'doc-open';
    open.addEventListener('click', options.open);
    open.appendChild(textSpan('one-line', options.name, 'auto'));

    if (options.location || options.state) {
      var detail = textSpan('doc-detail', '', 'ltr');
      if (options.location) {
        detail.appendChild(textSpan('one-line', options.location, 'ltr'));
      }
      if (options.state) {
        detail.appendChild(textSpan('doc-state', (options.location ? '\u00a0\u00b7 ' : '') + options.state, 'ltr'));
      }
      open.appendChild(detail);
    }

    var remove = document.createElement('button');
    remove.type = 'button';
    remove.className = 'icon-btn';
    remove.setAttribute('aria-label', options.removeLabel);
    remove.innerHTML = CLOSE_ICON;
    remove.addEventListener('click', options.remove);

    row.appendChild(open);
    row.appendChild(remove);
    return row;
  }

  function textSpan(className, text, dir) {
    var span = document.createElement('span');
    span.className = className;
    span.dir = dir;
    span.textContent = text;
    return span;
  }

  function openMoreSheet() {
    var editing = !el.editor.hidden;
    if (editing && editorHooks && editorHooks.moreOpening) {
      editorHooks.moreOpening(); // to bring the rows in #more-editing up to date
    }
    el.moreEditing.hidden = !editing;
    el.moreOutline.hidden = el.content.hidden; // it lists the headings of the document being read
    el.moreTooLarge.hidden = el.content.hidden || !tooLargeToEdit;
    openSheet(el.sheetMore, { returnFocus: el.btnMore });
  }

  // Asks for a kind of file. md and txt are the texts of the two rows, { label, note }; pick gets
  // 'md' or 'txt' once the sheet has closed.
  function chooseFormat(title, md, txt, pick, returnFocus) {
    el.formatTitle.textContent = title;
    [['md', md], ['txt', txt]].forEach(function (row) {
      document.getElementById('format-' + row[0] + '-label').textContent = row[1].label;
      document.getElementById('format-' + row[0] + '-note').textContent = row[1].note;
    });
    pickFormat = pick;
    openSheet(el.sheetFormat, { returnFocus: returnFocus });
  }

  function chooseNewFile() {
    chooseFormat('New file',
      { label: 'Markdown document (.md)', note: 'With headings, lists, tables and other formatting' },
      { label: 'Plain text (.txt)', note: 'Only text, without formatting' },
      function (format) { post({ type: 'newFile', format: format }); });
  }

  function openOutlinePanel() {
    if (el.content.hidden) {
      return;
    }
    setOutlineVisible(true, false);
    openSheet(el.outline, {
      returnFocus: sheet ? null : el.btnOutline,
      onClose: function () { setOutlineVisible(false, false); }
    });
    if (outline.activeNode) {
      refreshActiveDisplay(true);
    }
  }

  // The text size applies to #content and #editor only: viewer.css has one rule per step.
  function applyZoom(factor) {
    var percent = Number(factor) * 100;
    if (!(percent > 0)) {
      return;
    }
    var step = ZOOM_STEPS.reduce(function (best, other) {
      return Math.abs(other - percent) < Math.abs(best - percent) ? other : best;
    });
    if (step !== phone.zoom) {
      var root = el.editor.hidden ? el.content : el.editor;
      if (root.children.length === 1 && root.children[0].tagName === 'DIV') {
        root = root.children[0]; // the wrapper of a right-to-left or a plain-text document
      }
      var anchor = readingAnchorIn(root);
      phone.zoom = step;
      el.root.setAttribute('data-zoom', String(step));
      restoreReadingAnchor(anchor);
    }
    el.zoomValue.textContent = step + '%';
    // Not "disabled": that would drop the focus from the button just used.
    el.zoomOut.setAttribute('aria-disabled', step === ZOOM_STEPS[0] ? 'true' : 'false');
    el.zoomIn.setAttribute('aria-disabled', step === ZOOM_STEPS[ZOOM_STEPS.length - 1] ? 'true' : 'false');
  }

  // Shown at once, so that quick taps add up; the host's answer then confirms it.
  function changeZoom(by) {
    var step = ZOOM_STEPS[ZOOM_STEPS.indexOf(phone.zoom) + by];
    if (step) {
      applyZoom(step / 100);
      post({ type: 'setZoom', zoom: step / 100 });
    }
  }

  function initPhone(openFile) {
    initSheets();

    // The desktop's side panel becomes a dialog, with a heading that stays in view and a Close button.
    var head = document.createElement('div');
    head.className = 'sheet-head';
    var heading = document.getElementById('outline-heading');
    var close = document.createElement('button');
    close.type = 'button';
    close.className = 'icon-btn';
    close.setAttribute('data-sheet-close', '');
    close.setAttribute('aria-label', 'Close');
    close.innerHTML = '<svg viewBox="0 0 24 24" aria-hidden="true"><path d="M6 6l12 12M18 6L6 18"/></svg>';
    el.outline.insertBefore(head, heading);
    head.appendChild(heading);
    head.appendChild(close);
    heading.setAttribute('role', 'heading');
    heading.setAttribute('aria-level', '2');
    el.outline.setAttribute('role', 'dialog');
    el.outline.setAttribute('aria-modal', 'true');
    el.outline.removeAttribute('aria-label');
    el.outline.setAttribute('aria-labelledby', 'outline-heading');
    el.outline.tabIndex = -1;
    el.btnOutline.setAttribute('aria-label', 'Open outline');
    el.btnOutline.setAttribute('aria-haspopup', 'dialog');
    el.btnOutline.removeAttribute('aria-pressed');

    [el.docName, el.btnDocs].forEach(function (button) {
      button.addEventListener('click', function () { openDocumentsSheet(button); });
    });
    document.getElementById('btn-docs-open').addEventListener('click', function () {
      closeSheet('pick');
      openFile();
    });
    document.getElementById('btn-docs-new').addEventListener('click', chooseNewFile);
    ['md', 'txt'].forEach(function (format) {
      document.getElementById('format-' + format).addEventListener('click', function () {
        closeSheet('pick');
        pickFormat(format);
      });
    });

    el.btnMore.addEventListener('click', openMoreSheet);
    el.moreOutline.addEventListener('click', openOutlinePanel);
    el.zoomOut.addEventListener('click', function () { changeZoom(-1); });
    el.zoomIn.addEventListener('click', function () { changeZoom(1); });
    el.themeChoice.addEventListener('change', function (e) {
      post({ type: 'setTheme', mode: e.target.value });
    });
  }

  // ---------- API for editor.js ----------

  window.JustMdViewer = {
    purifyConfig: PURIFY_CONFIG,
    localImageUrl: localImageUrl,
    // Same sanitising as a rendered document; returns a fragment, or null without DOMPurify.
    sanitize: function (html) {
      var purify = window.DOMPurify;
      if (!purify || !purify.isSupported) {
        return null;
      }
      var fragment = purify.sanitize(String(html || ''), PURIFY_CONFIG);
      fragment.querySelectorAll('input').forEach(function (input) {
        if ((input.getAttribute('type') || '').toLowerCase() !== 'checkbox') {
          input.remove();
        }
      });
      return fragment;
    },
    post: post,
    receive: onHostMessage,
    showEditor: showEditor,
    leaveEditor: leaveEditor,
    setUnsaved: setUnsaved,
    // Android only, see "sheets" above: open(element, options), close(reason), current().
    sheets: {
      open: openSheet,
      close: closeSheet,
      current: function () { return sheet ? sheet.element : null; }
    },
    chooseFormat: chooseFormat, // Android only
    currentTabId: function () { return currentTabId; },
    setHooks: function (hooks) { editorHooks = hooks; },
    setDevSink: function (sink) { devSink = host.present ? null : sink; }
  };

  // ---------- startup ----------

  function init() {
    if (window.DOMPurify && window.DOMPurify.isSupported) {
      installSanitizerHooks();
    }
    if (window.hljs) {
      window.hljs.configure({ ignoreUnescapedHTML: true, throwUnescapedHTML: false });
    }

    document.addEventListener('click', onLinkActivate, true);
    document.addEventListener('auxclick', onLinkActivate, true);
    document.addEventListener('dragenter', onDragEnter);
    document.addEventListener('dragover', onDragOver);
    document.addEventListener('dragleave', onDragLeave);
    document.addEventListener('drop', onDrop);

    // Dropping something that is not a file (text, links) must not navigate either.
    window.addEventListener('dragover', function (e) { e.preventDefault(); });
    window.addEventListener('drop', function (e) { e.preventDefault(); });

    document.addEventListener('keydown', function (e) {
      if (e.key === 'Escape' && !el.selectionCopy.hidden) {
        selectionCopy.dismissed = true;
        hideSelectionCopy();
      } else if (e.key === 'Escape' && el.editor.hidden && outline.visible && window.matchMedia('(max-width: 860px)').matches) {
        setOutlineVisible(false, true);
      }
    });

    // View state for the host (per tab): reported shortly after scrolling stops.
    el.scroller.addEventListener('scroll', scheduleTabState, { passive: true });
    el.outline.addEventListener('scroll', function () {
      if (outline.visible) {
        scheduleTabState();
      }
    }, { passive: true });
    ['wheel', 'pointerdown', 'keydown', 'touchstart'].forEach(function (type) {
      el.scroller.addEventListener(type, cancelPendingRestore, { passive: true });
    });
    el.content.addEventListener('load', onContentLoad, true);
    el.content.addEventListener('copy', onPlainCopy);

    el.tabs.addEventListener('keydown', onTabsKeyDown);
    el.tabs.addEventListener('wheel', function (e) {
      if (Math.abs(e.deltaY) > Math.abs(e.deltaX)) {
        el.tabs.scrollLeft += e.deltaY;
        e.preventDefault();
      }
    }, { passive: false });

    if (ON_ANDROID) {
      // The strip is narrow enough there for the Edit button, which appears with the document and
      // so after the tabs, to push the end of the active tab out of view.
      new ResizeObserver(showActiveTab).observe(el.tabs);
    }

    el.outlineTree.addEventListener('keydown', onTreeKeyDown);
    el.outlineTree.addEventListener('focusin', function (e) {
      var node = outline.nodes.find(function (n) { return n.li === e.target; });
      if (node) {
        setFocusable(node);
      }
    });
    initResizer();
    initRecentMenu();
    initSelectionCopy();
    window.addEventListener('resize', function () {
      if (outline.width !== clampWidth(outline.width)) {
        setOutlineWidth(outline.width, false);
      }
    });

    function openFile() { post({ type: 'open' }); }
    document.getElementById('btn-open').addEventListener('click', openFile);
    document.getElementById('btn-welcome-open').addEventListener('click', openFile);
    document.getElementById('btn-error-open').addEventListener('click', openFile);
    function newFile() { post({ type: 'newFile' }); }
    document.getElementById('btn-new').addEventListener('click', newFile);
    document.getElementById('btn-welcome-new').addEventListener('click', ON_ANDROID ? chooseNewFile : newFile);
    el.btnTheme.addEventListener('click', function () { post({ type: 'cycleTheme' }); });
    el.btnOutline.addEventListener('click', toggleOutline);
    if (ON_ANDROID) {
      initPhone(openFile);
    }

    setOutlineWidth(OUTLINE_DEFAULT, false);
    if (host.present) {
      host.onMessage(onHostMessage);
      // After every deferred script, so editor.js sees an "edit" sent in answer to "ready".
      document.addEventListener('DOMContentLoaded', function () { post({ type: 'ready' }); });
    } else {
      showWelcome();
    }
  }

  init();
})();
