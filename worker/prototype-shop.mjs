import { shopItems } from '../Backend/FirebaseAuth/functions/shop-items.js';

const projectId = 'shaperuckus';
const database = 'projects/' + projectId + '/databases/(default)';
const firestoreUrl = 'https://firestore.googleapis.com/v1/';
const oauthUrl = 'https://oauth2.googleapis.com/token';
const offers = new Map([
  ['mock-ad', { currency: 'coins', amount: 5000 }],
  ['dummy-purchase', { currency: 'gems', amount: 1000 }]
]);
const writeConflicts = new Set(['ABORTED', 'ALREADY_EXISTS', 'FAILED_PRECONDITION', 'NOT_FOUND']);
let cachedAccess;

export async function grantPrototypeReward(request, env) {
  if (request.method !== 'POST') return reply({ code: 'METHOD_NOT_ALLOWED' }, 405);
  if (env.PROTOTYPE_SHOP_ENABLED !== 'true') return reply({ code: 'SHOP_DISABLED' }, 403);

  const origin = request.headers.get('Origin');
  if (origin !== null && origin !== new URL(request.url).origin) {
    return reply({ code: 'ORIGIN_DENIED' }, 403);
  }

  const token = /^Bearer ([\w-]+\.[\w-]+\.[\w-]+)$/.exec(request.headers.get('Authorization') ?? '')?.[1];
  const claims = token?.length <= 8192 ? readIdTokenClaims(token) : null;
  if (!claims) return reply({ code: 'UNAUTHORIZED' }, 401);

  const body = await readRequest(request);
  const offer = offers.get(body?.offer);
  const item = shopItems.get(body?.offer);
  const requestId = body?.requestId;
  if ((!offer && !item) || typeof requestId !== 'string' || !/^[a-f0-9]{32}$/.test(requestId)) {
    return reply({ code: 'INVALID_INPUT' }, 400);
  }

  const signal = AbortSignal.timeout(15000);
  try {
    // Google validates the token before any claim is used to locate a wallet.
    const uid = await verifyPlayer(token, claims, env.FIREBASE_WEB_API_KEY, signal);
    if (!uid) return reply({ code: 'UNAUTHORIZED' }, 401);

    const accessToken = await serviceAccessToken(env.FIREBASE_SERVICE_ACCOUNT, signal);
    const result = item
      ? await commitPurchase(uid, body.offer, item, accessToken, signal)
      : await commitReward(uid, body.offer, requestId, offer, accessToken, signal);
    if (result === 'insufficient') return reply({ code: 'INSUFFICIENT_FUNDS' }, 402);
    return result === 'conflict' ? reply({ code: 'REQUEST_CONFLICT' }, 409) : reply({ uid });
  } catch (error) {
    console.error('Prototype shop request failed', error.message);
    return reply({ code: 'WALLET_UNAVAILABLE' }, 503);
  }
}

function reply(body, status = 200) {
  return Response.json(body, { status, headers: { 'Cache-Control': 'no-store' } });
}

async function readRequest(request) {
  if (!request.body) return null;
  const reader = request.body.getReader();
  const decoder = new TextDecoder('utf-8', { fatal: true });
  let size = 0;
  let json = '';
  try {
    for (;;) {
      const { value, done } = await reader.read();
      if (done) return JSON.parse(json + decoder.decode());
      size += value.byteLength;
      if (size > 1024) {
        await reader.cancel();
        return null;
      }
      json += decoder.decode(value, { stream: true });
    }
  } catch {
    return null;
  } finally {
    reader.releaseLock();
  }
}

function readIdTokenClaims(token) {
  try {
    const payload = token.split('.')[1].replace(/-/g, '+').replace(/_/g, '/');
    const claims = JSON.parse(new TextDecoder().decode(Uint8Array.from(atob(payload), char => char.charCodeAt(0))));
    if (claims.aud === projectId && claims.iss === 'https://securetoken.google.com/' + projectId &&
        typeof claims.sub === 'string' && claims.sub.length > 0 && claims.sub.length <= 128 &&
        !claims.sub.includes('/') && claims.sub !== '.' && claims.sub !== '..' &&
        Number.isSafeInteger(claims.auth_time)) {
      return claims;
    }
  } catch {
    return null;
  }
  return null;
}

async function verifyPlayer(token, claims, apiKey, signal) {
  if (!apiKey) throw new Error('Firebase web API key is missing');
  const response = await fetch('https://identitytoolkit.googleapis.com/v1/accounts:lookup?key=' + encodeURIComponent(apiKey), {
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify({ idToken: token }),
    signal
  });
  if (response.status === 400 || response.status === 401) return null;
  if (!response.ok) throw new Error('Firebase account lookup failed');
  const { users } = await response.json();
  const user = users?.[0];
  return user?.localId === claims.sub && !user.disabled &&
    Number(user.validSince ?? 0) <= claims.auth_time ? user.localId : null;
}

