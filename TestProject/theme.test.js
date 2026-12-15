'use strict';

const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const test = require('node:test');
const vm = require('node:vm');

const script = fs.readFileSync(path.join(__dirname, '..', 'CrashDumpAnalyzer', 'wwwroot', 'js', 'theme.js'), 'utf8');
const siteScript = fs.readFileSync(path.join(__dirname, '..', 'CrashDumpAnalyzer', 'wwwroot', 'js', 'site.js'), 'utf8');

function loadTheme({ dark = false, cookie = '', previous = null, blockCookies = false, checkbox = true, site = false } = {}) {
    let savedCookie = cookie;
    let previousTheme = previous;
    let theme = 'light';
    let listener;
    let writes = 0;
    let changes = 0;
    const errors = [];
    const alerts = [];
    const documentListeners = {};
    const toggle = checkbox ? {
        checked: false,
        addEventListener(type, callback) { this[type] = callback; }
    } : null;
    const media = {
        matches: dark,
        addEventListener(type, callback) {
            assert.equal(type, 'change');
            listener = callback;
        }
    };
    const document = {
        get cookie() { return savedCookie; },
        set cookie(value) {
            writes++;
            if (!blockCookies) savedCookie = value.split(';')[0];
        },
        documentElement: {
            setAttribute(name, value) {
                assert.equal(name, 'data-bs-theme');
                theme = value;
            },
            getAttribute(name) {
                assert.equal(name, 'data-bs-theme');
                return theme;
            }
        },
        getElementById(id) {
            assert.equal(id, 'flexSwitchCheckDefault');
            return toggle;
        },
        querySelectorAll() { return []; },
        addEventListener(type, callback) { documentListeners[type] = callback; },
        dispatchEvent(event) {
            assert.equal(event.type, 'themechange');
            changes++;
            documentListeners[event.type]?.(event);
        }
    };
    const context = vm.createContext({
        document,
        window: { matchMedia: query => { assert.equal(query, '(prefers-color-scheme: dark)'); return media; } },
        location: { protocol: 'https:' },
        localStorage: {
            getItem: key => { assert.equal(key, 'theme'); return previousTheme; },
            removeItem: key => { assert.equal(key, 'theme'); previousTheme = null; }
        },
        console: { error: (...args) => errors.push(args) },
        alert: message => alerts.push(message),
        Event: class { constructor(type) { this.type = type; } },
        $: selector => {
            if (selector === document) return { ready: callback => callback() };
            if (typeof selector === 'function') return;
            return { each() {} };
        }
    });
    vm.runInContext(script, context);
    if (site) vm.runInContext(siteScript, context);
    return {
        get theme() { return theme; },
        get cookie() { return savedCookie; },
        get previous() { return previousTheme; },
        get writes() { return writes; },
        get changes() { return changes; },
        toggle,
        errors,
        alerts,
        setSystem(dark) { listener({ matches: dark }); },
        choose(value) { return vm.runInContext(`themePreference.set('${value}')`, context); },
        changeSwitch(dark) { toggle.checked = dark; toggle.change(); }
    };
}

test('defaults to the system preference without saving a cookie', () => {
    for (const [dark, expected] of [[false, 'light'], [true, 'dark']]) {
        const page = loadTheme({ dark });
        assert.equal(page.theme, expected);
        assert.equal(page.toggle.checked, dark);
        assert.equal(page.writes, 0);
    }
});

test('follows system changes and synchronizes the toggle', () => {
    const page = loadTheme();
    page.setSystem(true);
    assert.equal(page.theme, 'dark');
    assert.equal(page.toggle.checked, true);
    page.setSystem(false);
    assert.equal(page.theme, 'light');
    assert.equal(page.toggle.checked, false);
    assert.equal(page.changes, 2);
    assert.equal(page.writes, 0);
});

test('saved preferences override the system, including after a selection', () => {
    for (const [cookie, dark, expected] of [['theme=light', true, 'light'], ['theme=dark', false, 'dark']]) {
        const page = loadTheme({ cookie, dark });
        assert.equal(page.theme, expected);
        page.setSystem(!dark);
        assert.equal(page.theme, expected);
        assert.equal(page.changes, 0);
    }
    const page = loadTheme();
    assert.equal(page.choose('light'), true);
    page.setSystem(true);
    assert.equal(page.theme, 'light');
    assert.equal(page.cookie, 'theme=light');
    assert.equal(loadTheme({ cookie: page.cookie, dark: true }).theme, 'light');
});

test('the switch saves an explicit preference and ignores later system changes', () => {
    const page = loadTheme({ dark: true, site: true });
    assert.equal(page.toggle.checked, true);
    page.changeSwitch(false);
    assert.equal(page.theme, 'light');
    assert.equal(page.cookie, 'theme=light');
    page.setSystem(false);
    page.setSystem(true);
    assert.equal(page.theme, 'light');
    assert.equal(page.toggle.checked, false);
});

test('a failed switch save restores the current system theme', () => {
    const page = loadTheme({ dark: true, site: true, blockCookies: true });
    page.changeSwitch(false);
    assert.equal(page.theme, 'dark');
    assert.equal(page.toggle.checked, true);
    assert.equal(page.alerts.length, 1);
    page.setSystem(false);
    assert.equal(page.theme, 'light');
    assert.equal(page.toggle.checked, false);
});

test('migrates the previous preference and respects it when cookies are blocked', () => {
    const page = loadTheme({ dark: false, previous: 'dark' });
    assert.equal(page.theme, 'dark');
    assert.equal(page.cookie, 'theme=dark');
    assert.equal(page.previous, null);
    page.setSystem(false);
    assert.equal(page.theme, 'dark');

    const blocked = loadTheme({ dark: false, previous: 'dark', blockCookies: true });
    assert.equal(blocked.theme, 'dark');
    assert.equal(blocked.previous, 'dark');
    assert.equal(blocked.errors.length, 1);
    blocked.setSystem(false);
    assert.equal(blocked.theme, 'dark');
});

test('cookie preference takes precedence over legacy storage', () => {
    const page = loadTheme({ dark: true, cookie: 'theme=light', previous: 'dark' });
    assert.equal(page.theme, 'light');
    assert.equal(page.previous, null);
    assert.equal(page.writes, 0);
});

test('invalid preferences fall back to the system and setup needs no toggle', () => {
    const page = loadTheme({ dark: true, cookie: 'theme=invalid', previous: 'invalid', checkbox: false });
    assert.equal(page.theme, 'dark');
    page.setSystem(false);
    assert.equal(page.theme, 'light');
    assert.equal(page.writes, 0);
});
