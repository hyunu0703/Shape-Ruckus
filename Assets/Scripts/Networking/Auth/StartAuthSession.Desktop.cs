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
    private string desktopRefreshToken;
    private UnityWebRequest desktopRequest;
    private bool isDesktopRequestPending;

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


    // Start 화면에 설정한 Firebase 공개 키 적용
    internal void ConfigureDesktop(string apiKey)
    {
        // URL에 사용하기 전 Inspector 입력 공백 정리
        this.desktopApiKey = apiKey?.Trim();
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
            AccountsUrl + operation, JsonUtility.ToJson(credentials), "application/json", requestId);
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
        // Firebase UID와 갱신 토큰을 가진 세션으로만 변경 허용
        string uid = Uid;

        if (string.IsNullOrEmpty(uid) || string.IsNullOrEmpty(this.desktopRefreshToken))
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        string form = "grant_type=refresh_token&refresh_token=" + UnityWebRequest.EscapeURL(this.desktopRefreshToken);
        FirebaseToken token = await PostDesktopAsync<FirebaseToken>(
            TokenUrl, form, "application/x-www-form-urlencoded", requestId);

        if (token.user_id != uid || string.IsNullOrEmpty(token.id_token) || string.IsNullOrEmpty(token.refresh_token))
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        this.desktopRefreshToken = token.refresh_token;
        var update = new FirebaseProfileUpdate { idToken = token.id_token, displayName = nickname };
        FirebaseAccount account = await PostDesktopAsync<FirebaseAccount>(
            AccountsUrl + "update", JsonUtility.ToJson(update), "application/json", requestId);

        if (account.localId != uid || account.displayName != nickname)
        {
            throw new InvalidOperationException("PROFILE_ERROR");
        }

        return new Reply { uid = account.localId, nickname = account.displayName, hasProfile = true };
    }


    // Firebase HTTPS 요청 전송과 현재 요청의 응답만 반환
    private async Task<T> PostDesktopAsync<T>(string url, string body, string contentType, int requestId) where T : class
    {
        // 요청 원문과 응답을 로컬 저장소나 로그에 전달하지 않음
        using var request = new UnityWebRequest(url + "?key=" + UnityWebRequest.EscapeURL(this.desktopApiKey), "POST");
        request.uploadHandler = new UploadHandlerRaw(Encoding.UTF8.GetBytes(body));
        request.downloadHandler = new DownloadHandlerBuffer();
        request.timeout = DesktopTimeoutSeconds;
        request.redirectLimit = 0;
        request.SetRequestHeader("Content-Type", contentType);
        this.desktopRequest = request;

        try
        {
            // 로그아웃이나 화면 이탈로 무효화된 요청의 결과 차단
            await request.SendWebRequest();

            if (requestId != this.generation)
            {
                throw new InvalidOperationException("CANCELLED");
            }

            if (request.result != UnityWebRequest.Result.Success)
            {
                throw new InvalidOperationException(GetDesktopError(request));
            }

            return ReadDesktopJson<T>(request.downloadHandler.text) ?? throw new InvalidOperationException("PROFILE_ERROR");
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