async function serviceAccessToken(secret, signal) {
  if (!secret) throw new Error('Firebase service account is missing');
  if (cachedAccess?.secret === secret && cachedAccess.expiresAt > Date.now() + 60000) {
    return cachedAccess.token;
  }

  let account;
  try {
    account = JSON.parse(secret);
  } catch {
    throw new Error('Firebase service account JSON is invalid');
  }
  if (account.type !== 'service_account' || account.project_id !== projectId ||
      typeof account.client_email !== 'string' || typeof account.private_key !== 'string') {
    throw new Error('Firebase service account is invalid');
  }

  const keyBytes = atob(account.private_key.replace(/-----BEGIN PRIVATE KEY-----|-----END PRIVATE KEY-----|\s/g, ''));
  const key = await crypto.subtle.importKey('pkcs8', Uint8Array.from(keyBytes, char => char.charCodeAt(0)),
    { name: 'RSASSA-PKCS1-v1_5', hash: 'SHA-256' }, false, ['sign']);
  const encoder = new TextEncoder();
  const issuedAt = Math.floor(Date.now() / 1000);
  const header = { alg: 'RS256', typ: 'JWT', kid: account.private_key_id };
  const claims = {
    iss: account.client_email,
    scope: 'https://www.googleapis.com/auth/datastore',
    aud: oauthUrl,
    iat: issuedAt,
    exp: issuedAt + 3600
  };
  const unsigned = [header, claims].map(value => base64url(encoder.encode(JSON.stringify(value)))).join('.');
  const signature = await crypto.subtle.sign('RSASSA-PKCS1-v1_5', key, encoder.encode(unsigned));
  const response = await fetch(oauthUrl, {
    method: 'POST',
    body: new URLSearchParams({
      grant_type: 'urn:ietf:params:oauth:grant-type:jwt-bearer',
      assertion: unsigned + '.' + base64url(new Uint8Array(signature))
    }),
    signal
  });
  if (!response.ok) throw new Error('Google OAuth token exchange failed');
  const result = await response.json();
  if (!result.access_token || !Number.isFinite(result.expires_in)) throw new Error('Google OAuth response is invalid');
  cachedAccess = { secret, token: result.access_token, expiresAt: Date.now() + result.expires_in * 1000 };
  return cachedAccess.token;
}

function base64url(bytes) {
  return btoa(String.fromCharCode(...bytes)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '');
}

async function commitPurchase(uid, itemId, { currency, price }, accessToken, signal) {
  const headers = { Authorization: 'Bearer ' + accessToken, 'Content-Type': 'application/json' };
  const walletUrl = firestoreUrl + database + '/documents/wallets/' + encodeURIComponent(uid);

  for (let attempt = 0; attempt < 3; attempt += 1) {
    const current = await fetch(walletUrl, { headers, signal });
    if (current.status === 404) return 'insufficient';
    if (!current.ok) throw new Error('Firestore wallet lookup failed');

    const { fields, updateTime } = await current.json();
    const owned = fields?.items?.arrayValue?.values ?? [];
    // Ownership itself is the receipt, so a retried purchase is never charged twice.
    if (owned.some(value => value.stringValue === itemId)) return 'granted';

    const balance = BigInt(fields?.[currency]?.integerValue ?? 0);
    if (balance < BigInt(price)) return 'insufficient';

    // The updateTime precondition rejects the write if the wallet changed after it was read.
    const response = await fetch(firestoreUrl + database + '/documents:commit', {
      method: 'POST', headers, signal, body: JSON.stringify({ writes: [{
        update: { name: database + '/documents/wallets/' + uid, fields: {
          [currency]: { integerValue: String(balance - BigInt(price)) },
          items: { arrayValue: { values: [...owned, { stringValue: itemId }] } }
        } },
        updateMask: { fieldPaths: [currency, 'items'] },
        currentDocument: { updateTime }
      }] })
    });
    if (response.ok) return 'granted';

    const { error } = await response.json();
    if (!writeConflicts.has(error?.status)) throw new Error('Firestore purchase commit failed');
  }

  throw new Error('Firestore purchase write conflicted');
}

async function commitReward(uid, offerId, requestId, { currency, amount }, accessToken, signal) {
  const wallet = database + '/documents/wallets/' + uid;
  const receipt = wallet + '/prototypeGrants/' + requestId;
  const receiptWrite = {
    update: { name: receipt, fields: {
      offer: { stringValue: offerId },
      currency: { stringValue: currency },
      amount: { integerValue: String(amount) }
    } },
    currentDocument: { exists: false },
    updateTransforms: [{ fieldPath: 'createdAt', setToServerValue: 'REQUEST_TIME' }]
  };
  const headers = { Authorization: 'Bearer ' + accessToken, 'Content-Type': 'application/json' };
  const walletUrl = firestoreUrl + database + '/documents/wallets/' + encodeURIComponent(uid);
  let walletExists = true;

  for (let attempt = 0; attempt < 3; attempt += 1) {
    const walletWrite = walletExists ? {
      transform: { document: wallet, fieldTransforms: [{ fieldPath: currency, increment: { integerValue: String(amount) } }] },
      currentDocument: { exists: true }
    } : {
      update: { name: wallet, fields: {
        coins: { integerValue: '0' },
        gems: { integerValue: '0' },
        [currency]: { integerValue: String(amount) }
      } },
      currentDocument: { exists: false }
    };
    const response = await fetch(firestoreUrl + database + '/documents:commit', {
      method: 'POST', headers, signal, body: JSON.stringify({ writes: [receiptWrite, walletWrite] })
    });
    if (response.ok) return 'granted';

    const { error } = await response.json();
    if (!writeConflicts.has(error?.status)) throw new Error('Firestore wallet commit failed');

    // A duplicate receipt aborts the entire commit, including the wallet increment.
    const previous = await fetch(walletUrl + '/prototypeGrants/' + requestId, { headers, signal });
    if (previous.ok) {
      const { fields } = await previous.json();
      return fields?.offer?.stringValue === offerId ? 'granted' : 'conflict';
    }
    if (previous.status !== 404) throw new Error('Firestore receipt lookup failed');

    const currentWallet = await fetch(walletUrl, { headers, signal });
    if (!currentWallet.ok && currentWallet.status !== 404) throw new Error('Firestore wallet lookup failed');
    walletExists = currentWallet.ok;
  }

  throw new Error('Firestore wallet write conflicted');
}
