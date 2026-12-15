#if !UNITY_WEBGL || UNITY_EDITOR
using System;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

/// <summary>
/// PC 실행판의 Firebase REST 요청과 인증 세션 정리
/// </summary>
public sealed partial class StartAuthSession
{
    // 운영 Firebase 경로와 단일 요청 제한
    private const string AccountsUrl = "https://identitytoolkit.googleapis.com/v1/accounts:";
    private const string TokenUrl = "https://securetoken.googleapis.com/v1/token";
    private const int DesktopTimeoutSeconds = 15;
    private string desktopApiKey;
    private string desktopProjectId;
    private string desktopRefreshToken;
    private UnityWebRequest desktopRequest;
    private bool isDesktopRequestPending;

#if UNITY_EDITOR
    // 에디터에서 명시적으로 선택한 로컬 Firebase 연결
    private const string PrototypePreference = "ShapeRuckus.UseFirebaseEmulator";
    private const string PrototypeMenu = "Shape Ruckus/Use Firebase Emulator";
    private const string PrototypeProject = "demo-shape-ruckus-auth";
    private const string LocalAuthUrl = "http://127.0.0.1:9099/";
    private const string LocalFirestoreProjectsUrl = "http://127.0.0.1:8080/v1/projects/";
    private const string PrototypeShopUrl = "http://127.0.0.1:5001/" + PrototypeProject + "/asia-northeast3/prototypeShop";
    internal bool UsesFirebaseEmulator { get; private set; }
#endif

    /// <summary>Firebase 이메일 인증과 프로필 갱신에서 공유하는 응답 필드</summary>
    [Serializable]
    private sealed class FirebaseAccount
    {
        // 로그인과 프로필 갱신 결과
        public string localId;
        public string displayName;
        public string idToken;
        public string refreshToken;
    }

    /// <summary>Firebase 보안 토큰 갱신 응답</summary>
    [Serializable]
    private sealed class FirebaseToken
    {
        // 전송 계약에 정의된 필드명
        public string user_id;
        public string id_token;
        public string refresh_token;
    }

    /// <summary>사용자 안내 코드로 변환하는 Firebase 오류 응답</summary>
    [Serializable]
    private sealed class FirebaseError
    {
        // 서버 오류 본문
        public FirebaseErrorDetail error;
    }

    /// <summary>응답에서 오류 기호를 추출하기 위한 데이터</summary>
    [Serializable]
    private sealed class FirebaseErrorDetail
    {
        // 상세 메시지를 포함할 수 있는 서버 코드
        public string message;
    }

    /// <summary>Firebase 이메일과 비밀번호 요청 본문</summary>
    [Serializable]
    private sealed class FirebaseCredentials
    {
        // 입력 폼에서 전달한 원문
        public string email;
        public string password;
        public bool returnSecureToken = true;
    }

    /// <summary>인증된 Firebase 계정의 표시 이름 갱신 본문</summary>
    [Serializable]
    private sealed class FirebaseProfileUpdate
    {
        // 현재 요청에서 갱신한 ID 토큰과 닉네임
        public string idToken;
        public string displayName;
        public bool returnSecureToken = false;
    }

    // Firestore 문서 계약과 최초 보유량
    private const string FirestoreProjectsUrl = "https://firestore.googleapis.com/v1/projects/";
    private const string InitialWallet = "{\"fields\":{\"coins\":{\"integerValue\":\"0\"},\"gems\":{\"integerValue\":\"0\"}}}";

    /// <summary>Firestore에서 반환한 재화 문서</summary>
    [Serializable]
    private sealed class FirebaseWallet
    {
        // 문서에 보관된 재화 필드
        public FirebaseWalletFields fields;
    }

    /// <summary>Firestore 문서에 저장된 두 재화와 구매 상품</summary>
    [Serializable]
    private sealed class FirebaseWalletFields
    {
        // 계정별 코인 및 보석 보유량과 상품 목록
        public FirebaseWalletValue coins;
        public FirebaseWalletValue gems;
        public FirebaseWalletItems items;
    }

    /// <summary>Firestore REST에서 문자열로 전달하는 정수</summary>
    [Serializable]
    private sealed class FirebaseWalletValue
    {
        // JSON 숫자 정밀도 손실 방지용 문자열
        public string integerValue;
    }

    /// <summary>Firestore REST의 배열 필드</summary>
    [Serializable]
    private sealed class FirebaseWalletItems
    {
        // 배열 값의 전송 계약
        public FirebaseWalletItemArray arrayValue;
    }

