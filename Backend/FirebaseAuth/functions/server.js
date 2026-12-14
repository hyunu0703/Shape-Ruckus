import { cert, initializeApp } from 'firebase-admin/app';
import { getAuth } from 'firebase-admin/auth';
import { getFirestore } from 'firebase-admin/firestore';
import { createAuthApp } from './app.js';

const {
  AUTH_ALLOWED_ORIGINS,
  AUTH_RATE_SECRET,
  FIREBASE_PROJECT_ID,
  GOOGLE_APPLICATION_CREDENTIALS,
  PHOTON_AUTH_SECRET,
  PORT
} = process.env;

const port = Number(PORT);
const allowedOrigins = (AUTH_ALLOWED_ORIGINS ?? '').split(',').map(value => value.trim()).filter(Boolean);

if (!allowedOrigins.length || allowedOrigins.some(value => {
  const url = URL.parse(value);
  return url?.protocol !== 'https:' || url.origin !== value;
})) {
  throw new Error('AUTH_ALLOWED_ORIGINS must contain HTTPS origins');
}

if (!(AUTH_RATE_SECRET?.length >= 32) || !(PHOTON_AUTH_SECRET?.length >= 32) ||
    AUTH_RATE_SECRET === PHOTON_AUTH_SECRET) {
  throw new Error('Authentication secrets must be distinct and at least 32 characters long');
}

if (!FIREBASE_PROJECT_ID || !GOOGLE_APPLICATION_CREDENTIALS) {
  throw new Error('Set FIREBASE_PROJECT_ID and the path to the Firebase service account secret file');
}

if (!Number.isInteger(port) || port < 1 || port > 65535) {
  throw new Error('PORT must be a valid port number');
}

let credential;
try {
  credential = cert(GOOGLE_APPLICATION_CREDENTIALS);
} catch {
  throw new Error('Unable to load the Firebase service account secret file');
}

if (credential.projectId !== FIREBASE_PROJECT_ID) {
  throw new Error('The service account project must match FIREBASE_PROJECT_ID');
}

const firebase = initializeApp({ credential, projectId: FIREBASE_PROJECT_ID });
const app = createAuthApp({
  db: getFirestore(firebase),
  auth: getAuth(firebase),
  getAllowedOrigins: () => allowedOrigins,
  getRateSecret: () => AUTH_RATE_SECRET,
  getPhotonSecret: () => PHOTON_AUTH_SECRET,
  requireHttps: true
});

app.listen(port, '0.0.0.0', () => console.info('Shape Ruckus authentication server is listening'));
