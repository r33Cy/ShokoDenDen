import test from 'node:test';
import assert from 'node:assert/strict';
import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const settingsHtmlPath = path.resolve(__dirname, '../../../src/ShokoDenDen/Web/settings.html');
const settingsHtml = fs.readFileSync(settingsHtmlPath, 'utf8');

function extractScriptSource(html) {
  const match = html.match(/<script>([\s\S]*?)<\/script>/i);
  assert.ok(match, 'settings.html must contain an inline <script> block');
  return match[1];
}

function createClassList(initial = []) {
  const set = new Set(initial);
  return {
    add: (...tokens) => tokens.forEach(t => set.add(t)),
    remove: (...tokens) => tokens.forEach(t => set.delete(t)),
    toggle: (token, force) => {
      if (force === undefined) {
        if (set.has(token)) {
          set.delete(token);
          return false;
        }
        set.add(token);
        return true;
      }
      if (force) set.add(token);
      else set.delete(token);
      return Boolean(force);
    },
    contains: token => set.has(token),
  };
}

function createMockElement(tagName, id = '', byIdMap) {
  const listeners = new Map();
  const attributes = new Map();
  const children = [];

  const el = {
    tagName: tagName.toUpperCase(),
    id,
    type: 'text',
    value: '',
    checked: false,
    disabled: false,
    placeholder: '',
    htmlFor: '',
    textContent: '',
    dataset: {},
    style: {
      setProperty() {},
    },
    classList: createClassList(),
    children,
    set className(val) {
      el.classList = createClassList(String(val).split(/\s+/).filter(Boolean));
    },
    get className() {
      return '';
    },
    appendChild(node) {
      el.append(node);
      return node;
    },
    append(...nodes) {
      for (const node of nodes) {
        if (node && Array.isArray(node.children) && node.isFragment) {
          children.push(...node.children);
        } else {
          children.push(node);
        }
      }
    },
    replaceChildren(...nodes) {
      children.length = 0;
      el.append(...nodes);
    },
    querySelectorAll(selector) {
      const wantInput = selector.includes('input');
      const wantButton = selector.includes('button');
      const result = [];
      const visit = node => {
        if (!node || typeof node !== 'object') return;
        const tag = (node.tagName || '').toLowerCase();
        if ((wantInput && tag === 'input') || (wantButton && tag === 'button')) {
          result.push(node);
        }
        if (Array.isArray(node.children)) {
          node.children.forEach(visit);
        }
      };
      visit(el);
      return result;
    },
    addEventListener(type, fn) {
      if (!listeners.has(type)) listeners.set(type, []);
      listeners.get(type).push(fn);
    },
    dispatchEvent(event) {
      event.target ??= el;
      event.preventDefault ??= () => {};
      for (const fn of listeners.get(event.type) || []) {
        fn(event);
      }
    },
    click() {
      el.dispatchEvent({ type: 'click' });
    },
    focus() {
      el.focused = true;
    },
    setAttribute(name, val) {
      attributes.set(name, String(val));
    },
    getAttribute(name) {
      return attributes.get(name) ?? null;
    },
    getBoundingClientRect() {
      return { height: 640 };
    },
  };

  if (id && byIdMap) {
    byIdMap.set(id, el);
  }
  return el;
}