    /// <summary>Firestore 배열에 담긴 구매 상품 목록</summary>
    [Serializable]
    private sealed class FirebaseWalletItemArray
    {
        // 빈 배열에서는 생략되는 원소 목록
        public FirebaseWalletItem[] values;
    }

    /// <summary>구매 상품 하나의 식별자</summary>
    [Serializable]
    private sealed class FirebaseWalletItem
    {
        // 상점 서버가 기록한 상품 번호
        public string stringValue;
    }


    // Start 화면에 설정한 Firebase 공개 키 적용
    internal void ConfigureDesktop(string apiKey, string projectId)
    {
#if UNITY_EDITOR
        // Play Mode 시작 전에 선택한 환경으로 인증과 지갑을 함께 연결
        UsesFirebaseEmulator = UnityEditor.EditorPrefs.GetBool(PrototypePreference);

        if (UsesFirebaseEmulator)
        {
            this.desktopApiKey = "emulator";
            this.desktopProjectId = PrototypeProject;
            return;
        }
#endif

        // URL에 사용하기 전 Inspector 입력 공백 정리
        this.desktopApiKey = apiKey?.Trim();
        this.desktopProjectId = projectId?.Trim();
    }


    // 인증 작업을 Firebase 응답 계약에 맞춰 실행
    private async Task<Reply> RequestDesktopAsync(string action, Payload payload)
    {
        // 설정 누락과 중복 요청에서 외부 통신 차단
        if (string.IsNullOrEmpty(this.desktopApiKey))
        {
            throw new InvalidOperationException("CONFIG_ERROR");
        }

        if (this.isDesktopRequestPending)
        {
            throw new InvalidOperationException("BUSY");
        }

        this.isDesktopRequestPending = true;
        int requestId = ++this.generation;

        try
        {
            // 기존 계정과 같은 Firebase 이메일 인증 및 닉네임 계약 사용
            return action switch
            {
                "register" => await RequestDesktopAccountAsync(payload, true, requestId),
                "login" => await RequestDesktopAccountAsync(payload, false, requestId),
                "nickname" => await UpdateDesktopNicknameAsync(payload.nickname, requestId),
                BalanceAction => await ReadDesktopWalletAsync(requestId),
#if UNITY_EDITOR
                PrototypeGrantAction => await RequestPrototypeGrantAsync(payload, requestId),
#endif
                _ => throw new InvalidOperationException("INVALID_INPUT")
            };
        }
        catch (InvalidOperationException exception)
        {
            // 실패한 로그인이나 만료된 세션 정보 폐기
            if (requestId == this.generation && (action == "login" || exception.Message == "UNAUTHORIZED"))
            {
                this.desktopRefreshToken = null;
                Uid = "";
                Nickname = "";
                ClearWallet();
            }

            throw;
        }
        finally
        {
            payload.password = null;

            if (requestId == this.generation)
            {
                this.isDesktopRequestPending = false;
            }
        }
    }


    // Firebase 계정 생성 또는 로그인
    private async Task<Reply> RequestDesktopAccountAsync(Payload payload, bool register, int requestId)
    {
        // 이메일 공백만 정리하고 비밀번호 원문 보존
        if (string.IsNullOrWhiteSpace(payload.email) || string.IsNullOrEmpty(payload.password))
        {
            throw new InvalidOperationException("INVALID_INPUT");
        }

        var credentials = new FirebaseCredentials { email = payload.email.Trim(), password = payload.password };
        payload.password = null;
        string operation = register ? "signUp" : "signInWithPassword";
        Task<FirebaseAccount> response = PostDesktopAsync<FirebaseAccount>(
            DesktopAccountsUrl + operation, JsonUtility.ToJson(credentials), "application/json", requestId);
        credentials.password = null;
        FirebaseAccount account = await response;

        // 가입은 로그인 세션을 만들지 않고 기존 로그인 화면으로 복귀
        if (string.IsNullOrEmpty(account.localId) ||
            (!register && (string.IsNullOrEmpty(account.idToken) || string.IsNullOrEmpty(account.refreshToken))))
        {
            throw new InvalidOperationException("PROFILE_ERROR");
        }

        if (!register)
        {
            this.desktopRefreshToken = account.refreshToken;
        }

        return new Reply { uid = account.localId, nickname = account.displayName, hasProfile = true };
    }


