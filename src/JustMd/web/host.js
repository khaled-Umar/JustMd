// The page's only link to the app that hosts it: WebView2 on Windows, a JavaScript interface
// object (window.justmdHost) on Android, or nothing when the page is opened in a plain browser.
// It never defines or imitates window.chrome.webview: other scripts on Android test for that
// object and misbehave when they find a fake one.
(function () {
  'use strict';

  var webview = window.chrome && window.chrome.webview ? window.chrome.webview : null;
  var android = !webview && window.justmdHost && typeof window.justmdHost.post === 'function' ? window.justmdHost : null;
  var present = !!(webview || android);
  // Dev only: ?devHost=android shows the phone layout in a plain browser. There is still no host, so
  // "present" stays false and the stand-in of ?devEdit=1 (see editor.js) gets the messages.
  var devAndroid = !present && !!window.location && new URLSearchParams(window.location.search).get('devHost') === 'android';
  var kind = webview ? 'webview2' : android || devAndroid ? 'android' : 'none';

  document.documentElement.classList.add('host-' + kind); // for the styles that apply to one host only

  var listener = null;
  var queue = []; // messages that arrived before there was a listener

  function deliver(message) {
    if (listener) {
      listener(message);
    } else {
      queue.push(message);
    }
  }

  function post(message) {
    if (webview) {
      webview.postMessage(message);
    } else if (android) {
      android.post(JSON.stringify(message));
    }
  }

  // Only WebView2 can hand dropped files to the host. Returns whether the message was sent.
  function postWithFiles(message, files) {
    if (!webview || !webview.postMessageWithAdditionalObjects) {
      return false;
    }
    webview.postMessageWithAdditionalObjects(message, files);
    return true;
  }

  function onMessage(callback) {
    listener = callback;
    var waiting = queue;
    queue = [];
    waiting.forEach(deliver);
  }

  // Called by the Android app, with the message as a JSON string.
  function receive(message) {
    if (typeof message === 'string') {
      try {
        message = JSON.parse(message);
      } catch (e) {
        return;
      }
    }
    deliver(message);
  }

  if (webview) {
    webview.addEventListener('message', function (e) { deliver(e.data); });
  }

  window.JustMdHost = {
    kind: kind,
    present: present,
    post: post,
    postWithFiles: postWithFiles,
    onMessage: onMessage,
    receive: receive
  };
})();