function createHarness({
  pathname = '/api/v3/Plugin/ShokoDenDen/Settings',
  sessionApiKey = 'admin-key-123',
  localApiKey = '',
  embedded = true,
  fetchHandler,
} = {}) {
  const byId = new Map();
  const knownIds = [
    ['dirty-badge', 'span', ['dirty-badge', 'hidden']],
    ['status-banner', 'div', ['banner', 'hidden']],
    ['auth-panel', 'section', ['card', 'hidden']],
    ['auth-form', 'form', ['input-row']],
    ['auth-key-input', 'input', []],
    ['auth-submit-btn', 'button', ['btn-primary']],
    ['settings-form', 'form', ['container', 'hidden']],
    ['webhook-url', 'input', []],
    ['webhook-reveal-btn', 'button', ['btn-secondary', 'hidden']],
    ['webhook-clear-btn', 'button', ['btn-secondary', 'hidden']],
    ['webui-base-url', 'input', []],
    ['instance-name', 'input', []],
    ['events-list', 'div', ['toggle-list']],
    ['reset-confirm-box', 'div', ['confirm-box', 'hidden']],
    ['reset-cancel-btn', 'button', ['btn-secondary']],
    ['reset-confirm-btn', 'button', ['btn-danger']],
    ['test-webhook-btn', 'button', ['btn-secondary']],
    ['reset-templates-btn', 'button', ['btn-warning']],
    ['discard-btn', 'button', ['btn-secondary']],
    ['save-btn', 'button', ['btn-primary']],
  ];

  for (const [id, tag, classes] of knownIds) {
    const el = createMockElement(tag, id, byId);
    el.classList = createClassList(classes);
    if (id === 'save-btn' || id === 'discard-btn') {
      el.disabled = true;
    }
    if (id === 'webhook-url' || id === 'auth-key-input') {
      el.type = 'password';
    }
  }

  const form = byId.get('settings-form');
  form.append(
    byId.get('webhook-url'),
    byId.get('webhook-reveal-btn'),
    byId.get('webhook-clear-btn'),
    byId.get('webui-base-url'),
    byId.get('instance-name'),
    byId.get('events-list'),
    byId.get('reset-cancel-btn'),
    byId.get('reset-confirm-btn'),
    byId.get('test-webhook-btn'),
    byId.get('reset-templates-btn'),
    byId.get('discard-btn'),
    byId.get('save-btn'),
  );

  const mainEl = createMockElement('main', '', byId);
  mainEl.getBoundingClientRect = () => ({ height: 680 });

  const documentElement = createMockElement('html', '', null);
  const body = createMockElement('body', '', null);
  const frameElement = embedded ? { style: {} } : null;

  const document = {
    documentElement,
    body,
    getElementById: id => byId.get(id) ?? null,
    querySelector: selector => (selector === 'main.container' ? mainEl : null),
    createElement: tag => {
      const node = createMockElement(tag, '', null);
      let assignedId = '';
      Object.defineProperty(node, 'id', {
        get: () => assignedId,
        set: val => {
          assignedId = val;
          if (val) byId.set(val, node);
        },
      });
      return node;
    },
    createDocumentFragment: () => ({
      isFragment: true,
      children: [],
      append(...n) { this.children.push(...n); },
      appendChild(n) { this.children.push(n); return n; },
    }),
  };

  const requests = [];
  const fetch = async (url, options = {}) => {
    requests.push({ url, options });
    return fetchHandler(url, options);
  };

  const sandbox = {
    console,
    Headers,
    Error,
    JSON,
    Math,
    Array,
    Object,
    String,
    Boolean,
    Number,
    encodeURIComponent,
    parseFloat,
    document,
    location: { pathname },
    frameElement,
    sessionStorage: {
      getItem: key => (key === 'state' && sessionApiKey ? JSON.stringify({ apiSession: { apikey: sessionApiKey } }) : null),
    },
    localStorage: {
      getItem: key => (key === 'apiSession' && localApiKey ? JSON.stringify({ apikey: localApiKey }) : null),
    },
    fetch,
    getComputedStyle: () => ({
      paddingTop: '24px',
      paddingBottom: '24px',
      getPropertyValue: () => '',
    }),
    requestAnimationFrame: cb => {
      cb();
      return 1;
    },
    addEventListener() {},
    ResizeObserver: class {
      observe() {}
    },
  };

  sandbox.window = sandbox;
  sandbox.parent = embedded
    ? { document: { querySelector: () => null }, getComputedStyle: () => ({ getPropertyValue: () => '' }) }
    : sandbox;

  const script = new vm.Script(extractScriptSource(settingsHtml), { filename: 'settings.html' });
  vm.createContext(sandbox);
  script.runInContext(sandbox);

  return {
    byId,
    documentElement,
    body,
    frameElement,
    requests,
    flush: () => new Promise(resolve => setTimeout(resolve, 0)),
  };
}

function jsonResponse(body, status = 200) {
  return {
    status,
    ok: status >= 200 && status < 300,
    text: async () => (body === undefined ? '' : JSON.stringify(body)),
  };
}

test('settings.html script parses without syntax errors', () => {
  const source = extractScriptSource(settingsHtml);
  assert.doesNotThrow(() => new vm.Script(source, { filename: 'settings.html' }));
});

test('deriveApiBase supports root and reverse-proxy subpaths', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const urls = [];
  const harness = createHarness({
    pathname: '/shoko/api/v3/Plugin/ShokoDenDen/Settings',
    fetchHandler: url => {
      urls.push(url);
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        ShokoWebUiBaseUrl: null,
        InstanceName: null,
        EnabledEvents: { ReleaseSaved: true },
      });
    },
  });

  await harness.flush();

  assert.equal(
    urls[0],
    '/shoko/api/v3/Configuration?pluginID=7e4c8d1b-3f5a-4b92-8e61-2d0a9f3c5b74',
  );
  assert.equal(urls[1], `/shoko/api/v3/Configuration/${configId}`);
});

