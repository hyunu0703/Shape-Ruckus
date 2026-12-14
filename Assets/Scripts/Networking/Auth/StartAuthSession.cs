using System;
using System.Collections;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// 브라우저 Firebase 메모리 세션 요청과 현재 계정 프로필 보관
/// </summary>
public sealed class StartAuthSession : MonoBehaviour
{
    // 브리지 요청 수명과 타임아웃
    private const float RequestTimeout = 35f;
    private const float ServerReadinessTimeout = 95f;
    private int generation;
    private TaskCompletionSource<Reply> pending;
    private Coroutine timeout;

    // 서버가 확정한 현재 계정 정보
    public string Uid { get; private set; } = "";
    public string Nickname { get; private set; } = "";
    public bool HasNickname => !string.IsNullOrEmpty(Uid) && !string.IsNullOrEmpty(Nickname);

    // JSON 브리지 계약
    /// <summary>브라우저로 전달할 일회성 요청 데이터</summary>
    [Serializable]
    private sealed class Payload
    {
        // 요청 경로별 입력 원문
        public string loginId;
        public string password;
        public string nickname;
    }

    /// <summary>브라우저 응답과 요청 세대 확인 데이터</summary>
    [Serializable]
    public sealed class Reply
    {
        // 결과 코드 및 서버 확정 프로필과 일회성 토큰
        public int request;
        public string code;
        public string uid;
        public string nickname;
        public string idToken;
        public bool hasProfile;
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern void SRAuthRequest(string receiver, int request, string action, string payload);
    [DllImport("__Internal")] private static extern void SRAuthCancel();
#endif


    // 비밀번호 없이 인증 서버 준비 응답 요청
    public async Task WaitForServerAsync()
    {
        // 무료 서버 시작에 필요한 별도 대기 시간 적용
        await RequestAsync("ready", new Payload(), ServerReadinessTimeout);
    }


    // Firebase 계정 생성 요청 전달
    public async Task RegisterAsync(string loginId, string password)
    {
        // 등록 결과만 사용하고 Firebase 로그인 상태는 생성하지 않음
        await RequestAsync("register", new Payload { loginId = loginId, password = password });
    }


    // Custom Token 교환 및 서버 프로필 조회
    public async Task LoginAsync(string loginId, string password)
    {
        // 프로필 조회 실패를 닉네임 미설정과 구분
        Reply reply = await RequestAsync("login", new Payload { loginId = loginId, password = password });
        ApplyProfile(reply);
    }


    // 현재 UID의 영구 닉네임 등록
    public async Task SetNicknameAsync(string value)
    {
        // 서버 응답의 UID를 현재 로그인 계정과 대조
        string uid = Uid;
        Reply reply = await RequestAsync("nickname", new Payload { nickname = value });

        if (uid != Uid || reply.uid != uid)
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        ApplyProfile(reply);
    }


    // Photon 연결 직전 최신 Firebase ID 토큰 요청
    public async Task<string> GetIdTokenAsync()
    {
        // 닉네임 미확정 계정의 Photon 인증 차단
        if (!HasNickname)
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        string uid = Uid;
        Reply reply = await RequestAsync("token", new Payload());

        if (uid != Uid || reply.uid != uid || string.IsNullOrEmpty(reply.idToken))
        {
            throw new InvalidOperationException("UNAUTHORIZED");
        }

        // 토큰을 세션 필드에 보관하지 않고 접속 요청에만 전달
        string token = reply.idToken;
        reply.idToken = null;
        return token;
    }


    // 화면 복귀와 계정 변경 시 이전 요청 및 세션 무효화
    public void SignOut()
    {
        // 세대 변경으로 늦은 브리지 응답 차단
        this.generation++;
        Uid = "";
        Nickname = "";
        this.pending?.TrySetException(new InvalidOperationException("CANCELLED"));
        this.pending = null;

        if (this.timeout != null)
        {
            StopCoroutine(this.timeout);
            this.timeout = null;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        SRAuthCancel();
#endif
    }


    // 브리지 결과의 필수 프로필 계약 확인
    private void ApplyProfile(Reply reply)
    {
        // 누락된 프로필을 신규 닉네임 상태로 처리하지 않음
        if (!reply.hasProfile || string.IsNullOrEmpty(reply.uid))
        {
            throw new InvalidOperationException("PROFILE_ERROR");
        }

        Uid = reply.uid;
        Nickname = reply.nickname ?? "";
    }


    // 단일 요청 시작 및 타임아웃 예약
    private Task<Reply> RequestAsync(string action, Payload payload, float timeoutSeconds = RequestTimeout)
    {
        // 중복 요청과 비활성 객체의 외부 호출 차단
        if (this.pending != null || !isActiveAndEnabled)
        {
            throw new InvalidOperationException("BUSY");
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        int request = ++this.generation;
        this.pending = new TaskCompletionSource<Reply>();
        Task<Reply> task = this.pending.Task;
        this.timeout = StartCoroutine(ExpireRequest(request, timeoutSeconds));
        SRAuthRequest(gameObject.name, request, action, JsonUtility.ToJson(payload));
        payload.password = null;
        return task;
#else
        // Editor에서 가짜 인증이나 운영 접속을 생성하지 않음
        payload.password = null;
        return Task.FromException<Reply>(new InvalidOperationException("WEBGL_REQUIRED"));
#endif
    }


    // 응답 누락 시 브리지 취소 및 재시도 상태 복원
    private IEnumerator ExpireRequest(int request, float timeoutSeconds)
    {
        // Unity 시간 배율과 무관한 요청 제한
        yield return new WaitForSecondsRealtime(timeoutSeconds);

        if (request == this.generation && this.pending != null)
        {
            TaskCompletionSource<Reply> expired = this.pending;
            this.pending = null;
            this.timeout = null;
            this.generation++;
            Uid = "";
            Nickname = "";
#if UNITY_WEBGL && !UNITY_EDITOR
            SRAuthCancel();
#endif
            expired.TrySetException(new InvalidOperationException("NETWORK_ERROR"));
        }
    }


    // SendMessage 브리지 응답 수신
    [UnityEngine.Scripting.Preserve]
    public void OnAuthReply(string json)
    {
        // 현재 요청에 해당하는 결과만 소비
        Reply reply = JsonUtility.FromJson<Reply>(json);

        if (reply == null || reply.request != this.generation || this.pending == null)
        {
            return;
        }

        TaskCompletionSource<Reply> completion = this.pending;
        this.pending = null;

        if (this.timeout != null)
        {
            StopCoroutine(this.timeout);
            this.timeout = null;
        }

        if (!string.IsNullOrEmpty(reply.code))
        {
            // 폐기되거나 만료된 Firebase 계정의 로컬 프로필 제거
            if (reply.code == "UNAUTHORIZED")
            {
                Uid = "";
                Nickname = "";
            }

            completion.TrySetException(new InvalidOperationException(reply.code));
        }
        else
        {
            completion.TrySetResult(reply);
        }
    }


    // 소유 세션 파괴 시 인증 요청 정리
    private void OnDestroy()
    {
        // 파괴된 Unity 수신 대상으로 향하는 브리지 차단
        SignOut();
    }
}
