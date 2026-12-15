using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using UnityEngine;

/// <summary>
/// Firebase 인증 요청과 현재 계정 프로필 보관
/// </summary>
public sealed partial class StartAuthSession : MonoBehaviour
{
    // 브리지 요청 수명과 타임아웃
    private const float RequestTimeout = 35f;
    private const string BalanceAction = "balance";
    private int generation;
    private TaskCompletionSource<Reply> pending;
    private Coroutine timeout;

    // 서버가 확정한 현재 계정 정보
    public string Uid { get; private set; } = "";
    public string Nickname { get; private set; } = "";
    public bool HasNickname => !string.IsNullOrEmpty(Uid) && !string.IsNullOrEmpty(Nickname);

    // 현재 계정의 마지막 재화 조회 결과
    public long? Coins { get; private set; }
    public long? Gems { get; private set; }

    // 서버 지갑에 등록된 구매 상품
    private readonly HashSet<string> ownedItems = new HashSet<string>();

    // JSON 브리지 계약
    /// <summary>브라우저로 전달할 일회성 요청 데이터</summary>
    [Serializable]
    private sealed class Payload
    {
        // 요청 경로별 입력 원문
        public string email;
        public string password;
        public string nickname;
#if UNITY_EDITOR || UNITY_WEBGL
        public string offer;
        public string requestId;
#endif
    }

    /// <summary>브라우저 응답과 요청 세대 확인 데이터</summary>
    [Serializable]
    public sealed class Reply
    {
        // 결과 코드 및 서버 확정 프로필
        public int request;
        public string code;
        public string uid;
        public string nickname;
        public bool hasProfile;
        public string coins;
        public string gems;
        public string[] items;
    }

#if UNITY_WEBGL && !UNITY_EDITOR
    [DllImport("__Internal")] private static extern void SRAuthRequest(string receiver, int request, string action, string payload);
    [DllImport("__Internal")] private static extern void SRAuthCancel();
#endif


    // Firebase 계정 생성 요청 전달
    public async Task RegisterAsync(string email, string password)
    {
        // 등록 결과만 사용하고 Firebase 로그인 상태는 생성하지 않음
        await RequestAsync("register", new Payload { email = email, password = password });
    }


    // Firebase 이메일 로그인 및 계정 프로필 수신
    public async Task LoginAsync(string email, string password)
    {
        // 프로필 조회 실패를 닉네임 미설정과 구분
        Reply reply = await RequestAsync("login", new Payload { email = email, password = password });
        ApplyProfile(reply);
        ClearWallet();
    }


    // 현재 계정의 Firebase 표시 이름 갱신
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


    // 현재 Firebase 계정의 재화 조회 결과 반영
    internal async Task RefreshBalancesAsync()
    {
        // 요청을 보낸 계정과 응답이 속한 계정 확인
        string uid = Uid;
        Reply reply = await RequestAsync(BalanceAction, new Payload());

        if (uid != Uid || reply.uid != uid)
        {
            throw new InvalidOperationException("CANCELLED");
        }

        // Firestore의 정수 문자열을 손실 없이 게임 표시값으로 변환
        Coins = ReadBalance(reply.coins);
        Gems = ReadBalance(reply.gems);

        // 같은 문서의 구매 상품으로 보유 목록 교체
        this.ownedItems.Clear();
        this.ownedItems.UnionWith(reply.items ?? Array.Empty<string>());
    }


    // 현재 계정의 구매 상품 보유 여부 조회
    internal bool OwnsItem(string itemId)
    {
        // 조회 전과 로그아웃 상태는 미보유로 처리
        return this.ownedItems.Contains(itemId);
    }


    // 이전 계정의 재화와 보유 상품 제거
    private void ClearWallet()
    {
        // 다음 조회 전까지 다른 계정의 상품 사용 방지
        Coins = null;
        Gems = null;
        this.ownedItems.Clear();
    }


    // Firestore 정수 문자열을 유효한 재화 수량으로 변환
    private static long? ReadBalance(string value)
    {
        // 음수와 범위를 벗어난 응답 및 누락 필드는 조회 불가로 표시
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out long amount) ? amount : null;
    }


    // 화면 복귀와 계정 변경 시 이전 요청 및 세션 무효화
    public void SignOut()
    {
        // 세대 변경으로 늦은 브리지 응답 차단
        this.generation++;
        Uid = "";
        Nickname = "";
        ClearWallet();
        this.pending?.TrySetException(new InvalidOperationException("CANCELLED"));
        this.pending = null;

        if (this.timeout != null)
        {
            StopCoroutine(this.timeout);
            this.timeout = null;
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        SRAuthCancel();
#else
        this.desktopRefreshToken = null;
        this.isDesktopRequestPending = false;
        UnityEngine.Networking.UnityWebRequest request = this.desktopRequest;
        this.desktopRequest = null;
        request?.Abort();
#endif
    }


    // 인증 결과의 필수 프로필 계약 확인
    private void ApplyProfile(Reply reply)
    {
        // 누락된 프로필을 신규 닉네임 상태로 처리하지 않음
        if (!reply.hasProfile || string.IsNullOrEmpty(reply.uid))
        {
            throw new InvalidOperationException("PROFILE_ERROR");
        }

        // 다른 클라이언트가 수정한 표시 이름에도 게임 닉네임 정책 적용
        Uid = reply.uid;
        Nickname = OnlineNameRules.TryValidate(reply.nickname, true, out string nickname, out _) ? nickname : "";
    }


    // 단일 요청 시작 및 타임아웃 예약
    private Task<Reply> RequestAsync(string action, Payload payload)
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
        this.timeout = StartCoroutine(ExpireRequest(request, action == BalanceAction));
        SRAuthRequest(gameObject.name, request, action, JsonUtility.ToJson(payload));
        payload.password = null;
        return task;
#else
        return RequestDesktopAsync(action, payload);
#endif
    }


    // 응답 누락 시 브리지 취소 및 재시도 상태 복원
    private IEnumerator ExpireRequest(int request, bool isBalanceRequest)
    {
        // Unity 시간 배율과 무관한 요청 제한
        yield return new WaitForSecondsRealtime(RequestTimeout);

        if (request == this.generation && this.pending != null)
        {
            TaskCompletionSource<Reply> expired = this.pending;
            this.pending = null;
            this.timeout = null;
            this.generation++;

            // 보유량 조회 지연에 따른 기존 인증 세션 만료 방지
            if (!isBalanceRequest)
            {
                Uid = "";
                Nickname = "";
                ClearWallet();
#if UNITY_WEBGL && !UNITY_EDITOR
                SRAuthCancel();
#endif
            }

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
                ClearWallet();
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
