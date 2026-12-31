// Runs synchronously in <head> so the first paint already uses the right theme (no white flash).
// The Windows host always passes ?theme=; without it the system preference decides.
(function () {
  'use strict';
  var theme = new URLSearchParams(window.location.search).get('theme');
  var dark = theme === null ? window.matchMedia('(prefers-color-scheme: dark)').matches : theme === 'dark';
  document.documentElement.setAttribute('data-theme', dark ? 'dark' : 'light');
})();
