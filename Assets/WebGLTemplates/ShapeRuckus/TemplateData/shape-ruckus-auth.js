/* Public Firebase Web configuration is loaded separately for each build. */
window.ShapeRuckusAuthConfig = window.ShapeRuckusAuthConfig || null;
(() => {
    const accountsUrl = 'https://identitytoolkit.googleapis.com/v1/accounts:';
    const tokenUrl = 'https://securetoken.googleapis.com/v1/token';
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

    window.ShapeRuckusAuth = {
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
                const apiKey = window.ShapeRuckusAuthConfig?.firebase?.apiKey;
                if (typeof apiKey !== 'string' || !apiKey.trim()) throw { code: 'CONFIG_ERROR' };

                if (action === 'register' || action === 'login') {
                    const email = typeof data.email === 'string' ? data.email.trim() : '';
                    if (!email || typeof data.password !== 'string' || !data.password) throw { code: 'INVALID_INPUT' };

                    const operation = action === 'register' ? 'signUp' : 'signInWithPassword';
                    const account = await postForRequest(accountsUrl + operation, apiKey, {
                        email, password: data.password, returnSecureToken: true
                    });
                    data.password = null;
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

                if (action !== 'nickname' && action !== 'token') throw { code: 'INVALID_INPUT' };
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
                if (action === 'token') return { uid, idToken: refreshed.id_token };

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
