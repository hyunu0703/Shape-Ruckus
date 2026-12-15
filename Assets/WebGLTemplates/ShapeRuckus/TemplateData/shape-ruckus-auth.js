/* Public Firebase Web configuration is loaded separately for each build. */
window.ShapeRuckusAuthConfig = window.ShapeRuckusAuthConfig || null;
(() => {
    const usesFirebaseEmulator = window.location?.origin === 'http://127.0.0.1:8000' &&
        new URLSearchParams(window.location.search).get('prototypeShop') === '1';
    const emulatorProject = 'demo-shape-ruckus-auth';
    const localAuth = 'http://127.0.0.1:9099/';
    const accountsUrl = (usesFirebaseEmulator ? localAuth : 'https://') + 'identitytoolkit.googleapis.com/v1/accounts:';
    const tokenUrl = (usesFirebaseEmulator ? localAuth : 'https://') + 'securetoken.googleapis.com/v1/token';
    const firestoreProjectsUrl = (usesFirebaseEmulator ? 'http://127.0.0.1:8080' : 'https://firestore.googleapis.com') + '/v1/projects/';
    const usesCloudPrototypeShop = window.location?.origin === 'https://shape-ruckus.hyunu0703.workers.dev' &&
        window.ShapeRuckusAuthConfig?.firebase?.projectId === 'shaperuckus';
    const prototypeShopUrl = usesFirebaseEmulator
        ? 'http://127.0.0.1:5001/' + emulatorProject + '/asia-northeast3/prototypeShop'
        : usesCloudPrototypeShop
            ? '/api/prototype-shop'
            : null;
    const errorCodes = new Map([
        ['EMAIL_EXISTS', 'EMAIL_TAKEN'],
        ['INVALID_EMAIL', 'INVALID_EMAIL'],
        ['WEAK_PASSWORD', 'WEAK_PASSWORD'],
        ['PASSWORD_DOES_NOT_MEET_REQUIREMENTS', 'WEAK_PASSWORD'],
        ['EMAIL_NOT_FOUND', 'INVALID_CREDENTIALS'],
        ['INVALID_PASSWORD', 'INVALID_CREDENTIALS'],
        ['INVALID_LOGIN_CREDENTIALS', 'INVALID_CREDENTIALS'],
        ['USER_DISABLED', 'UNAUTHORIZED'],
        ['USER_NOT_FOUND', 'UNAUTHORIZED'],
        ['INVALID_ID_TOKEN', 'UNAUTHORIZED'],
        ['INVALID_REFRESH_TOKEN', 'UNAUTHORIZED'],
        ['TOKEN_EXPIRED', 'UNAUTHORIZED'],
        ['PROJECT_NUMBER_MISMATCH', 'CONFIG_ERROR'],
        ['API_KEY_INVALID', 'CONFIG_ERROR'],
        ['OPERATION_NOT_ALLOWED', 'AUTH_PROVIDER_DISABLED'],
        ['TOO_MANY_ATTEMPTS_TRY_LATER', 'RATE_LIMITED']
    ]);
    let session = null;
    let activeRequest = null;

    async function post(url, apiKey, body, signal) {
        const isForm = body instanceof URLSearchParams;
        const response = await fetch(url + '?key=' + encodeURIComponent(apiKey), {
            method: 'POST',
            cache: 'no-store',
            credentials: 'omit',
            headers: { 'Content-Type': isForm ? 'application/x-www-form-urlencoded' : 'application/json' },
            body: isForm ? body : JSON.stringify(body),
            signal
        });
        const result = await response.json();
        if (!response.ok) {
            const message = result?.error?.message;
            const firebaseCode = typeof message === 'string' ? message.split(':')[0].trim() : '';
            const fallback = response.status === 429 ? 'RATE_LIMITED' : 'NETWORK_ERROR';
            throw { code: errorCodes.get(firebaseCode) ?? fallback };
        }
        return result;
    }

    function profile(account, uid) {
        if (typeof uid !== 'string' || !uid || account.localId !== uid ||
            (account.displayName != null && typeof account.displayName !== 'string')) {
            throw { code: 'PROFILE_ERROR' };
        }
        return { uid, nickname: account.displayName ?? '', hasProfile: true };
    }

    async function readWallet(projectId, uid, idToken, signal) {
        if (typeof projectId !== 'string' || !projectId.trim()) throw { code: 'CONFIG_ERROR' };
        const collection = firestoreProjectsUrl +
            encodeURIComponent(projectId.trim()) + '/databases/(default)/documents/wallets';
        const document = collection + '/' + encodeURIComponent(uid);
        const options = {
            cache: 'no-store', credentials: 'omit', redirect: 'error',
            headers: { Authorization: 'Bearer ' + idToken }, signal
        };
        let response = await fetch(document, options);
        if (response.status === 404) {
            // createDocument fails when the UID already exists, so another login's balance cannot be overwritten
            response = await fetch(collection + '?documentId=' + encodeURIComponent(uid), {
                ...options, method: 'POST',
                headers: { ...options.headers, 'Content-Type': 'application/json' },
                body: JSON.stringify({ fields: { coins: { integerValue: '0' }, gems: { integerValue: '0' } } })
            });
            if (response.status === 409) response = await fetch(document, options);
        }
        if (!response.ok) throw { code: 'WALLET_UNAVAILABLE' };
        const { fields } = await response.json();
        if (!fields || signal.aborted) throw { code: 'WALLET_UNAVAILABLE' };
        return {
            uid, coins: fields.coins?.integerValue ?? null, gems: fields.gems?.integerValue ?? null,
            items: (fields.items?.arrayValue?.values ?? []).map(value => value.stringValue)
        };
    }

    window.ShapeRuckusAuth = {
        usesFirebaseEmulator,
        supportsPrototypeShop: prototypeShopUrl !== null,
        cancel() {
            session = null;
            activeRequest?.abort();
            activeRequest = null;
        },
        async request(action, data) {
            if (activeRequest) return { code: 'BUSY' };

            const request = new AbortController();
            activeRequest = request;
            const timer = setTimeout(() => request.abort(), 30000);
            const postForRequest = async (url, apiKey, body) => {
                const result = await post(url, apiKey, body, request.signal);
                if (request.signal.aborted) throw { code: 'NETWORK_ERROR' };
                return result;
            };

            try {
                if (action === 'prototype-grant' && !prototypeShopUrl) throw { code: 'CONFIG_ERROR' };
                const config = usesFirebaseEmulator ? { apiKey: 'emulator', projectId: emulatorProject } :
                    window.ShapeRuckusAuthConfig?.firebase;
                const apiKey = config?.apiKey;
                if (typeof apiKey !== 'string' || !apiKey.trim()) throw { code: 'CONFIG_ERROR' };

                if (action === 'register' || action === 'login') {
                    const email = typeof data.email === 'string' ? data.email.trim() : '';
                    if (!email || typeof data.password !== 'string' || !data.password) throw { code: 'INVALID_INPUT' };

                    const operation = action === 'register' ? 'signUp' : 'signInWithPassword';
                    const accountRequest = postForRequest(accountsUrl + operation, apiKey, {
                        email, password: data.password, returnSecureToken: true
                    });
                    data.password = null;
                    const account = await accountRequest;
                    const accountProfile = profile(account, account.localId);
                    if (action === 'register') return { uid: accountProfile.uid };

                    if (typeof account.idToken !== 'string' || !account.idToken ||
                        typeof account.refreshToken !== 'string' || !account.refreshToken) {
                        throw { code: 'PROFILE_ERROR' };
                    }
                    if (request.signal.aborted) throw { code: 'NETWORK_ERROR' };
                    session = { uid: accountProfile.uid, refreshToken: account.refreshToken };
                    return accountProfile;
                }

                if (action !== 'nickname' && action !== 'balance' && action !== 'prototype-grant') {
                    throw { code: 'INVALID_INPUT' };
                }
                if (!session) throw { code: 'UNAUTHORIZED' };
                const uid = session.uid;
                const refreshed = await postForRequest(tokenUrl, apiKey, new URLSearchParams({
                    grant_type: 'refresh_token', refresh_token: session.refreshToken
                }));
                if (refreshed.user_id !== uid || typeof refreshed.id_token !== 'string' || !refreshed.id_token ||
                    typeof refreshed.refresh_token !== 'string' || !refreshed.refresh_token) {
                    throw { code: 'UNAUTHORIZED' };
                }
                if (request.signal.aborted) throw { code: 'NETWORK_ERROR' };
                session.refreshToken = refreshed.refresh_token;

                if (action === 'balance') {
                    return await readWallet(config.projectId, uid, refreshed.id_token, request.signal);
                }

                if (action === 'prototype-grant') {
                    const response = await fetch(prototypeShopUrl, {
                        method: 'POST', cache: 'no-store', credentials: 'omit', redirect: 'error',
                        headers: { Authorization: 'Bearer ' + refreshed.id_token, 'Content-Type': 'application/json' },
                        body: JSON.stringify({ offer: data.offer, requestId: data.requestId }),
                        signal: request.signal
                    });
                    if (response.status === 401) throw { code: 'UNAUTHORIZED' };
                    if (response.status === 402) throw { code: 'INSUFFICIENT_FUNDS' };
                    if (response.status === 403 && (await response.json().catch(() => null))?.code === 'SHOP_DISABLED') {
                        throw { code: 'SHOP_DISABLED' };
                    }
                    if (!response.ok || request.signal.aborted) throw { code: 'WALLET_UNAVAILABLE' };
                    return await response.json();
                }

                if (typeof data.nickname !== 'string' || !data.nickname) throw { code: 'INVALID_INPUT' };
                const updated = await postForRequest(accountsUrl + 'update', apiKey, {
                    idToken: refreshed.id_token, displayName: data.nickname, returnSecureToken: false
                });
                if (updated.displayName !== data.nickname) throw { code: 'PROFILE_ERROR' };
                return profile(updated, uid);
            } catch (error) {
                if (activeRequest !== request) return null;
                if (action === 'login' || error?.code === 'UNAUTHORIZED') session = null;
                return { code: error?.code ?? 'NETWORK_ERROR' };
            } finally {
                data.password = null;
                clearTimeout(timer);
                if (activeRequest === request) activeRequest = null;
            }
        }
    };
})();
