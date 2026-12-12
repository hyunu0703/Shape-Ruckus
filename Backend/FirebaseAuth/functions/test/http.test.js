import test from 'node:test';
import assert from 'node:assert/strict';
import { once } from 'node:events';

const emulator = Boolean(process.env.FIRESTORE_EMULATOR_HOST && process.env.FIREBASE_AUTH_EMULATOR_HOST);
test('HTTP contract with real Firebase emulators and Photon-format callback', {skip:!emulator}, async () => {
  process.env.FUNCTIONS_EMULATOR='true';
  process.env.AUTH_ALLOWED_ORIGINS='http://localhost:8000';
  process.env.AUTH_RATE_SECRET='emulator-only-http-rate-secret-32';
  process.env.PHOTON_AUTH_SECRET='emulator-only-photon-secret-32-characters';
  const {app}=await import('../index.js');
  const server=app.listen(0,'127.0.0.1');await once(server,'listening');
  const base='http://127.0.0.1:'+server.address().port;
  const password='emulator http test password',loginId='http'+Date.now().toString(36);
  const call=async(path,body,token,origin='http://localhost:8000')=>{
    const response=await fetch(base+path,{method:body===undefined?'GET':'POST',headers:{Origin:origin,'Content-Type':'application/json',...(token?{Authorization:'Bearer '+token}:{})},body:body===undefined?undefined:JSON.stringify(body)});
    return {status:response.status,data:await response.json(),headers:response.headers};
  };
  try {
    assert.equal((await call('/register',{loginId,password},null,'https://untrusted.invalid')).status,403);
    const created=await call('/register',{loginId,password});assert.equal(created.status,201);assert.ok(created.data.uid);
    assert.deepEqual((await call('/register',{loginId,password})).data,{code:'ID_TAKEN'});
    assert.deepEqual((await call('/login',{loginId,password:'wrong password 123'})).data,{code:'INVALID_CREDENTIALS'});
    assert.equal((await call('/me')).status,401);
    const logged=await call('/login',{loginId,password});assert.ok(logged.data.customToken);
    assert.equal((await call('/me',undefined,logged.data.customToken)).status,401);
    const exchanged=await fetch('http://'+process.env.FIREBASE_AUTH_EMULATOR_HOST+'/identitytoolkit.googleapis.com/v1/accounts:signInWithCustomToken?key=fake-api-key',{
      method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({token:logged.data.customToken,returnSecureToken:true})});
    const {idToken}=await exchanged.json();assert.ok(idToken);
    assert.deepEqual((await call('/me',undefined,idToken)).data,{uid:created.data.uid,nickname:null});
    const secret=encodeURIComponent(process.env.PHOTON_AUTH_SECRET);
    assert.equal((await call('/photon-auth?secret='+secret,{idToken})).data.ResultCode,2);
    const nick='Http'+Date.now().toString(36);
    assert.equal((await call('/nickname',{nickname:nick},idToken)).data.nickname,nick);
    assert.deepEqual((await call('/photon-auth?secret='+secret,{idToken})).data,{ResultCode:1,UserId:created.data.uid});
    assert.equal((await call('/photon-auth?secret=wrong',{idToken})).data.ResultCode,2);
    assert.equal((await call('/photon-auth?secret='+secret,{idToken:'invalid'})).data.ResultCode,2);
    assert.equal((await call('/register',{loginId,password:'x'.repeat(5000)})).status,413);
    const malformed=await fetch(base+'/login',{method:'POST',headers:{Origin:'http://localhost:8000','Content-Type':'application/json'},body:'{'});
    assert.deepEqual(await malformed.json(),{code:'INVALID_INPUT'});
  } finally { server.close();server.closeAllConnections(); }
});
