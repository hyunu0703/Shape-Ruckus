/* Public environment config only. Set separately in each build; never add server secrets. */
window.ShapeRuckusAuthConfig = window.ShapeRuckusAuthConfig || null;
(() => {
    let epoch = 0, active = null, sdkPromise, authChain = Promise.resolve();
    const config = () => {
        const c = window.ShapeRuckusAuthConfig;
        if (!c?.firebase?.projectId || !c.apiBase || !c.environment) throw {code:'CONFIG_ERROR'};
        const base = new URL(c.apiBase, location.href);
        const local = ['localhost','127.0.0.1'].includes(base.hostname);
        if (base.protocol !== 'https:' && !(local && c.environment === 'emulator')) throw {code:'CONFIG_ERROR'};
        if (c.environment === 'emulator' && (!local || !c.firebase.projectId.startsWith('demo-') ||
            !/^http:\/\/(127\.0\.0\.1|localhost):9099$/.test(c.authEmulator))) throw {code:'CONFIG_ERROR'};
        if (c.environment !== 'emulator' && c.authEmulator) throw {code:'CONFIG_ERROR'};
        return c;
    };
    const sdk = () => sdkPromise ||= (async () => {
        const c = config();
        const appSdk = await import('https://www.gstatic.com/firebasejs/12.0.0/firebase-app.js');
        const authSdk = await import('https://www.gstatic.com/firebasejs/12.0.0/firebase-auth.js');
        const auth = authSdk.initializeAuth(appSdk.initializeApp(c.firebase, 'shape-ruckus-start'),
            {persistence:authSdk.inMemoryPersistence});
        if (c.environment === 'emulator') authSdk.connectAuthEmulator(auth, c.authEmulator, {disableWarnings:true});
        return {auth, ...authSdk};
    })().catch(error => { sdkPromise = null; throw error; });
    const serializeAuth = work => {
        const task = authChain.then(work);
        authChain = task.catch(() => {});
        return task;
    };
    const check = version => { if (version !== epoch) throw {code:'CANCELLED'}; };
    async function waitForServer(c, signal) {
        const url = c.apiBase.replace(/\/$/,'') + '/ready';
        while (!signal.aborted) {
            try {
                const response = await fetch(url, {cache:'no-store', credentials:'omit', signal});
                if (response.ok && (await response.json())?.ready === true) return;
            } catch {
                // A sleeping service can refuse the request or return an HTML loading page.
            }
            if (!signal.aborted) await new Promise(resolve => setTimeout(resolve, 2500));
        }
        throw {code:'NETWORK_ERROR'};
    }
    async function api(path, body, token, signal) {
        const c = config();
        const response = await fetch(c.apiBase.replace(/\/$/,'') + path, {
            method:body === undefined ? 'GET' : 'POST', cache:'no-store', credentials:'omit', signal,
            headers:{'Content-Type':'application/json', ...(token ? {Authorization:'Bearer '+token} : {})},
            body:body === undefined ? undefined : JSON.stringify(body)
        });
        const data = await response.json();
        if (!response.ok) throw {code:typeof data.code === 'string' ? data.code : 'NETWORK_ERROR'};
        return data;
    }
    function profile(data) {
        if (typeof data.uid !== 'string' || !data.uid ||
            !(data.nickname === null || typeof data.nickname === 'string' && data.nickname.length > 0)) throw {code:'PROFILE_ERROR'};
        return {uid:data.uid,nickname:data.nickname,hasProfile:true};
    }
    window.ShapeRuckusAuth = {
        cancel() {
            epoch++;
            active?.abort();
            active = null;
            if (sdkPromise) serializeAuth(async () => { const s = await sdk(); await s.signOut(s.auth); });
        },
        async request(action, data) {
            if (active) return {code:'BUSY'};
            const controller = new AbortController(), version = epoch;
            active = controller;
            const valid = () => { check(version); if (controller.signal.aborted) throw {code:"NETWORK_ERROR"}; };
            const timer = setTimeout(() => controller.abort(), action === 'ready' ? 90000 : 30000);
            try {
                const c = config();
                if (action === 'ready') {
                    await waitForServer(c, controller.signal);
                    valid();
                    return {};
                }
                if (action === 'register') {
                    const result = await api('/register', data, null, controller.signal);
                    valid();
                    if (typeof result.uid !== 'string' || !result.uid) throw {code:'PROFILE_ERROR'};
                    return {uid:result.uid};
                }
                const s = await sdk();
                valid();
                if (action === 'login') {
                    let result = await api('/login', data, null, controller.signal);
                    data.password = null;
                    await serializeAuth(async () => {
                        valid();
                        await s.signInWithCustomToken(s.auth, result.customToken);
                        result.customToken = null;
                        if (version !== epoch || controller.signal.aborted) {
                            await s.signOut(s.auth); throw {code:'CANCELLED'};
                        }
                    });
                }
                valid();
                const user = s.auth.currentUser;
                if (!user) throw {code:'UNAUTHORIZED'};
                const token = await user.getIdToken(action === 'token');
                valid();
                if (action === 'token') return {uid:user.uid,idToken:token};
                const result = await api(action === 'nickname' ? '/nickname' : '/me',
                    action === 'nickname' ? {nickname:data.nickname} : undefined, token, controller.signal);
                valid();
                const resultProfile = profile(result);
                if (user.uid !== resultProfile.uid) throw {code:'UNAUTHORIZED'};
                return resultProfile;
            } catch (error) {
                if (version !== epoch) return null;
                const expired = ['auth/user-disabled','auth/user-token-expired','auth/invalid-user-token',
                    'auth/user-not-found','auth/id-token-revoked'].includes(error?.code);
                const code = expired ? 'UNAUTHORIZED' : error?.code;
                if ((action === 'login' || code === 'UNAUTHORIZED') && sdkPromise) {
                    await serializeAuth(async () => { const s = await sdk(); await s.signOut(s.auth); }).catch(() => {});
                }
                return {code:typeof code === 'string' && /^[A-Z_]+$/.test(code) ? code : 'NETWORK_ERROR'};
            } finally {
                data.password = null;
                clearTimeout(timer);
                if (active === controller) active = null;
            }
        }
    };
})();
