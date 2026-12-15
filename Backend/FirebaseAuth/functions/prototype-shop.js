import { getAuth } from 'firebase-admin/auth';
import { FieldValue, getFirestore } from 'firebase-admin/firestore';
import { getApp } from 'firebase-admin/app';
import { shopItems } from './shop-items.js';

const DemoProject = 'demo-shape-ruckus-auth';
const LocalWebOrigin = 'http://127.0.0.1:8000';
const CloudProject = 'shaperuckus';
const CloudWebOrigin = 'https://shape-ruckus.hyunu0703.workers.dev';
const offers = new Map([
  ['mock-ad', { currency: 'coins', amount: 5000 }],
  ['dummy-purchase', { currency: 'gems', amount: 1000 }]
]);

export async function prototypeShopHandler(request, response) {
  if (process.env.FUNCTIONS_EMULATOR !== 'true' ||
      process.env.GCLOUD_PROJECT !== DemoProject ||
      process.env.FIREBASE_AUTH_EMULATOR_HOST !== '127.0.0.1:9099' ||
      process.env.FIRESTORE_EMULATOR_HOST !== '127.0.0.1:8080') {
    return response.sendStatus(404);
  }

  return grantPrototypeReward(request, response, LocalWebOrigin, true);
}

export async function prototypeShopCloudHandler(request, response) {
  if (process.env.FUNCTIONS_EMULATOR === 'true' || process.env.FIREBASE_AUTH_EMULATOR_HOST ||
      process.env.FIRESTORE_EMULATOR_HOST ||
      (getApp().options.projectId ?? process.env.GCLOUD_PROJECT) !== CloudProject) {
    return response.sendStatus(404);
  }

  return grantPrototypeReward(request, response, CloudWebOrigin, process.env.PROTOTYPE_SHOP_ENABLED === 'true');
}

async function grantPrototypeReward(request, response, allowedOrigin, enabled) {
  response.set('Cache-Control', 'no-store');
  const origin = request.get('Origin');
  response.vary('Origin');
  if (origin) {
    if (origin !== allowedOrigin) return response.sendStatus(403);
    response.set('Access-Control-Allow-Origin', allowedOrigin);
    response.set('Access-Control-Allow-Methods', 'POST, OPTIONS');
    response.set('Access-Control-Allow-Headers', 'Authorization, Content-Type');
    if (request.method === 'OPTIONS') return response.sendStatus(204);
  }

  if (request.method !== 'POST') return response.sendStatus(405);
  if (!enabled) return response.status(403).json({ code: 'SHOP_DISABLED' });
  const { offer, requestId } = request.body ?? {};
  if ((!offers.has(offer) && !shopItems.has(offer)) || typeof requestId !== 'string' || !/^[a-f0-9]{32}$/.test(requestId)) {
    return response.status(400).json({ code: 'INVALID_INPUT' });
  }

  const token = /^Bearer ([^\s]+)$/.exec(request.get('Authorization') ?? '')?.[1];
  let uid;
  try {
    if (!token) return response.sendStatus(401);
    ({ uid } = await getAuth().verifyIdToken(token, true));
  } catch {
    return response.sendStatus(401);
  }

  const db = getFirestore();
  const wallet = db.collection('wallets').doc(uid);
  if (shopItems.has(offer)) return purchaseItem(response, db, wallet, uid, offer);

  const receipt = wallet.collection('prototypeGrants').doc(requestId);
  const { currency, amount } = offers.get(offer);

  try {
    const matches = await db.runTransaction(async transaction => {
      const priorGrant = await transaction.get(receipt);
      if (priorGrant.exists) return priorGrant.get('offer') === offer;

      const balance = await transaction.get(wallet);
      const update = balance.exists ? {} : { coins: 0, gems: 0 };
      update[currency] = FieldValue.increment(amount);
      transaction.set(wallet, update, { merge: true });
      transaction.create(receipt, { offer, currency, amount, createdAt: FieldValue.serverTimestamp() });
      return true;
    });
    if (!matches) return response.status(409).json({ code: 'REQUEST_CONFLICT' });
    return response.json({ uid });
  } catch (error) {
    console.error('Prototype wallet transaction failed', error.code);
    return response.status(503).json({ code: 'WALLET_UNAVAILABLE' });
  }
}

async function purchaseItem(response, db, wallet, uid, itemId) {
  const { currency, price } = shopItems.get(itemId);

  try {
    const purchased = await db.runTransaction(async transaction => {
      const balance = await transaction.get(wallet);
      // Ownership itself is the receipt, so a retried purchase is never charged twice.
      if (balance.get('items')?.includes(itemId)) return true;
      if (!((balance.get(currency) ?? 0) >= price)) return false;

      transaction.update(wallet, { [currency]: FieldValue.increment(-price), items: FieldValue.arrayUnion(itemId) });
      return true;
    });
    return purchased ? response.json({ uid }) : response.status(402).json({ code: 'INSUFFICIENT_FUNDS' });
  } catch (error) {
    console.error('Prototype purchase transaction failed', error.code);
    return response.status(503).json({ code: 'WALLET_UNAVAILABLE' });
  }
}
