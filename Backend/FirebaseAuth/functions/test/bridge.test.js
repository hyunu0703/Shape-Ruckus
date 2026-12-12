import test from 'node:test';
import assert from 'node:assert/strict';
import { readFile } from 'node:fs/promises';
import vm from 'node:vm';

const source = await readFile(new URL('../../../../Assets/WebGLTemplates/ShapeRuckus/TemplateData/shape-ruckus-auth.js',import.meta.url),'utf8');
function browser({nickname=null,fetchOverride,signInOverride}={}) {
  const calls=[],auth={currentUser:null};
  const sdk={
    initializeAuth:()=>auth,inMemoryPersistence:'memory',connectAuthEmulator:()=>{},
    signInWithCustomToken:async (auth,token)=>{
      calls.push(['exchange',token]);
      if(signInOverride)await signInOverride();
      auth.currentUser={uid:'uid1',getIdToken:async force=>{calls.push(['ID',force]);return 'firebase-id-token';}};
    },
    signOut:async auth=>{calls.push(['signout']);auth.currentUser=null;}
  };
  const window={ShapeRuckusAuthConfig:{environment:'emulator',firebase:{projectId:'demo-shape-ruckus-auth'},
    apiBase:'http://127.0.0.1:5001/demo-shape-ruckus-auth/asia-northeast3/api',authEmulator:'http://127.0.0.1:9099'},
    __app:{initializeApp:()=>({})},__auth:sdk};
  const fetch=async(url,options)=>{
    calls.push([new URL(url).pathname.split('/').pop(),options]);
    if(fetchOverride)return fetchOverride(url,options);
    const data=url.endsWith('/login')?{customToken:'custom-token-only-for-exchange'}:url.endsWith('/register')?{uid:'uid1'}:{uid:'uid1',nickname};
    return {ok:true,json:async()=>data};
  };
  const code=source.replace("import('https://www.gstatic.com/firebasejs/12.0.0/firebase-app.js')",'Promise.resolve(window.__app)')
    .replace("import('https://www.gstatic.com/firebasejs/12.0.0/firebase-auth.js')",'Promise.resolve(window.__auth)');
  vm.runInNewContext(code,{window,location:{href:'http://localhost:8000/'},URL,AbortController,setTimeout,clearTimeout,fetch});
  return {api:window.ShapeRuckusAuth,window,calls,auth};
}
test('browser bridge exchanges custom token; protected API and Photon use ID tokens',async()=>{
  const {api,calls}=browser();
  const data={loginId:'abcd',password:'raw password 123'};
  const profile=await api.request('login',data);
  assert.equal(profile.nickname,null);assert.equal(profile.hasProfile,true);assert.equal(data.password,null);
  const me=calls.find(c=>c[0]==='me')[1];assert.equal(me.headers.Authorization,'Bearer firebase-id-token');
  const token=await api.request('token',{});assert.equal(token.idToken,'firebase-id-token');
  assert.ok(calls.some(c=>c[0]==='ID'&&c[1]===true));
  api.cancel();await new Promise(r=>setTimeout(r,0));
  assert.equal((await api.request('token',{})).code,'UNAUTHORIZED');
});
test('register never signs in; profile errors and API codes are preserved',async()=>{
  const {api,calls}=browser();assert.equal((await api.request('register',{loginId:'abcd',password:'password 123456'})).uid,'uid1');
  assert.ok(!calls.some(c=>c[0]==='exchange'));
  const broken=browser({fetchOverride:async url=>({ok:true,json:async()=>url.endsWith('/login')?{customToken:'custom'}:{uid:'uid1'}})});
  assert.equal((await broken.api.request('login',{password:'password 123456'})).code,'PROFILE_ERROR');
  assert.equal(broken.auth.currentUser,null);
  const duplicate=browser({fetchOverride:async()=>({ok:false,json:async()=>({code:'NICKNAME_TAKEN'})})});
  assert.equal((await duplicate.api.request('register',{})).code,'NICKNAME_TAKEN');
});
test('late SDK sign-in cannot survive logout or alter a new generation',async()=>{
  let release,entered;
  const entering=new Promise(r=>entered=r);
  const deferred=new Promise(r=>release=r);
  const {api,auth}=browser({signInOverride:async()=>{entered();await deferred;}});
  const old=api.request('login',{password:'password 123456'});await entering;
  assert.equal((await api.request('login',{})).code,'BUSY');
  api.cancel();release();assert.equal(await old,null);
  await new Promise(r=>setTimeout(r,0));assert.equal(auth.currentUser,null);
  const next=await api.request('login',{password:'password 123456'});assert.equal(next.uid,'uid1');
});
test('revoked SDK session is reported as unauthorized and cleared',async()=>{
  const {api,auth}=browser();await api.request('login',{password:'password 123456'});
  auth.currentUser.getIdToken=async()=>{throw {code:'auth/user-token-expired'};};
  assert.equal((await api.request('token',{})).code,'UNAUTHORIZED');
  assert.equal(auth.currentUser,null);
});
test('missing or mixed emulator configuration fails closed',async()=>{
  const {api,window}=browser();window.ShapeRuckusAuthConfig=null;
  assert.equal((await api.request('register',{})).code,'CONFIG_ERROR');
  window.ShapeRuckusAuthConfig={environment:'emulator',firebase:{projectId:'production'},apiBase:'http://127.0.0.1:5001',authEmulator:'http://127.0.0.1:9099'};
  assert.equal((await api.request('register',{})).code,'CONFIG_ERROR');
});

test('account DOM input masks password, preserves raw text and submits once even on blur',async()=>{
  const lib={},elements=new Map(),messages=[];
  const document={getElementById:id=>elements.get(id),body:{appendChild:input=>elements.set(input.id,input)},
    createElement:()=>({style:{},listeners:{},setAttribute(){},addEventListener(name,handler){this.listeners[name]=handler;},focus(){},
      remove(){elements.delete(this.id);this.listeners.blur?.();}})};
  const jslib=await readFile(new URL('../../../../Assets/Plugins/WebGL/ShapeRuckusAuth.jslib',import.meta.url),'utf8');
  vm.runInNewContext(jslib,{LibraryManager:{library:lib},mergeInto:Object.assign,UTF8ToString:x=>x,document,
    SendMessage:(...args)=>messages.push(args),window:{},Module:{canvas:{getBoundingClientRect:()=>({left:0,top:0,width:1280,height:720})}}});
  lib.SRAccountOpen('password','  Exact 대소문자 😊  ',1);
  const input=elements.get('password');assert.equal(input.type,'password');assert.equal(input.value,'  Exact 대소문자 😊  ');
  input.listeners.keydown({key:'Enter',isComposing:false,preventDefault(){}});
  assert.equal(messages.filter(m=>m[1]==='OnAccountSubmit').length,1);
  assert.equal(messages.filter(m=>m[1]==='OnAccountValue').at(-1)[2],'  Exact 대소문자 😊  ');
  assert.equal(input.value,'');assert.equal(elements.size,0);
  lib.SRAccountOpen('password','secret',1);lib.SRAccountClose('password');assert.equal(elements.size,0);
});
