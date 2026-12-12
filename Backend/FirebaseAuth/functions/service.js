import { createHmac, randomUUID, timingSafeEqual } from 'node:crypto';
import argon2 from 'argon2';
import { Timestamp } from 'firebase-admin/firestore';
import { validateNickname } from './name-rules.js';

const WINDOW_MS = 15 * 60 * 1000;
const HASH_OPTIONS = { type: argon2.argon2id, memoryCost: 19456, timeCost: 2, parallelism: 1 };
export class ApiError extends Error {
  constructor(status, code) { super(code); this.status = status; this.code = code; }
}
const fail = (status, code) => { throw new ApiError(status, code); };
export function credentials(body) {
  const id = typeof body?.loginId === 'string' ? body.loginId.trim().toLowerCase() : '';
  const password = body?.password;
  if (!/^[a-z0-9]{4,20}$/.test(id) || typeof password !== 'string' ||
      !password.isWellFormed() || [...password].length < 15 || [...password].length > 128) {
    fail(400, 'INVALID_INPUT');
  }
  return { id, password };
}
export function equalSecret(received, expected) {
  if (typeof received !== 'string' || typeof expected !== 'string' || expected.length < 32) return false;
  const left = Buffer.from(received), right = Buffer.from(expected);
  return left.length === right.length && timingSafeEqual(left, right);
}

