import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const source = await readFile(new URL(
  '../../../../Assets/WebGLTemplates/ShapeRuckus/TemplateData/shape-ruckus-auth.js', import.meta.url), 'utf8');

function response(status, fields) {
  return { status, ok: status >= 200 && status < 300, json: async () => ({ fields }) };
}

async function browser(walletResponses) {
  const window = { ShapeRuckusAuthConfig: { firebase: { projectId: 'demo-wallet', apiKey: 'fake-key' } } };
  const requests = [];
  const fetch = async (url, options) => {
    if (url.includes('signInWithPassword')) {
      return { ok: true, json: async () => ({ localId: 'player1', idToken: 'login-token', refreshToken: 'refresh-token' }) };
    }
    if (url.startsWith('https://securetoken.googleapis.com')) {
      return { ok: true, json: async () => ({ user_id: 'player1', id_token: 'current-token', refresh_token: 'new-refresh-token' }) };
    }
    requests.push({ url, options });
    assert.ok(walletResponses.length);
    return walletResponses.shift();
  };
  vm.runInNewContext(source, { window, URLSearchParams, AbortController, setTimeout, clearTimeout, fetch });

  const auth = window.ShapeRuckusAuth;
  assert.equal((await auth.request('login', { email: 'player@example.test', password: 'fake-password' })).uid, 'player1');
  return { auth, requests };
}

test('the signed-in account reads exact Firestore balances without a write', async () => {
  const { auth, requests } = await browser([
    response(200, { coins: { integerValue: '9223372036854775807' }, gems: { integerValue: '80' } })
  ]);

  const wallet = await auth.request('balance', { uid: 'another-player' });
  assert.equal(wallet.coins, '9223372036854775807');
  assert.equal(wallet.gems, '80');
  assert.equal(requests.length, 1);
  assert.equal(requests[0].url, 'https://firestore.googleapis.com/v1/projects/demo-wallet/databases/(default)/documents/wallets/player1');
  assert.equal(requests[0].options.headers.Authorization, 'Bearer current-token');
  assert.equal(requests[0].options.method, undefined);
});

test('a missing document is created only with zero balances', async () => {
  const zero = { coins: { integerValue: '0' }, gems: { integerValue: '0' } };
  const { auth, requests } = await browser([response(404), response(200, zero)]);
  const wallet = await auth.request('balance', {});
  assert.equal(wallet.coins, '0');
  assert.equal(wallet.gems, '0');
  assert.equal(requests[1].options.method, 'POST');
  assert.ok(requests[1].url.endsWith('/wallets?documentId=player1'));
  assert.deepEqual(JSON.parse(requests[1].options.body), { fields: zero });
});

test('a simultaneous creation is re-read without overwriting the stored value', async () => {
  const { auth, requests } = await browser([
    response(404), response(409), response(200, { coins: { integerValue: '12' }, gems: { integerValue: '3' } })
  ]);
  const wallet = await auth.request('balance', {});
  assert.equal(wallet.coins, '12');
  assert.equal(requests.length, 3);
  assert.equal(requests[0].url, requests[2].url);
  assert.equal(requests[2].options.method, undefined);
});

test('a denied read neither initializes a document nor signs the user out', async () => {
  const { auth, requests } = await browser([
    response(403), response(200, { coins: { integerValue: '5' }, gems: { integerValue: '1' } })
  ]);
  assert.equal((await auth.request('balance', {})).code, 'WALLET_UNAVAILABLE');
  assert.equal(requests.length, 1);
  assert.equal((await auth.request('balance', {})).coins, '5');
  auth.cancel();
  assert.equal((await auth.request('balance', {})).code, 'UNAUTHORIZED');
});

test('owned shop items are read as plain ids and default to none', async () => {
  const balances = { coins: { integerValue: '0' }, gems: { integerValue: '0' } };
  const { auth } = await browser([
    response(200, balances),
    response(200, { ...balances, items: { arrayValue: { values: [{ stringValue: 'Character_Circle' }] } } })
  ]);
  assert.equal((await auth.request('balance', {})).items.length, 0);
  assert.equal((await auth.request('balance', {})).items.join(), 'Character_Circle');
});
