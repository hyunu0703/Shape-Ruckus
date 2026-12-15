import express from 'express';
import { initializeApp } from 'firebase-admin/app';
import { getAuth } from 'firebase-admin/auth';
import { getFirestore } from 'firebase-admin/firestore';
import { onRequest } from 'firebase-functions/v2/https';
import { defineSecret, defineString } from 'firebase-functions/params';
import { createService, equalSecret } from './service.js';
import { prototypeShopCloudHandler, prototypeShopHandler } from './prototype-shop.js';

initializeApp();
const photonSecret = defineSecret('PHOTON_AUTH_SECRET');
const rateSecret = defineSecret('AUTH_RATE_SECRET');
const origins = defineString('AUTH_ALLOWED_ORIGINS', { default: '' });
let service;
export const app = express();
app.disable('x-powered-by');
// Direct Functions v2 endpoint: trust only the nearest Google-managed hop, never leftmost client headers
app.set('trust proxy', process.env.FUNCTIONS_EMULATOR === 'true' ? false : 1);
app.use((req, res, next) => {
  res.set('Cache-Control', 'no-store');
  const photon = req.path === '/photon-auth';
  const origin = req.get('origin');
  if (!photon) {
    if (!origins.value().split(',').map(v => v.trim()).filter(Boolean).includes(origin)) return res.status(403).json({ code: 'ORIGIN_DENIED' });
    res.set('Access-Control-Allow-Origin', origin).vary('Origin');
    res.set('Access-Control-Allow-Headers', 'Authorization, Content-Type');
    res.set('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
    if (req.method === 'OPTIONS') return res.sendStatus(204);
  }
  if (process.env.FUNCTIONS_EMULATOR !== 'true' && !req.secure) return res.status(400).json({ code: 'HTTPS_REQUIRED' });
  if (req.rawBody?.length > 4096 || Number(req.get('content-length')) > 4096) return res.status(413).json({ code: 'INVALID_INPUT' });
  service ??= createService({ db: getFirestore(), auth: getAuth(), rateSecret: rateSecret.value() });
  next();
});
app.use(express.json({ limit: '4kb', strict: true }));
const route = handler => async (req, res, next) => { try { await handler(req, res); } catch (error) { next(error); } };
const bearer = req => /^Bearer ([^\s]+)$/.exec(req.get('authorization') ?? '')?.[1] ?? '';
app.post('/register', route(async (req, res) => res.status(201).json(await service.register(req.body, req.ip))));
app.post('/login', route(async (req, res) => res.json(await service.login(req.body, req.ip))));
app.get('/me', route(async (req, res) => res.json(await service.verify(bearer(req)))));
app.post('/nickname', route(async (req, res) => {
  const { uid } = await service.verify(bearer(req));
  res.json(await service.nickname(uid, req.body?.nickname));
}));
app.post('/photon-auth', async (req, res) => {
  try {
    // Dashboard server-only query parameter, never supplied by the Unity client
    if (!equalSecret(req.query.secret, photonSecret.value())) throw new Error('DENIED');
    const { uid } = await service.verify(req.body?.idToken, true);
    res.json({ ResultCode: 1, UserId: uid });
  } catch {
    res.json({ ResultCode: 2, Message: 'Authentication rejected' });
  }
});
app.use((req, res) => res.status(404).json({ code: 'NOT_FOUND' }));
// Never serialize SDK exceptions, request bodies, hashes or credentials
app.use((error, req, res, next) => {
  if (req.path === '/photon-auth') return res.json({ ResultCode: 2, Message: 'Authentication rejected' });
  const status = error.status === 413 ? 413 : error.type === 'entity.parse.failed' ? 400 : error.status ?? 503;
  res.status(status).json({ code: error.code && /^[A-Z_]+$/.test(error.code) ? error.code : status < 500 ? 'INVALID_INPUT' : 'SERVICE_UNAVAILABLE' });
});
export const api = onRequest({ region: 'asia-northeast3', secrets: [photonSecret, rateSecret],
  timeoutSeconds: 30, memory: '512MiB', concurrency: 16, maxInstances: 10 }, app);

export const prototypeShop = onRequest({ region: 'asia-northeast3' }, prototypeShopHandler);
export const prototypeShopCloud = onRequest({ region: 'asia-northeast3' }, prototypeShopCloudHandler);