// All durable state belongs to Firestore; dependencies allow isolated failure injection
export function createService({ db, auth, rateSecret, beforeFinalize = async () => {} }) {
  if (typeof rateSecret !== 'string' || rateSecret.length < 32) fail(503, 'CONFIG_ERROR');
  let dummyHash;
  const getDummyHash = () => dummyHash ??= argon2.hash(randomUUID(), HASH_OPTIONS);
  const loginRef = id => db.collection('loginIds').doc(id);
  const profileRef = uid => db.collection('profiles').doc(uid);
  const rateRef = key => db.collection('authRateLimits').doc(
    createHmac('sha256', rateSecret).update(key).digest('hex'));

  async function reserveRate(key, limit) {
    const ref = rateRef(key), now = Date.now();
    await db.runTransaction(async tx => {
      const data = (await tx.get(ref)).data();
      const current = data && data.expiresAt.toMillis() > now ? data : null;
      if (current?.count >= limit) fail(429, 'RATE_LIMITED');
      tx.set(ref, { count: (current?.count ?? 0) + 1,
        expiresAt: current?.expiresAt ?? Timestamp.fromMillis(now + WINDOW_MS) });
    });
  }

  // Reserve ID failure slots before expensive hashing, then remove only this successful attempt
  async function reserveLogin(id) {
    const ref = rateRef(`failure:${id}`), attempt = randomUUID(), now = Date.now();
    await db.runTransaction(async tx => {
      const data = (await tx.get(ref)).data();
      const attempts = data && data.expiresAt.toMillis() > now ? data.attempts : [];
      if (attempts.length >= 5) fail(429, 'RATE_LIMITED');
      tx.set(ref, { attempts: [...attempts, attempt],
        expiresAt: data && data.expiresAt.toMillis() > now ? data.expiresAt : Timestamp.fromMillis(now + WINDOW_MS) });
    });
    return async () => {
      await db.runTransaction(async tx => {
        const data = (await tx.get(ref)).data();
        // A verified login resets this ID only, including failures preceding its completion
        if (data?.attempts.includes(attempt)) tx.delete(ref);
      });
    };
  }

  async function finishPending(id, reservation) {
    const { uid, passwordHash } = reservation;
    try { await auth.createUser({ uid }); }
    catch (error) {
      if (error.code !== 'auth/uid-already-exists') throw error;
      const current = (await loginRef(id).get()).data();
      if (current?.uid !== uid || current.passwordHash !== passwordHash) fail(503, 'PROFILE_ERROR');
      const user = await auth.getUser(uid);
      if (user.disabled || user.email || user.providerData.length) fail(503, 'PROFILE_ERROR');
    }
    await beforeFinalize();
    return db.runTransaction(async tx => {
      const ref = loginRef(id), profile = profileRef(uid);
      const data = (await tx.get(ref)).data();
      const existingProfile = await tx.get(profile);
      if (data?.uid !== uid || data.passwordHash !== passwordHash) fail(503, 'PROFILE_ERROR');
      if (data.state === 'active') return false;
      if (data.state !== 'pending' || existingProfile.exists) fail(503, 'PROFILE_ERROR');
      const now = Timestamp.now();
      tx.create(profile, { uid, state: 'active', nickname: null, nicknameKey: null, createdAt: now, updatedAt: now });
      tx.update(ref, { state: 'active' });
      return true;
    });
  }

  async function register(body, ip) {
    await reserveRate(`register:${ip}`, 10);
    const { id, password } = credentials(body), ref = loginRef(id);
    let reservation = (await ref.get()).data();
    if (reservation) {
      if (reservation.state === 'active' || !await argon2.verify(reservation.passwordHash, password)) fail(409, 'ID_TAKEN');
    } else {
      const candidate = { uid: randomUUID(), passwordHash: await argon2.hash(password, HASH_OPTIONS),
        state: 'pending', createdAt: Timestamp.now() };
      reservation = await db.runTransaction(async tx => {
        const existing = await tx.get(ref);
        if (existing.exists) return existing.data();
        tx.create(ref, candidate);
        return candidate;
      });
      if (reservation.state === 'active' || !await argon2.verify(reservation.passwordHash, password)) fail(409, 'ID_TAKEN');
    }
    if (!await finishPending(id, reservation)) fail(409, 'ID_TAKEN');
    return { uid: reservation.uid };
  }

  async function login(body, ip) {
    await reserveRate(`login:${ip}`, 30);
    let input;
    try { input = credentials(body); }
    catch { await argon2.verify(await getDummyHash(), typeof body?.password === 'string' && body.password.length <= 512 ? body.password : ''); fail(401, 'INVALID_CREDENTIALS'); }
    const { id, password } = input;
    const reset = await reserveLogin(id);
    const data = (await loginRef(id).get()).data();
    if (!await argon2.verify(data?.passwordHash ?? await getDummyHash(), password) || !data) fail(401, 'INVALID_CREDENTIALS');
    if (data.state === 'pending') await finishPending(id, data);
    else if (data.state !== 'active') fail(503, 'PROFILE_ERROR');
    await getProfile(data.uid);
    const user = await auth.getUser(data.uid);
    if (user.disabled) fail(401, 'INVALID_CREDENTIALS');
    const customToken = await auth.createCustomToken(data.uid);
    await reset();
    return { customToken };
  }

  async function getProfile(uid) {
    const data = (await profileRef(uid).get()).data();
    if (!validProfile(data, uid)) fail(503, 'PROFILE_ERROR');
    if (data.nickname !== null) {
      const owner = (await db.collection('nicknameKeys').doc(data.nicknameKey).get()).data();
      if (owner?.uid !== uid) fail(503, 'PROFILE_ERROR');
    }
    return { uid, nickname: data.nickname };
  }

  function validProfile(data, uid) {
    return data?.uid === uid && data.state === 'active' &&
      ((data.nickname === null && data.nicknameKey === null) ||
       (typeof data.nickname === 'string' && validateNickname(data.nickname)?.key === data.nicknameKey));
  }

  async function nickname(uid, value) {
    const validated = validateNickname(value);
    if (!validated) fail(400, 'INVALID_INPUT');
    return db.runTransaction(async tx => {
      const profile = profileRef(uid), index = db.collection('nicknameKeys').doc(validated.key);
      const data = (await tx.get(profile)).data(), owner = (await tx.get(index)).data();
      if (!validProfile(data, uid)) fail(503, 'PROFILE_ERROR');
      if (data.nickname !== null) {
        if (data.nicknameKey !== validated.key) fail(409, 'NICKNAME_ALREADY_SET');
        if (owner?.uid !== uid) fail(503, 'PROFILE_ERROR');
        return { uid, nickname: data.nickname };
      }
      if (owner && owner.uid !== uid) fail(409, 'NICKNAME_TAKEN');
      tx.set(index, { uid });
      tx.update(profile, { nickname: validated.display, nicknameKey: validated.key, updatedAt: Timestamp.now() });
      return { uid, nickname: validated.display };
    });
  }

  async function verify(idToken, requireNickname = false) {
    let decoded;
    try { decoded = await auth.verifyIdToken(idToken, true); }
    catch { fail(401, 'UNAUTHORIZED'); }
    const profile = await getProfile(decoded.uid);
    if (requireNickname && profile.nickname === null) fail(401, 'UNAUTHORIZED');
    return profile;
  }
  return { register, login, getProfile, nickname, verify };
}
