import express from 'express';
import { createService, equalSecret } from './service.js';

export function createAuthApp({ db, auth, getAllowedOrigins, getRateSecret, getPhotonSecret, requireHttps }) {
  let service;
  const app = express();
  app.disable('x-powered-by');
  // Trust the nearest managed ingress hop when using a hosted endpoint.
  app.set('trust proxy', requireHttps ? 1 : false);
  app.use((req, res, next) => {
    res.set('Cache-Control', 'no-store');
    const photon = req.path === '/photon-auth';
    const origin = req.get('origin');
    if (!photon) {
      if (!getAllowedOrigins().includes(origin)) return res.status(403).json({ code: 'ORIGIN_DENIED' });
      res.set('Access-Control-Allow-Origin', origin).vary('Origin');
      res.set('Access-Control-Allow-Headers', 'Authorization, Content-Type');
      res.set('Access-Control-Allow-Methods', 'GET, POST, OPTIONS');
      if (req.method === 'OPTIONS') return res.sendStatus(204);
    }
    if (requireHttps && !req.secure) return res.status(400).json({ code: 'HTTPS_REQUIRED' });
    if (req.rawBody?.length > 4096 || Number(req.get('content-length')) > 4096) return res.status(413).json({ code: 'INVALID_INPUT' });
    service ??= createService({ db, auth, rateSecret: getRateSecret() });
    next();
  });
  app.get('/ready', (_req, res) => res.json({ ready: true }));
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
      if (!equalSecret(req.query.secret, getPhotonSecret())) throw new Error('DENIED');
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
  return app;
}