    // 갱신한 토큰으로 현재 계정의 닉네임 저장
    private async Task<Reply> UpdateDesktopNicknameAsync(string nickname, int requestId)
    {
        // 닉네임 갱신과 응답 검증에 같은 계정 UID 사용
        string uid = Uid;
        string idToken = await RefreshDesktopTokenAsync(uid, requestId);
        var update = new FirebaseProfileUpdate { idToken = idToken, displayName = nickname };
        FirebaseAccount account = await PostDesktopAsync<FirebaseAccount>(
            DesktopAccountsUrl + "update", JsonUtility.ToJson(update), "application/json", requestId);

        if (account.localId != uid || account.displayName != nickname)
        {
            throw new InvalidOperationException("PROFILE_ERROR");
        }

        return new Reply { uid = account.localId, nickname = account.displayName, hasProfile = true };
    }


    // 현재 Firebase 계정의 ID 토큰 갱신
    private async Task<string> RefreshDesktopTokenAsync(string uid, int requestId)
    {
        // Firebase UID와 갱신 토큰을 가진 세션으로만 요청 허용

        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(this.desktopRefreshToken))
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        string form = "grant_type=refresh_token&refresh_token=" + UnityWebRequest.EscapeURL(this.desktopRefreshToken);
        FirebaseToken token = await PostDesktopAsync<FirebaseToken>(
            DesktopTokenUrl, form, "application/x-www-form-urlencoded", requestId);

        if (token.user_id != uid || string.IsNullOrEmpty(token.id_token) || string.IsNullOrEmpty(token.refresh_token))
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        this.desktopRefreshToken = token.refresh_token;
        return token.id_token;
    }


    // 내 Firestore 재화 문서 조회 및 최초 접근 시 0으로 초기화
    private async Task<Reply> ReadDesktopWalletAsync(int requestId)
    {
        // 공개 프로젝트 ID로 지정한 Firebase의 현재 계정 문서만 조회
        if (string.IsNullOrEmpty(this.desktopProjectId))
        {
            throw new InvalidOperationException("CONFIG_ERROR");
        }

        string uid = Uid;
        string idToken = await RefreshDesktopTokenAsync(uid, requestId);
        string collection = DesktopFirestoreProjectsUrl + Uri.EscapeDataString(this.desktopProjectId) +
            "/databases/(default)/documents/wallets";
        string document = collection + "/" + Uri.EscapeDataString(uid);
        var (status, data) = await RequestDesktopWalletAsync(document, idToken, requestId);

        // 기존 계정에도 최초 조회에서 재화 문서를 생성하고 동시 생성 충돌 시 다시 조회
        if (status == 404)
        {
            (status, data) = await RequestDesktopWalletAsync(
                collection + "?documentId=" + Uri.EscapeDataString(uid), idToken, requestId, InitialWallet);

            if (status == 409)
            {
                (status, data) = await RequestDesktopWalletAsync(document, idToken, requestId);
            }
        }

        if (data?.fields == null)
        {
            throw new InvalidOperationException("WALLET_UNAVAILABLE");
        }

        // 구매 내역이 없는 문서는 빈 보유 목록으로 전달
        FirebaseWalletItem[] items = data.fields.items?.arrayValue?.values ?? Array.Empty<FirebaseWalletItem>();
        return new Reply
        {
            uid = uid,
            coins = data.fields.coins?.integerValue,
            gems = data.fields.gems?.integerValue,
            items = Array.ConvertAll(items, item => item.stringValue)
        };
    }


    // 현재 세션에 고정된 Firebase REST 경로
#if UNITY_EDITOR
    private string DesktopAccountsUrl => UsesFirebaseEmulator ? LocalAuthUrl + "identitytoolkit.googleapis.com/v1/accounts:" : AccountsUrl;
    private string DesktopTokenUrl => UsesFirebaseEmulator ? LocalAuthUrl + "securetoken.googleapis.com/v1/token" : TokenUrl;
    private string DesktopFirestoreProjectsUrl => UsesFirebaseEmulator ? LocalFirestoreProjectsUrl : FirestoreProjectsUrl;
#else
    private const string DesktopAccountsUrl = AccountsUrl;
    private const string DesktopTokenUrl = TokenUrl;
    private const string DesktopFirestoreProjectsUrl = FirestoreProjectsUrl;
