import assert from 'node:assert/strict';
import { readFileSync } from 'node:fs';
import { dirname, join, resolve } from 'node:path';
import { test } from 'node:test';
import { fileURLToPath } from 'node:url';
import vm from 'node:vm';

const web = resolve(dirname(fileURLToPath(import.meta.url)), '..', '..', '..', 'src', 'JustMd', 'web');
const source = readFileSync(join(web, 'theme-init.js'), 'utf8');

function themeFor(search, systemDark) {
  const attributes = {};
  vm.runInNewContext(source, {
    URLSearchParams,
    window: {
      location: { search },
      matchMedia: (query) => ({ matches: query === '(prefers-color-scheme: dark)' && systemDark }),
    },
    document: { documentElement: { setAttribute: (name, value) => { attributes[name] = value; } } },
  });
  return attributes['data-theme'];
}

test('the theme parameter decides, whatever the system prefers', () => {
  for (const systemDark of [true, false]) {
    assert.equal(themeFor('?theme=dark', systemDark), 'dark');
    assert.equal(themeFor('?theme=light', systemDark), 'light');
    assert.equal(themeFor('?theme=other', systemDark), 'light');
    assert.equal(themeFor('?theme=', systemDark), 'light');
  }
});

test('without the parameter the system preference decides', () => {
  assert.equal(themeFor('', true), 'dark');
  assert.equal(themeFor('', false), 'light');
  assert.equal(themeFor('?devEdit=1', true), 'dark');
});
