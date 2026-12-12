import { test, before, after } from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import { initializeApp, deleteApp } from 'firebase-admin/app';
import { getAuth } from 'firebase-admin/auth';
import { getFirestore } from 'firebase-admin/firestore';
import { initializeTestEnvironment, assertFails } from '@firebase/rules-unit-testing';
import { doc, getDoc, setDoc } from 'firebase/firestore';
import { createService, credentials, equalSecret } from '../service.js';
import { validateNickname } from '../name-rules.js';

const password = 'Local test password 123!';
const vectors = [
  ['Player1',true], ['가',true], ['가',true], ['ㄱㅏ',true], ['A'.repeat(12),true],
  ['',false], ['A'.repeat(13),false], [' 이름',false], ['이름 ',false], ['이름\n',false],
  ['é',false], ['😊',false], ['ㅤ',false], ['시발',false], ['ㅅㅂ',false], ['씨발1',false],
  ['Sh1t',false], ['Class',true], ['Dickson',true], ['sex',false], ['sex123',false],
  ['유저sex',false], ['유저123',true], ['시발점',true], ['ㅆㅣㅂㅏㄹ',false]
];
test('nickname policy representative vectors and canonical keys', () => {
  for (const [input, expected] of vectors) assert.equal(Boolean(validateNickname(input)), expected, input);
  assert.equal(validateNickname('가').key, validateNickname('가').key);
  assert.equal(validateNickname('Player').key, validateNickname('pLaYeR').key);
});
test('credential lengths count codepoints and preserve raw password', () => {
  assert.equal(credentials({loginId:' AbCD ',password}).id,'abcd');
  assert.equal(credentials({loginId:'abcd',password:' '.repeat(15)}).password,' '.repeat(15));
  assert.doesNotThrow(() => credentials({loginId:'abcd',password:'😊'.repeat(128)}));
  assert.throws(() => credentials({loginId:'abcd',password:'😊'.repeat(129)}));
  assert.throws(() => credentials({loginId:'abcd',password:'x'.repeat(14)}));
  assert.throws(() => credentials({loginId:'한글',password}));
  assert.equal(equalSecret('x'.repeat(32),'x'.repeat(32)),true);
  assert.equal(equalSecret('x'.repeat(32),'y'.repeat(32)),false);
});

