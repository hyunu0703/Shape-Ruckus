import { initializeApp } from 'firebase-admin/app';
import { getAuth } from 'firebase-admin/auth';
import { getFirestore } from 'firebase-admin/firestore';
import { onRequest } from 'firebase-functions/v2/https';
import { defineSecret, defineString } from 'firebase-functions/params';
import { createAuthApp } from './app.js';

initializeApp();
const photonSecret = defineSecret('PHOTON_AUTH_SECRET');
const rateSecret = defineSecret('AUTH_RATE_SECRET');
const origins = defineString('AUTH_ALLOWED_ORIGINS', { default: '' });

export const app = createAuthApp({
  db: getFirestore(),
  auth: getAuth(),
  getAllowedOrigins: () => origins.value().split(',').map(value => value.trim()).filter(Boolean),
  getRateSecret: () => rateSecret.value(),
  getPhotonSecret: () => photonSecret.value(),
  requireHttps: process.env.FUNCTIONS_EMULATOR !== 'true'
});

export const api = onRequest({ region: 'asia-northeast3', secrets: [photonSecret, rateSecret],
  timeoutSeconds: 30, memory: '512MiB', concurrency: 16, maxInstances: 10 }, app);