test('masked webhook sentinel is preserved on save, toggled via Clear, and reset on Discard', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const savedPayloads = [];
  const sentinel = '***SECRET-UNCHANGED:abc123***';

  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        savedPayloads.push(JSON.parse(options.body));
        return jsonResponse({ Refresh: false });
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: sentinel,
        ShokoWebUiBaseUrl: 'http://10.0.0.32:8111',
        InstanceName: 'Home Shoko',
        EnabledEvents: { ReleaseSaved: true, MappingFailed: true },
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  assert.equal(byId.get('webhook-url').value, '');
  assert.equal(byId.get('webhook-clear-btn').classList.contains('hidden'), false);
  assert.equal(byId.get('save-btn').disabled, true);
  assert.equal(byId.get('discard-btn').disabled, true);

  // Edit another field and save -> sentinel must still be sent intact.
  byId.get('instance-name').value = 'Updated Shoko';
  byId.get('instance-name').dispatchEvent({ type: 'input' });
  assert.equal(byId.get('save-btn').disabled, false);

  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.equal(savedPayloads[0].DiscordWebhookUrl, sentinel);
  assert.equal(savedPayloads[0].InstanceName, 'Updated Shoko');

  // Clicking Clear marks form dirty; Discard restores clean snapshot.
  byId.get('webhook-clear-btn').click();
  assert.equal(byId.get('save-btn').disabled, false);
  assert.equal(byId.get('webhook-clear-btn').textContent, 'Undo Clear');

  byId.get('discard-btn').click();
  assert.equal(byId.get('save-btn').disabled, true);
  assert.equal(byId.get('webhook-clear-btn').textContent, 'Clear');
});

test('validation errors from PUT render in status banner without discarding edits', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        return jsonResponse({
          ValidationErrors: {
            DiscordWebhookUrl: ['The Discord Webhook URL must be a valid HTTPS Discord webhook endpoint.'],
          },
        });
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        EnabledEvents: { ReleaseSaved: true },
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  byId.get('webhook-url').value = 'http://invalid.example/webhook';
  byId.get('webhook-url').dispatchEvent({ type: 'input' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  const banner = byId.get('status-banner');
  assert.equal(banner.classList.contains('hidden'), false);
  assert.equal(banner.classList.contains('theme-danger'), true);
  assert.equal(byId.get('webhook-url').value, 'http://invalid.example/webhook');
});

test('HTTP 401/403 switches to auth panel and setupIframeAutoResize respects embedding context', async () => {
  const embeddedHarness = createHarness({
    embedded: true,
    fetchHandler: () => jsonResponse({}, 401),
  });
  await embeddedHarness.flush();

  assert.equal(embeddedHarness.byId.get('auth-panel').classList.contains('hidden'), false);
  assert.equal(embeddedHarness.byId.get('settings-form').classList.contains('hidden'), true);
  assert.equal(embeddedHarness.documentElement.classList.contains('embedded-autoresize'), true);
  assert.equal(embeddedHarness.frameElement.style.height, '728px');

  const standaloneHarness = createHarness({
    embedded: false,
    sessionApiKey: '',
    fetchHandler: () => jsonResponse({}),
  });
  await standaloneHarness.flush();

  assert.equal(standaloneHarness.byId.get('auth-panel').classList.contains('hidden'), false);
  assert.equal(standaloneHarness.documentElement.classList.contains('embedded-autoresize'), false);
});

test('saving settings preserves existing Batching configuration in PUT payload', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const savedPayloads = [];
  const batchingConfig = {
    Enabled: true,
    WindowSeconds: 20,
    MaxWaitSeconds: 90,
    MinimumBatchSize: 3,
  };

  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        savedPayloads.push(JSON.parse(options.body));
        return jsonResponse({});
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        InstanceName: 'Initial',
        EnabledEvents: { ReleaseSaved: true },
        Batching: batchingConfig,
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  byId.get('instance-name').value = 'Updated';
  byId.get('instance-name').dispatchEvent({ type: 'input' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.equal(savedPayloads[0].InstanceName, 'Updated');
  assert.deepEqual(savedPayloads[0].Batching, batchingConfig);
});

test('saving settings preserves unrendered EnabledEvents keys such as ReleaseDeleted and SeriesRemoved', async () => {
  const configId = '7220f170-c9ef-55b8-ab27-d82ef204acc5';
  const savedPayloads = [];

  const harness = createHarness({
    fetchHandler: (url, options) => {
      if (url.endsWith(`/Configuration/${configId}`) && options.method === 'PUT') {
        savedPayloads.push(JSON.parse(options.body));
        return jsonResponse({});
      }
      if (url.includes('/Configuration?pluginID=')) {
        return jsonResponse([{ ID: configId }]);
      }
      return jsonResponse({
        DiscordWebhookUrl: null,
        InstanceName: 'Initial',
        EnabledEvents: { ReleaseSaved: true, ReleaseDeleted: true, SeriesRemoved: true },
      });
    },
  });

  await harness.flush();

  const { byId } = harness;
  byId.get('instance-name').value = 'Updated';
  byId.get('instance-name').dispatchEvent({ type: 'input' });
  byId.get('settings-form').dispatchEvent({ type: 'submit' });
  await harness.flush();

  assert.equal(savedPayloads.length, 1);
  assert.equal(savedPayloads[0].EnabledEvents.ReleaseDeleted, true);
  assert.equal(savedPayloads[0].EnabledEvents.SeriesRemoved, true);
  assert.equal(savedPayloads[0].EnabledEvents.ReleaseSaved, true);
});