const emulator = Boolean(process.env.FIRESTORE_EMULATOR_HOST && process.env.FIREBASE_AUTH_EMULATOR_HOST);
test('Firebase Emulator: concurrency, recovery, profiles, nickname atomicity, tokens, rate limits and Rules', {skip:!emulator}, async t => {
  const projectId = 'demo-shape-ruckus-auth';
  const app = initializeApp({projectId}, 'test-'+Date.now());
  const db = getFirestore(app), auth = getAuth(app);
  const suffix = Date.now().toString(36);
  const id = prefix => prefix+suffix;
  const build = options => createService({db,auth,rateSecret:'emulator-only-rate-secret-32-characters'+suffix,...options});
  const service = build();
  const register = (loginId, ip = loginId) => service.register({loginId,password},ip);
  const rejectsCode = (work, code) => assert.rejects(work,e => e.code === code);
  try {
    await t.test('same ID / case variants activate exactly one UID',async () => {
      const results = await Promise.allSettled([register(id('Race')),register(id('race')),register(id('RACE'))]);
      assert.equal(results.filter(r=>r.status==='fulfilled').length,1);
      for(const r of results.filter(r=>r.status==='rejected')) assert.equal(r.reason.code,'ID_TAKEN');
      const account = (await db.doc('loginIds/'+id('race')).get()).data();
      assert.equal(account.state,'active');
      assert.equal((await auth.getUser(account.uid)).uid,account.uid);
    });
    await t.test('final write outage and lost Auth response recover same UID; wrong password cannot steal',async () => {
      const loginId = id('pending');
      const broken = build({beforeFinalize: async()=>{throw new Error('injected outage');}});
      await assert.rejects(broken.register({loginId,password},'outage'));
      const pending = (await db.doc('loginIds/'+loginId).get()).data();
      assert.equal(pending.state,'pending');
      await rejectsCode(service.register({loginId,password:'a different password'},'other'), 'ID_TAKEN');
      assert.equal((await register(loginId,'retry')).uid,pending.uid);
      await rejectsCode(register(loginId,'lost-success-response'), 'ID_TAKEN');
      assert.ok((await service.login({loginId,password},'login')).customToken);
      const secondId = id('lost');
      const lost = build({auth:{...auth,createUser:async v=>{await auth.createUser(v);throw new Error('lost response');}}});
      await assert.rejects(lost.register({loginId:secondId,password},'lost'));
      const before = (await db.doc('loginIds/'+secondId).get()).data();
      assert.ok((await service.login({loginId:secondId,password},'recover-login')).customToken);
      assert.equal((await db.doc('loginIds/'+secondId).get()).data().uid,before.uid);
    });
    let first, second;
    await t.test('new profiles, nickname race/case/NFC/idempotency and immutable ownership',async () => {
      first=await register(id('nicka'));second=await register(id('nickb'));
      assert.equal((await service.getProfile(first.uid)).nickname,null);
      const nick = 'N'+suffix;
      const results=await Promise.allSettled([service.nickname(first.uid,nick),service.nickname(second.uid,nick.toLowerCase())]);
      assert.equal(results.filter(r=>r.status==='fulfilled').length,1);
      assert.equal(results.find(r=>r.status==='rejected').reason.code,'NICKNAME_TAKEN');
      const winner=results[0].status==='fulfilled'?first:second;
      const original=await service.getProfile(winner.uid);
      assert.deepEqual(await service.nickname(winner.uid,nick.toUpperCase()),original);
      await rejectsCode(service.nickname(winner.uid,'Z'+suffix),'NICKNAME_ALREADY_SET');
      const a=await register(id('nfca')),b=await register(id('nfcb'));
      const race=await Promise.allSettled([service.nickname(a.uid,'가'+suffix),service.nickname(b.uid,'가'+suffix)]);
      assert.equal(race.filter(r=>r.status==='fulfilled').length,1);
    });
    await t.test('missing or damaged profiles fail closed',async()=>{
      const user=await register(id('damage'));
      await db.doc('profiles/'+user.uid).delete();
      await rejectsCode(service.getProfile(user.uid),'PROFILE_ERROR');
      await rejectsCode(service.login({loginId:id('damage'),password},'damaged'),'PROFILE_ERROR');
    });
    await t.test('unknown IDs / wrong passwords are identical, limits persist across instances and success resets ID',async()=>{
      const loginId=id('limit');await register(loginId);
      await rejectsCode(service.login({loginId:id('none'),password},'unknown'),'INVALID_CREDENTIALS');
      for(let i=0;i<4;i++)await rejectsCode(service.login({loginId,password:'wrong password 123'},'bad'+i),'INVALID_CREDENTIALS');
      await service.login({loginId,password},'good');
      for(let i=0;i<5;i++)await rejectsCode(build().login({loginId,password:'wrong password 123'},'bad-again'+i),'INVALID_CREDENTIALS');
      await rejectsCode(service.login({loginId,password},'limited'),'RATE_LIMITED');
      for(let i=0;i<30;i++)await rejectsCode(service.login({loginId:id('no'+i),password},'sameip'),'INVALID_CREDENTIALS');
      await rejectsCode(service.login({loginId,password},'sameip'),'RATE_LIMITED');
      for(let i=0;i<10;i++)await rejectsCode(service.register({loginId:'?',password},'signupip'),'INVALID_INPUT');
      await rejectsCode(service.register({loginId:id('blocked'),password},'signupip'),'RATE_LIMITED');
    });
    await t.test('ID token exchange, invalid/custom/wrong-project token rejection',async()=>{
      const user=await register(id('token'));
      await service.nickname(user.uid,'T'+suffix);
      const {customToken}=await service.login({loginId:id('token'),password},'tokenip');
      await rejectsCode(service.verify(customToken,true),'UNAUTHORIZED');
      await rejectsCode(service.verify('',true),'UNAUTHORIZED');
      const response=await fetch('http://'+process.env.FIREBASE_AUTH_EMULATOR_HOST+'/identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key=fake-api-key',{
        method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({token:customToken,returnSecureToken:true})});
      const result=await response.json();assert.ok(result.idToken);
      assert.equal((await service.verify(result.idToken,true)).uid,user.uid);
      const [header,payload,signature]=result.idToken.split('.');
      const tampered=JSON.parse(Buffer.from(payload,'base64url'));tampered.aud='other-project';
      await rejectsCode(service.verify([header,Buffer.from(JSON.stringify(tampered)).toString('base64url'),signature].join('.'),true),'UNAUTHORIZED');
      const expired={...JSON.parse(Buffer.from(payload,'base64url')),exp:1};
      await rejectsCode(service.verify([header,Buffer.from(JSON.stringify(expired)).toString('base64url'),signature].join('.'),true),'UNAUTHORIZED');
      await auth.updateUser(user.uid,{disabled:true});
      await rejectsCode(service.verify(result.idToken,true),'UNAUTHORIZED');
    });
    await t.test('Firestore Rules deny every client collection even with valid UID',async()=>{
      const env=await initializeTestEnvironment({projectId,firestore:{rules:await readFile(new URL('../../firestore.rules',import.meta.url),'utf8')}});
      try { for(const client of [env.unauthenticatedContext(),env.authenticatedContext(first.uid)]){
        for(const collection of ['loginIds','profiles','nicknameKeys','authRateLimits']){
          const ref=doc(client.firestore(),collection,'test');await assertFails(getDoc(ref));await assertFails(setDoc(ref,{uid:first.uid}));
        }
      }}finally{await env.cleanup();}
    });
  } finally { await deleteApp(app); }
});