#endif


    // Firebase ID 토큰을 헤더로 전달하여 재화 문서 읽기 또는 생성
    private async Task<(long Status, FirebaseWallet Data)> RequestDesktopWalletAsync(
        string url, string idToken, int requestId, string initialWallet = null)
    {
        // 문서 생성에만 고정된 최초 보유량을 전송
        using var request = new UnityWebRequest(url, initialWallet == null ? "GET" : "POST");

        if (initialWallet != null)
        {
            request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(initialWallet));
            request.SetRequestHeader("Content-Type", "application/json");
        }

        request.SetRequestHeader("Authorization", "Bearer " + idToken);
        await SendDesktopAsync(request, requestId);

        // 다른 기기와 동시 초기화 가능한 상태 코드를 호출부에 전달
        FirebaseWallet data = request.result == UnityWebRequest.Result.Success
            ? ReadDesktopJson<FirebaseWallet>(request.downloadHandler.text)
            : null;
        return (request.responseCode, data);
    }


    // Firebase HTTPS 요청 전송과 현재 요청의 응답만 반환
    private async Task<T> PostDesktopAsync<T>(string url, string body, string contentType, int requestId) where T : class
    {
        // 요청 원문과 응답을 로컬 저장소나 로그에 전달하지 않음
        using var request = new UnityWebRequest(url + "?key=" + UnityWebRequest.EscapeURL(this.desktopApiKey), "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
        request.SetRequestHeader("Content-Type", contentType);
        await SendDesktopAsync(request, requestId);

        if (request.result != UnityWebRequest.Result.Success)
        {
            throw new InvalidOperationException(GetDesktopError(request));
        }

        return ReadDesktopJson<T>(request.downloadHandler.text) ?? throw new InvalidOperationException("PROFILE_ERROR");
    }


    // PC 요청의 취소와 타임아웃 정책 적용
    private async Task SendDesktopAsync(UnityWebRequest request, int requestId)
    {
        // 인증과 재화 요청 모두 로그아웃 시 취소 가능하도록 현재 요청 보관
        request.downloadHandler = new DownloadHandlerBuffer();
        request.timeout = DesktopTimeoutSeconds;
        request.redirectLimit = 0;
        this.desktopRequest = request;

        try
        {
            // 로그아웃이나 화면 이탈로 무효화된 요청의 결과 차단
            await request.SendWebRequest();

            if (requestId != this.generation)
            {
                throw new InvalidOperationException("CANCELLED");
            }
        }
        finally
        {
            if (this.desktopRequest == request)
            {
                this.desktopRequest = null;
            }
        }
    }


    // Firebase 오류 응답을 Start 화면의 고정 안내 코드로 변환
    private static string GetDesktopError(UnityWebRequest request)
    {
        // 서버 메시지의 식별자만 사용하고 이메일 등이 포함될 수 있는 상세 값 폐기
        string message = ReadDesktopJson<FirebaseError>(request.downloadHandler.text)?.error?.message;
        int detailStart = message?.IndexOf(':') ?? -1;
        string code = (detailStart < 0 ? message : message.Substring(0, detailStart))?.Trim();

        return code switch
        {
            "EMAIL_EXISTS" => "EMAIL_TAKEN",
            "INVALID_EMAIL" => "INVALID_EMAIL",
            "WEAK_PASSWORD" or "PASSWORD_DOES_NOT_MEET_REQUIREMENTS" => "WEAK_PASSWORD",
            "EMAIL_NOT_FOUND" or "INVALID_PASSWORD" or "INVALID_LOGIN_CREDENTIALS" => "INVALID_CREDENTIALS",
            "USER_DISABLED" or "USER_NOT_FOUND" or "INVALID_ID_TOKEN" or
                "INVALID_REFRESH_TOKEN" or "TOKEN_EXPIRED" => "UNAUTHORIZED",
            "API_KEY_INVALID" or "PROJECT_NUMBER_MISMATCH" => "CONFIG_ERROR",
            "OPERATION_NOT_ALLOWED" => "AUTH_PROVIDER_DISABLED",
            "TOO_MANY_ATTEMPTS_TRY_LATER" => "RATE_LIMITED",
            _ => request.responseCode == 429 ? "RATE_LIMITED" : "NETWORK_ERROR"
        };
    }


    // 네트워크 응답의 역직렬화 경계
    private static T ReadDesktopJson<T>(string json) where T : class
    {
        // 프록시 오류 등 JSON이 아닌 응답을 일반 오류로 전달
        try
        {
            return JsonUtility.FromJson<T>(json);
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
#endif
