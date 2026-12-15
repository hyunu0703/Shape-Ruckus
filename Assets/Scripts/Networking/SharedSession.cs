using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using Fusion.Sockets;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Shared 로비와 방 연결 수명 및 네트워크 콜백 관리
/// </summary>
public sealed class SharedSession : MonoBehaviour, INetworkRunnerCallbacks
{
    // 방 정원과 목록 필터 및 새로고침 제한
    public const int MaxPlayers = 10;
    public const string RoomKind = "shape-10-v21";
    public const float RefreshInterval = 5f;
    internal const string JoiningRoomStatus = "방에 접속하는 중…";
    private const ulong RoomNumberRange = 1_000_000_000_000UL;
    private const float WaitRoomLoadTimeout = 30f;
    private const float WaitRoomSpawnRadius = 2.5f;
    private const string LobbyLoading = "로비를 여는 중…";
    private const string LobbyReturning = "로비로 돌아오는 중…";
    private const string StartReturning = "시작 화면으로 돌아오는 중…";
    private const string GameLoading = "게임을 준비하는 중…";

    // 자동 매칭 요청과 MainMenu 표시 상태
    private const string QuickMatchKind = "shape-quick-10-v3";
    private const string QuickMatchStartKey = "quickStart";
    private const string QuickMatchRosterKey = "quickRoster";
    private const int UnsetQuickMatchStart = int.MinValue;
    private const float QuickMatchWaitSeconds = 10f;
    private int[] quickMatchRoster;
    private int? pendingQuickMatchStartTick;
    private bool hasPublishedQuickMatchRoster;
    private CancellationTokenSource quickMatchCancellation;
    private double quickMatchStartedAt;
    private bool hasJoinedQuickMatch;
    private bool isQuickGameSceneReady;
    private bool isRestoringQuickMatchLobby;
    private string quickMatchError = "";
    internal string QuickMatchNotice => this.isRecoveringExpiredAuth ? AuthErrorMessage("UNAUTHORIZED") :
        this.isRestoringQuickMatchLobby ? "로비에 다시 연결 중…" : this.quickMatchError;
    public bool IsQuickMatching => this.quickMatchCancellation != null;
    internal bool CanStartQuickMatch => !this.isDestroyed && !this.isRecoveringExpiredAuth && enabled && HasNickname &&
        CurrentScreen == Screen.Lobby && !IsSceneLoading && (!this.isBusy || this.isOpeningLobby);
    public bool IsQuickMatchPreparing => IsQuickMatching &&
        (IsSceneLoading || this.hasPublishedQuickMatchRoster || HasQuickMatchRoster);
    public bool CanCancelQuickMatch => IsQuickMatching && !IsQuickMatchPreparing &&
        !this.quickMatchCancellation.IsCancellationRequested;
    public int QuickMatchSeconds => this.hasJoinedQuickMatch && TryGetQuickMatchStartTick(out int startTick)
        ? Mathf.Max(0, Mathf.FloorToInt((this.runner.Tick.Raw - startTick) * this.runner.DeltaTime))
        : (int)(Time.realtimeSinceStartupAsDouble - this.quickMatchStartedAt);
    private bool HasQuickMatchRoster => IsQuickMatchRoom &&
        this.runner.SessionInfo.Properties.TryGetValue(QuickMatchRosterKey, out SessionProperty roster) &&
        roster.IsString && !string.IsNullOrEmpty((string)roster);
    internal int? QuickMatchCount
    {
        get
        {
            if (!this.hasJoinedQuickMatch || this.runner == null || !this.runner.IsRunning)
            {
                return null;
            }

            // Fusion의 실제 세션 참가자 기준 집계
            int count = 0;

            foreach (PlayerRef player in this.runner.CommittedPlayers)
            {
                count++;
            }

            return count;
        }
    }

    internal bool IsQuickMatchRoom => this.runner != null && this.runner.IsRunning &&
        this.runner.SessionInfo?.Properties is { } properties &&
        properties.TryGetValue("kind", out SessionProperty kind) &&
        kind.IsString && (string)kind == QuickMatchKind;

    // 화면 전환 단계
    public enum Screen
    {
        Start,
        Lobby,
        Room,
        Loading,
        Game
    }

    // 플레이어 생성과 네트워크 Scene 경로 설정
    [SerializeField] private PlayerRoomState playerPrefab;
    [SerializeField] private string startScenePath = "Assets/Scenes/Start.unity";
    [SerializeField] private string menuScenePath = "Assets/Scenes/MainMenu.unity";
    [SerializeField] private string waitRoomScenePath = "Assets/Scenes/WaitRoom.unity";
    [SerializeField] private string gameScenePath = "Assets/Scenes/GamePlay.unity";

    // 플레이어 식별 검색과 로비 목록 분류
    private readonly Dictionary<PlayerRef, PlayerRoomState> players = new Dictionary<PlayerRef, PlayerRoomState>(MaxPlayers);
    private readonly List<SessionInfo> sessions = new List<SessionInfo>();
    private readonly HashSet<string> occupiedRoomNames = new HashSet<string>(StringComparer.Ordinal);
    private readonly List<SessionInfo>[] groups = new List<SessionInfo>[MaxPlayers + 1];

    // 현재 네트워크 연결과 방 전체 상태 참조
    private NetworkRunner runner;
    private RoomGameState roomState;
    private SceneFade gameSceneFade;

    // 현재 Firebase 계정과 서버 확정 닉네임
    private StartAuthSession auth;
    public StartAuthSession Auth => this.auth;
    private bool isRoomAccepted;
    private bool isWaitRoomSceneReady;
    public string Nickname { get; private set; } = "";
    public string NicknameError { get; private set; } = "";
    public bool HasNickname => this.auth != null && this.auth.HasNickname;

    // 비동기 작업과 연결 수명 및 목록 수신 상태
    private bool isBusy;
    private bool isOpeningLobby;
    private bool isRecoveringExpiredAuth;
    private bool acceptsLobbyUpdates;
    private bool hasSessionList;
    private bool isDestroyed;
    private float lastRefresh = float.NegativeInfinity;

    // 외부 연결 참조와 화면 상태 조회
    public static SharedSession Instance { get; private set; }
    public NetworkRunner Runner => this.runner;
    public Screen CurrentScreen { get; private set; }
    public string Status { get; private set; } = "이메일과 비밀번호를 입력해 주세요.";
    public string RoomError { get; private set; } = "";

    // 작업 가능 여부와 새로고침 제한 시간 조회
    public bool IsBusy => this.isBusy || this.isRecoveringExpiredAuth;
    public bool IsSceneLoading { get; private set; }
    internal bool IsCombatActive => !IsSceneLoading && (CurrentScreen == Screen.Room ||
        (CurrentScreen == Screen.Game && this.roomState != null && this.roomState.IsMatchRunning));
    internal GamePlayMap CurrentMap { get; private set; }
    internal SpriteRenderer WaitRoomFloor { get; private set; }
    internal PlayerBushArea CurrentBushArea { get; private set; }
    internal bool HasConfiguredGameScene => !string.IsNullOrEmpty(this.gameScenePath) &&
        SceneUtility.GetBuildIndexByScenePath(this.gameScenePath) >= 0;
    public bool HasSessionList => this.hasSessionList;
    public float RefreshRemaining => Mathf.Max(0f, RefreshInterval - (Time.realtimeSinceStartup - this.lastRefresh));

    // 로비 목록과 방 대기실 데이터 조회
    public IReadOnlyList<SessionInfo> Sessions => this.sessions;
    public IReadOnlyDictionary<PlayerRef, PlayerRoomState> Players => this.players;
    public RoomGameState RoomState => this.roomState;
    public string RoomTitle => this.runner != null ? GetTitle(this.runner.SessionInfo) : "";

    // 상태와 방 목록 변경 통지
    public event Action Changed;
    public event Action SessionListChanged;


    // 영속 관리 객체 초기화 및 중복 Scene 인스턴스 정리
    private void Awake()
    {
        // Scene 재진입으로 생성된 중복 관리 객체만 제거
        if (Instance != null && Instance != this)
        {
            Destroy(gameObject);
            return;
        }

        // 연결 관리 객체를 Scene 전환에 유지하고 인원별 분류 버퍼 초기화
        Instance = this;

        // MainMenu를 직접 실행할 때도 로비를 첫 화면으로 표시
        if (gameObject.scene.path == this.menuScenePath)
        {
            CurrentScreen = Screen.Lobby;
            Status = "온라인 플레이를 시작하려면 닉네임을 등록해 주세요.";
        }

        // 씬 전환에 유지할 Firebase 요청 수신 대상 생성
        var authObject = new GameObject("StartAuth_" + Guid.NewGuid().ToString("N"));
        authObject.transform.SetParent(transform, false);
        this.auth = authObject.AddComponent<StartAuthSession>();
        DontDestroyOnLoad(gameObject);

        for (int i = 0; i <= MaxPlayers; i++)
        {
            this.groups[i] = new List<SessionInfo>();
        }

        // 필수 플레이어 Prefab 누락 시 불완전한 연결 시작 차단
        if (this.playerPrefab == null)
        {
            Debug.LogError("SharedSession의 PlayerRoomState Prefab 누락", this);
            enabled = false;
        }
    }


    // 파괴된 UI와 이전 Runner로 향하는 콜백 차단
    private void OnDestroy()
    {
        // 늦게 완료되는 비동기 작업의 UI 접근 차단과 Runner 콜백 해제
        this.isDestroyed = true;
        this.quickMatchCancellation?.Cancel();

        if (this.auth != null)
        {
            this.auth.SignOut();
        }

        if (this.runner != null)
        {
            this.runner.RemoveCallbacks(this);
            NetworkRunner stopping = this.runner;
            this.runner = null;
            // 별도 영속 Runner도 종료하여 관리 객체 없는 연결 잔류 방지
            _ = ReleaseRunnerAsync(stopping);
        }

        // 현재 인스턴스인 경우에만 전역 참조 해제
        if (Instance == this)
        {
            Instance = null;
        }

        // 파괴된 UI를 참조하는 이벤트 구독 정리
        Changed = null;
        SessionListChanged = null;
    }


    // 온라인 버튼 입력에 따른 최초 로비 연결
    public async Task ConnectAsync(SceneFade sceneFade)
    {
        // 닉네임 등록 전 기존 진입점의 로비 우회 차단
        if (!HasNickname)
        {
            NicknameError = "닉네임을 먼저 등록해 주세요.";
            NotifyChanged();
            return;
        }

        // 시작 화면에서만 연결 잠금을 획득하고 중복 클릭 차단
        if (!BeginOperation(Screen.Start))
        {
            return;
        }

        // 로비 접속 실패는 복구 처리로 전달하고 완료 여부와 관계없이 입력 잠금 해제
        try
        {
            Nickname = this.auth.Nickname;
            await OpenLobbyAsync(sceneFade);
        }
        catch (Exception exception)
        {
            await HandleConnectionErrorAsync(exception);
        }
        finally
        {
            EndLobbyOpening();
        }
    }


    // Firebase에 닉네임 저장 후 기존 로비 연결
    public async Task RegisterNicknameAsync(string input, SceneFade sceneFade)
    {
        // 저장 성공 후 이동만 실패한 요청의 재등록 방지
        if (HasNickname)
        {
            await ConnectAsync(sceneFade);
            return;
        }

        if (!OnlineNameRules.TryValidate(input, true, out string nickname, out string error))
        {
            NicknameError = error;
            NotifyChanged();
            return;
        }

        if (!BeginOperation(Screen.Start))
        {
            return;
        }

        try
        {
            // Firebase 표시 이름 갱신 결과를 기존 참가자 이름에 전달
            NicknameError = "";
            Status = "닉네임을 등록하는 중…";
            NotifyChanged();
            await this.auth.SetNicknameAsync(nickname);

            if (this.isDestroyed)
            {
                return;
            }

            Nickname = this.auth.Nickname;
            await OpenLobbyAsync(sceneFade);
        }
        catch (Exception exception)
        {
            // 저장 또는 연결 오류 표시와 같은 화면에서 재시도 허용
            NicknameError = AuthErrorMessage(exception.Message);
            Status = NicknameError;
            await StopRunnerAsync();
        }
        finally
        {
            EndLobbyOpening();
        }
    }


    // 계정 및 닉네임 API 오류를 사용자 문구로 변환
    public static string AuthErrorMessage(string code)
    {
        // 토큰과 서버 예외 원문을 UI나 로그에 노출하지 않음
        switch (code)
        {
            case "ID_TAKEN": return "이미 사용 중인 아이디입니다.";
            case "EMAIL_TAKEN": return "이미 가입한 계정입니다.";
            case "INVALID_EMAIL": return "이메일 주소를 확인해 주세요.";
            case "INVALID_CREDENTIALS": return "이메일 또는 비밀번호가 올바르지 않습니다.";
            case "WEAK_PASSWORD": return "Firebase 비밀번호 정책에 맞는 비밀번호를 입력해 주세요.";
            case "AUTH_PROVIDER_DISABLED": return "Firebase 이메일·비밀번호 로그인이 활성화되지 않았습니다.";
            case "NICKNAME_TAKEN": return "이미 있는 닉네임입니다.";
            case "NICKNAME_ALREADY_SET": return "이미 등록된 닉네임이 있습니다. 다시 로그인해 주세요.";
            case "RATE_LIMITED": return "요청이 너무 많습니다. 잠시 후 다시 시도해 주세요.";
            case "INVALID_INPUT": return "입력 형식을 확인해 주세요.";
            case "WEBGL_REQUIRED": return "WebGL 브라우저에서 인증을 진행해 주세요.";
            case "CONFIG_ERROR": return "인증 환경이 설정되지 않았습니다.";
            case "PROFILE_ERROR": return "계정 정보를 불러오지 못했습니다. 다시 로그인해 주세요.";
            case "UNAUTHORIZED": return "인증이 만료되었습니다. 다시 로그인해 주세요.";
            default: return "연결에 실패했습니다. 다시 시도해 주세요.";
        }
    }


    // Start 복귀 시 이전 계정과 표시 닉네임 제거
    public void SignOutAccount()
    {
        // 방 나가기에서는 호출하지 않는 전체 계정 정리
        this.auth.SignOut();
        Nickname = "";
        NicknameError = "";
        NotifyChanged();
    }


    // 새 Runner를 사용하는 로비 새로고침 및 실패 후 재시도
    public async Task RefreshAsync()
    {
        // 5초 제한과 로비 작업 잠금을 함께 검사
        if (!HasNickname || RefreshRemaining > 0f || !BeginOperation(Screen.Lobby))
        {
            return;
        }

        // 요청 시점을 먼저 기록하고 이전 Runner 종료 후 새 로비 연결 시작
        this.lastRefresh = Time.realtimeSinceStartup;
        try
        {
            await StopRunnerAsync();
            await JoinLobbyAsync();
        }
        catch (Exception exception)
        {
            await HandleConnectionErrorAsync(exception);
        }
        finally
        {
            EndOperation();
        }
    }


    // 자동 매칭 참가 후 정원이 찰 때까지 MainMenu 유지
    public async Task StartQuickMatchAsync()
    {
        // 첫 로비 연결 중에도 매칭 요청 한 건과 취소 입력 허용
        if (!CanStartQuickMatch || IsQuickMatching)
        {
            return;
        }

        var cancellation = new CancellationTokenSource();
        this.isBusy = true;
        this.quickMatchCancellation = cancellation;
        this.quickMatchStartedAt = Time.realtimeSinceStartupAsDouble;
        this.quickMatchError = "";
        NotifyChanged();
        NetworkRunner matching = null;
        bool enteredGame = false;

        try
        {
            int gameIndex = SceneUtility.GetBuildIndexByScenePath(this.gameScenePath);

            if (gameIndex < 0)
            {
                throw new InvalidOperationException("자동 매칭에 필요한 씬 미등록");
            }

            // 메뉴 전환에서 시작한 연결과 정리가 끝난 뒤 매칭 실행
            while (this.isOpeningLobby)
            {
                cancellation.Token.ThrowIfCancellationRequested();
                await Awaitable.NextFrameAsync();
            }

            cancellation.Token.ThrowIfCancellationRequested();

            if (!HasNickname)
            {
                throw new InvalidOperationException("닉네임 점유 연결 종료");
            }

            // 정상 로비 연결 재사용 또는 검색 필터를 적용할 새 연결 준비
            this.acceptsLobbyUpdates = false;
            FusionAppSettings settings = null;

            if (this.runner == null || this.runner.IsShutdown || !this.runner.LobbyInfo.IsValid)
            {
                await StopRunnerAsync();
                cancellation.Token.ThrowIfCancellationRequested();
                matching = CreateRunner(out settings);
            }
            else
            {
                matching = this.runner;
            }

            var args = new StartGameArgs
            {
                GameMode = GameMode.Shared,
                PlayerCount = MaxPlayers,
                EnableClientSessionCreation = false,
                SessionProperties = new Dictionary<string, SessionProperty> { { "kind", QuickMatchKind } },
                Scene = new NetworkSceneInfo(),
                SceneManager = matching.GetComponent<NetworkSceneManagerDefault>(),
                CustomPhotonAppSettings = settings,
                StartGameCancellationToken = cancellation.Token
            };

            StartGameResult result = await matching.StartGame(args);
            cancellation.Token.ThrowIfCancellationRequested();

            // 기존 방 검색은 종류만 사용하고 새 방에서만 갱신할 속성 초기값 등록
            if (!result.Ok && result.ShutdownReason == ShutdownReason.GameNotFound)
            {
                await StopRunnerAsync();
                cancellation.Token.ThrowIfCancellationRequested();
                matching = CreateRunner(out settings);
                args.SceneManager = matching.GetComponent<NetworkSceneManagerDefault>();
                args.CustomPhotonAppSettings = settings;
                args.EnableClientSessionCreation = true;
                args.SessionProperties.Add(QuickMatchStartKey, UnsetQuickMatchStart);
                args.SessionProperties.Add(QuickMatchRosterKey, "");
                result = await matching.StartGame(args);
                cancellation.Token.ThrowIfCancellationRequested();
            }

            if (!result.Ok || matching == null || matching != this.runner || !IsQuickMatchRoom ||
                matching.SessionInfo.MaxPlayers != MaxPlayers)
            {
                throw new InvalidOperationException($"Photon 자동 매칭 참가 실패: {result.ShutdownReason}");
            }

            // 참가가 확인된 첫 프레임부터 기존 방 인원과 이후 입퇴장 표시
            this.hasJoinedQuickMatch = true;
            NotifyChanged();

            // 확정 명단 수신과 GamePlay 씬 등록 이후 로컬 플레이어 생성
            await PrepareQuickMatchAsync(matching, SceneRef.FromIndex(gameIndex), cancellation.Token);

            // 메뉴 연결과 씬 로드가 모두 확정된 참가자 초기화
            cancellation.Token.ThrowIfCancellationRequested();
            InitializeGame(matching, true);
            enteredGame = true;
        }
        catch (Exception exception)
        {
            // 사용자가 취소한 경우를 제외하고 다시 매칭할 수 있도록 안내
            if (!cancellation.IsCancellationRequested && !this.isDestroyed)
            {
                Debug.LogException(exception, this);
                this.quickMatchError = "매칭에 실패했어요. 다시 시도해 주세요.";
            }
        }
        finally
        {
            // 방 요청이 시작된 경우 로비 정리 완료까지 진행 안내 유지
            this.isRestoringQuickMatchLobby = !enteredGame && !ReferenceEquals(matching, null) &&
                !this.isDestroyed && !this.isRecoveringExpiredAuth;
            this.hasJoinedQuickMatch = false;
            this.quickMatchCancellation = null;
            cancellation.Dispose();
            NotifyChanged();

            // 방 요청 이후 취소 또는 실패 시 참가 슬롯 반환과 로비 복원
            if (this.isRestoringQuickMatchLobby)
            {
                try
                {
                    await StopRunnerAsync();
                    await RestoreLobbyAsync(null);
                }
                catch (Exception exception)
                {
                    await HandleConnectionErrorAsync(exception);
                }

                if (!this.isDestroyed && HasNickname && (this.runner == null || !this.runner.LobbyInfo.IsValid))
                {
                    this.quickMatchError = "로비에 다시 연결하지 못했어요. 매칭 시작을 눌러 다시 시도해 주세요.";
                }

                this.isRestoringQuickMatchLobby = false;
            }

            // 초기 접속 대기 중 취소한 경우 메뉴 전환 쪽에서 잠금 해제
            if (!this.isOpeningLobby)
            {
                EndOperation();
            }
        }
    }


    // 방의 공통 시작 틱 조회
    private bool TryGetQuickMatchStartTick(out int startTick)
    {
        // 마스터 승계 후에도 유지되는 방 속성 사용
        if (IsQuickMatchRoom &&
            this.runner.SessionInfo.Properties.TryGetValue(QuickMatchStartKey, out SessionProperty start) &&
            start.IsInt && (int)start != UnsetQuickMatchStart)
        {
            startTick = (int)start;
            return true;
        }

        startTick = default;
        return false;
    }


    // 정원 충족 또는 대기 시간 만료 시 마스터가 참가 명단 확정
    private void TryFinalizeQuickMatch(NetworkRunner matching)
    {
        // 이전 마스터가 확정한 명단 재사용
        if (!matching.IsSharedModeMasterClient)
        {
            this.pendingQuickMatchStartTick = null;
            this.hasPublishedQuickMatchRoster = false;
            return;
        }

        if (this.hasPublishedQuickMatchRoster || HasQuickMatchRoster)
        {
            return;
        }

        // 첫 참가자가 방에 들어온 공통 시각 기록
        if (!TryGetQuickMatchStartTick(out int startTick))
        {
            // 속성 수신까지 첫 시각을 보존하고 동일 요청 반복 방지
            if (!this.pendingQuickMatchStartTick.HasValue)
            {
                int firstTick = matching.Tick.Raw;

                if (matching.SessionInfo.UpdateCustomProperties(new Dictionary<string, SessionProperty>
                    {
                        { QuickMatchStartKey, firstTick }
                    }))
                {
                    this.pendingQuickMatchStartTick = firstTick;
                }
            }

            startTick = this.pendingQuickMatchStartTick ?? matching.Tick.Raw;
        }

        int? count = QuickMatchCount;

        if (count == null || count == 0 ||
            (count < MaxPlayers && matching.Tick.Raw - startTick < Mathf.CeilToInt(QuickMatchWaitSeconds / matching.DeltaTime)))
        {
            return;
        }

        // 퇴장 대기자를 제외하고 실제 입장 식별자 순서로 명단 고정
        var roster = new List<int>(MaxPlayers);

        foreach (PlayerRef player in matching.CommittedPlayers)
        {
            roster.Add(player.RawEncoded);
        }

        roster.Sort();
        this.hasPublishedQuickMatchRoster = matching.SessionInfo.UpdateCustomProperties(new Dictionary<string, SessionProperty>
        {
            { QuickMatchRosterKey, string.Join(",", roster) }
        });

        if (this.hasPublishedQuickMatchRoster)
        {
            matching.SessionInfo.IsOpen = false;
            matching.SessionInfo.IsVisible = false;
        }
    }


    // 확정 참가자 확인 및 게임 씬 동기화 대기
    private async Task PrepareQuickMatchAsync(NetworkRunner matching, SceneRef gameScene, CancellationToken cancellation)
    {
        double deadline = double.PositiveInfinity;
        NetworkSceneAsyncOp sceneLoad = default;

        while (true)
        {
            // 취소와 이전 연결의 비동기 진행 차단
            cancellation.ThrowIfCancellationRequested();

            if (matching == null || matching != this.runner || !matching.IsRunning || !HasNickname)
            {
                throw new InvalidOperationException("자동 매칭 연결 종료");
            }

            TryFinalizeQuickMatch(matching);

            // 게시 마스터도 방 속성 응답을 무한정 기다리지 않도록 준비 제한 적용
            if (this.hasPublishedQuickMatchRoster && double.IsPositiveInfinity(deadline))
            {
                deadline = Time.realtimeSinceStartupAsDouble + WaitRoomLoadTimeout;
                NotifyChanged();
            }

            if (this.quickMatchRoster == null && HasQuickMatchRoster)
            {
                // 방 닫기와 경합해 명단 밖으로 들어온 참가자는 로비 복귀
                string encoded = (string)matching.SessionInfo.Properties[QuickMatchRosterKey];
                this.quickMatchRoster = Array.ConvertAll(encoded.Split(','), int.Parse);

                if (GetQuickMatchSlot(matching.LocalPlayer) < 0)
                {
                    throw new InvalidOperationException("자동 매칭 명단 확정 후 입장");
                }

                deadline = Time.realtimeSinceStartupAsDouble + WaitRoomLoadTimeout;
                NotifyChanged();
            }

            if (this.quickMatchRoster != null)
            {
                // 명단 확정 직후 마스터가 이탈해도 새 마스터가 입장 차단 유지
                if (matching.IsSharedModeMasterClient)
                {
                    matching.SessionInfo.IsOpen = false;
                    matching.SessionInfo.IsVisible = false;
                }

                if (this.isQuickGameSceneReady)
                {
                    return;
                }

                // 기존 요청이 없으면 승계한 마스터도 씬 전환 가능
                if (!sceneLoad.IsValid && matching.IsSharedModeMasterClient && !IsSceneLoading &&
                    matching.IsSceneAuthority &&
                    (!matching.TryGetSceneInfo(out NetworkSceneInfo sceneInfo) || sceneInfo.SceneCount == 0))
                {
                    sceneLoad = matching.LoadScene(gameScene, LoadSceneMode.Single);
                }

                if (sceneLoad.IsValid && sceneLoad.IsDone && sceneLoad.Error != null)
                {
                    throw new InvalidOperationException("자동 매칭 GamePlay 씬 등록 실패", sceneLoad.Error);
                }
            }

            if (Time.realtimeSinceStartupAsDouble >= deadline)
            {
                throw new TimeoutException("자동 매칭 명단 또는 GamePlay 씬 동기화 시간 초과");
            }

            await Awaitable.NextFrameAsync();
        }
    }


    // 확정 명단의 경기 슬롯 조회
    internal int GetQuickMatchSlot(PlayerRef player)
    {
        // 명단을 받기 전과 늦게 들어온 참가자는 미배정 처리
        return this.quickMatchRoster == null ? -1 : Array.BinarySearch(this.quickMatchRoster, player.RawEncoded);
    }


    // 게임 준비 전 매칭 참가 취소
    public void CancelQuickMatch()
    {
        // 이미 게임 준비 또는 취소 중인 요청 보호
        if (CanCancelQuickMatch)
        {
            this.quickMatchCancellation.Cancel();
            NotifyChanged();
        }
    }


    // 사용자 표시 이름과 별도 방 번호로 고유 세션 생성
    public async Task CreateRoomAsync(string input, SceneFade sceneFade)
    {
        // 로비 밖이거나 다른 요청이 진행 중인 경우 생성 차단
        if (this.isBusy || CurrentScreen != Screen.Lobby)
        {
            return;
        }

        // 표시 이름 검증에 실패하면 팝업에서 다시 입력하도록 안내
        if (!OnlineNameRules.TryValidate(input, false, out string title, out string error))
        {
            RoomError = error;
            NotifyChanged();
            return;
        }

        // 표시 이름과 독립적인 Photon 세션 번호로 각 온라인 방 구분
        ulong roomNumber = BitConverter.ToUInt64(Guid.NewGuid().ToByteArray(), 0) % RoomNumberRange;
        string sessionName = OnlineNameRules.GetKey("sr-room-v3-", $"WaitRoom_{roomNumber:D12}");

        if (this.occupiedRoomNames.Contains(sessionName))
        {
            RoomError = "방 번호가 겹쳤습니다. 방 만들기를 다시 눌러 주세요.";
            NotifyChanged();
            return;
        }

        // 서버 생성 결과까지 확인하여 다른 참가자의 기존 방에 합류하는 상황 차단
        await EnterRoomAsync(sessionName, title, true, sceneFade);
    }


    // 최신 목록에 남아 있는 참가 가능 방만 참가 요청
    public async Task JoinRoomAsync(string sessionName, SceneFade sceneFade)
    {
        // 로비 상태와 작업 가능 여부 확인
        if (this.isBusy || CurrentScreen != Screen.Lobby)
        {
            return;
        }

        // 최신 스냅샷에서 내부 이름과 참가 조건이 일치하는 방만 선택
        foreach (SessionInfo session in this.sessions)
        {
            if (session.Name == sessionName && IsJoinable(session))
            {
                await EnterRoomAsync(sessionName, null, false, sceneFade);
                return;
            }
        }

        // 목록에서 사라진 방은 참가 요청 없이 실패 안내로 처리
        Status = "방에 참가할 수 없습니다.";
        NotifyChanged();
    }


    // 로비 연결 종료 후 시작 화면 복원
    public async Task BackAsync(SceneFade sceneFade)
    {
        // 로비 작업 잠금 획득 후에만 뒤로 가기 진행
        if (!BeginOperation(Screen.Lobby))
        {
            return;
        }

        // 연결과 이전 목록을 정리한 뒤 시작 화면으로 복원하며 실패 시 복구 처리
        try
        {
            await StopRunnerAsync();
            SignOutAccount();
            await TransitionMenuAsync(sceneFade, this.startScenePath, Screen.Lobby, Screen.Start,
                "이메일과 비밀번호를 입력해 주세요.", StartReturning);
        }
        catch (Exception exception)
        {
            await HandleConnectionErrorAsync(exception);
        }
        finally
        {
            EndOperation();
        }
    }


    // 방 퇴장 후 새 Runner로 Shared 로비 재접속
    public async Task LeaveRoomAsync(SceneFade sceneFade)
    {
        // 방 대기실에서 중복되지 않는 퇴장 요청만 허용
        if (!BeginOperation(CurrentScreen == Screen.Game ? Screen.Game : Screen.Room))
        {
            return;
        }

        try
        {
            // 페이드 시작 즉시 기존 방 Runner와 콜백을 분리해 뒤늦은 게임 시작 차단
            Task cover = sceneFade != null ? sceneFade.CoverAsync(LobbyReturning) : Task.CompletedTask;
            await Task.WhenAll(cover, StopRunnerAsync());

            // 화면 가림과 방 연결 종료가 모두 끝난 뒤 로비 복귀
            await RestoreLobbyAsync(sceneFade);
        }
        catch (Exception exception)
        {
            await HandleConnectionErrorAsync(exception);
        }
        finally
        {
            // 씬 로드 실패나 전환 취소 때도 검은 화면 제거
            if (sceneFade != null)
            {
                await sceneFade.RevealAsync();
            }

            EndOperation();
        }
    }


    // 빌드 환경 종료 전 네트워크 연결 정리
    public async Task QuitAsync()
    {
        // 진행 중인 작업과 종료 요청의 충돌 차단
        if (IsBusy)
        {
            return;
        }

        // 종료 입력을 잠근 뒤 네트워크 정리를 기다리고 앱 종료 요청
        this.isBusy = true;
        NotifyChanged();
        try
        {
            await StopRunnerAsync();
            SignOutAccount();
        }
        catch (Exception exception)
        {
            Debug.LogException(exception, this);
        }

        // 에디터에서는 플레이 모드를 종료하고 빌드에서는 앱 종료 요청
#if UNITY_EDITOR
        UnityEditor.EditorApplication.isPlaying = false;
#else
        Application.Quit();
#endif
    }


    // 로컬 State Authority 플레이어의 준비 상태 전환
    public void ToggleReady()
    {
        // 작업 중이거나 Scene 전환 중인 경우 준비 입력 차단
        if (this.isBusy || IsSceneLoading || CurrentScreen != Screen.Room || this.runner == null)
        {
            return;
        }

        // 로컬 PlayerRef에 등록된 데이터 객체로만 준비 변경 전달
        if (this.players.TryGetValue(this.runner.LocalPlayer, out PlayerRoomState player) && player != null)
        {
            player.ToggleReady();
        }
    }


    // 네트워크 방 상태 객체로 시작 요청 전달
    public void StartMatch()
    {
        // 대기실 요청만 방 전체 상태 객체에 전달하여 권한과 준비 조건 재검사
        if (!this.isBusy && CurrentScreen == Screen.Room && this.roomState != null)
        {
            this.roomState.TryStartGame(this.gameScenePath);
        }
    }


    // 현재 참여자 전원의 유효 데이터와 준비 상태 검사
    public bool AreAllPlayersReady()
    {
        // 실행 중인 방 연결이 없는 경우 시작 조건 불충족 처리
        if (this.runner == null || !this.runner.IsRunning)
        {
            return false;
        }

        int count = 0;

        // 실제 활성 참가자를 기준으로 데이터 도착 여부와 소유자 및 준비 상태 검사
        foreach (PlayerRef id in this.runner.ActivePlayers)
        {
            count++;

            if (!this.players.TryGetValue(id, out PlayerRoomState player) ||
                player == null ||
                player.Object == null ||
                !player.Object.IsValid ||
                player.Player != id ||
                player.Object.StateAuthority != id ||
                (id != this.runner.GetMasterClient() && !player.IsReady))
            {
                return false;
            }
        }

        // 데이터 누락 없이 검사한 참가자 수에 최소 인원과 정원 조건 적용
        return count >= 2 && count <= MaxPlayers;
    }


    // 스폰된 플레이어 데이터를 PlayerRef 키로 등록
    public void RegisterPlayer(PlayerRoomState player)
    {
        // 이전 Runner에서 전달된 플레이어 데이터 등록 차단
        if (player == null || player.Runner != this.runner || player.Object == null ||
            !player.Object.IsValid || player.Player != player.Object.StateAuthority)
        {
            return;
        }

        // 현재 식별자에 데이터를 등록한 뒤 플레이어 목록 갱신 통지
        this.players[player.Player] = player;
        NotifyChanged();
    }


    // 디스폰된 인스턴스와 일치하는 플레이어만 제거
    public void UnregisterPlayer(PlayerRef id, PlayerRoomState player)
    {
        // 같은 식별자의 새 객체를 지우지 않도록 등록 인스턴스 일치 여부 검사
        if (this.players.TryGetValue(id, out PlayerRoomState current) && current == player)
        {
            this.players.Remove(id);
            NotifyChanged();
        }
    }


    // Scene 방 상태 객체 연결 및 방장 표시 갱신
    public void RegisterRoom(RoomGameState state)
    {
        // 현재 Runner의 방 상태만 연결하고 시작 상태 및 방장 표시 갱신
        if (state != null && state.Runner == this.runner)
        {
            this.roomState = state;
            NotifyRoomChanged();
        }
    }


    // 네트워크 시작 상태 수신에 따른 입력 잠금
    public void NotifyRoomChanged()
    {
        // 새 방장은 자신의 State Authority로 기존 네트워크 준비 값을 갱신
        if (this.runner != null && this.runner.IsRunning &&
            this.players.TryGetValue(this.runner.LocalPlayer, out PlayerRoomState player) && player != null)
        {
            player.EnsureHostReady();
        }

        // 늦은 시작 상태 통지가 완료된 게임 화면을 로딩 화면으로 되돌리는 경우 차단
        if (CurrentScreen == Screen.Room && this.roomState != null && this.roomState.Object != null &&
            this.roomState.Object.IsValid && this.roomState.IsStarting && !this.roomState.HasEnded)
        {
            CurrentScreen = Screen.Loading;
            Status = "게임을 시작하는 중...";
        }

        // 시작 상태와 권한 변화가 버튼에 반영되도록 UI에 통지
        NotifyChanged();
    }


    // 이벤트 기반 UI 상태 변경 통지
    public void NotifyChanged()
    {
        // 관리 객체가 살아 있는 동안에만 구독 UI에 변경 전달
        if (!this.isDestroyed)
        {
            Changed?.Invoke();
        }
    }


    // Photon 커스텀 속성에서 표시 이름 추출
    public static string GetTitle(SessionInfo session)
    {
        // 문자열 title 속성만 표시 이름으로 사용하고 누락 시 기본 안내 반환
        return session != null &&
            session.Properties != null &&
            session.Properties.TryGetValue("title", out SessionProperty value) &&
            value.IsString ? (string)value : "이름 없는 방";
    }


    // 공개 상태와 정원 및 게임 종류 필터 검사
    public static bool IsJoinable(SessionInfo session)
    {
        // 공개 여부와 빈 자리 및 게임 종류가 모두 일치하는 방만 목록에 허용
        return session != null &&
            session.IsOpen &&
            session.IsVisible &&
            session.MaxPlayers == MaxPlayers &&
            session.PlayerCount >= 0 &&
            session.PlayerCount < MaxPlayers &&
            session.Properties != null &&
            session.Properties.TryGetValue("kind", out SessionProperty kind) &&
            kind.IsString &&
            (string)kind == RoomKind;
    }


    // 중복 연결 작업의 동기 진입 차단
    private bool BeginOperation(Screen expected)
    {
        // 객체 수명과 예상 화면 및 진행 중인 작업을 검사하여 재진입 차단
        if (this.isDestroyed || !enabled || IsBusy || IsSceneLoading || CurrentScreen != expected)
        {
            return false;
        }

        // 비동기 요청 전에 잠금 상태를 UI에 먼저 전달
        this.isBusy = true;
        NotifyChanged();
        return true;
    }


    // 비동기 작업 완료 후 UI 입력 복원
    private void EndOperation()
    {
        // 작업 잠금을 해제한 상태로 버튼 사용 가능 여부 재평가 요청
        this.isBusy = false;
        NotifyChanged();
    }


    // 첫 메뉴 전환의 입력 잠금을 해제하거나 대기 중인 매칭으로 인계
    private void EndLobbyOpening()
    {
        // 대기 중인 매칭이 세션 사용권을 받도록 초기 연결 완료 표시
        this.isOpeningLobby = false;

        if (!IsQuickMatching)
        {
            EndOperation();
        }
    }


    // 등록을 마친 계정의 MainMenu 열기와 초기 데이터 요청 병행
    private async Task OpenLobbyAsync(SceneFade sceneFade)
    {
        // 첫 화면을 준비하는 동안 재화 및 Photon 로비 요청 시작
        this.isOpeningLobby = true;
        _ = RefreshMenuBalancesAsync();
        Task transition = TransitionMenuAsync(sceneFade, this.menuScenePath, Screen.Start, Screen.Lobby,
            "방 목록을 불러오는 중...", LobbyLoading);
        await Task.WhenAll(transition, JoinLobbyAsync());
    }


    // 현재 계정의 재화 수신 결과를 활성 메뉴에 전달
    private async Task RefreshMenuBalancesAsync()
    {
        // 씬 전환과 별도로 지갑을 조회하고 기존 인증 수명 검증 재사용
        try
        {
            await this.auth.RefreshBalancesAsync();
        }
        catch (InvalidOperationException exception) when (exception.Message == "CANCELLED")
        {
            // 계정 변경 또는 종료로 취소된 결과 무시
            return;
        }
        catch (InvalidOperationException exception) when (exception.Message == "UNAUTHORIZED")
        {
            // 재화 브리지가 확인한 인증 만료를 로그인 복귀로 처리
            await RecoverExpiredAuthAsync();
            return;
        }
        catch (Exception exception)
        {
            Debug.LogWarning("Firebase 재화 조회 실패 · " + exception.Message);
        }

        // 조회 성공 및 인증 상태 변경을 현재 화면에 전달
        NotifyChanged();
    }


    // 인증 만료 시 진행 중인 작업 정리 후 로그인 화면 복원
    private async Task RecoverExpiredAuthAsync()
    {
        // 파괴된 세션과 중복 복구 요청 차단
        if (this.isDestroyed || this.isRecoveringExpiredAuth)
        {
            return;
        }

        this.isRecoveringExpiredAuth = true;
        this.quickMatchCancellation?.Cancel();
        NotifyChanged();

        try
        {
            // 씬 전환과 연결 작업이 현재 참조를 정리할 때까지 복귀 대기
            while (this.isBusy && !this.isDestroyed)
            {
                await Awaitable.NextFrameAsync();
            }

            if (this.isDestroyed)
            {
                return;
            }

            await StopRunnerAsync();

            if (!this.isDestroyed)
            {
                // 닉네임 등록 패널이 열려 있던 Start에서도 로그인 입력 복원
                ReturnToStart(AuthErrorMessage("UNAUTHORIZED"), reloadStart: true);
            }
        }
        finally
        {
            this.isRecoveringExpiredAuth = false;
            NotifyChanged();
        }
    }


    // 검은 화면으로 두 메뉴 씬 사이의 로드 구간 가리기
    private async Task TransitionMenuAsync(SceneFade sceneFade, string scenePath, Screen source, Screen destination,
        string status, string loadingStatus)
    {
        // 씬 목록 누락 시 현재 화면에서 재시도 가능 상태 유지
        int sceneIndex = SceneUtility.GetBuildIndexByScenePath(scenePath);

        if (sceneIndex < 0)
        {
            throw new InvalidOperationException($"Build Profile의 Scene 누락: {scenePath}");
        }

        // 페이드 완료 후 대상 씬을 로드하고 전환 중 변경된 세션 상태 검사
        try
        {
            Status = status;
            await sceneFade.CoverAsync(loadingStatus);

            // 닉네임 점유 상실 복구가 이미 시작된 경우 중복 씬 로드 차단
            if (this.isDestroyed || CurrentScreen != source || (destination == Screen.Lobby && !HasNickname))
            {
                return;
            }

            CurrentScreen = destination;
            await SceneManager.LoadSceneAsync(sceneIndex);
        }
        catch
        {
            // 씬 로드 실패 시 이전 화면에서 재시도 가능 상태 복구
            CurrentScreen = source;
            throw;
        }
        finally
        {
            // 로드 완료 또는 실패 후 현재 씬 표시 복원
            if (sceneFade != null)
            {
                await sceneFade.RevealAsync();
            }
        }
    }


    // 네트워크 정리 후 Start 씬과 연결 안내 복원
    private void ReturnToStart(string status, bool reloadStart = false)
    {
        // Start 복귀 시 Firebase 계정과 이전 닉네임 무효화
        SignOutAccount();

        // 인증 만료로 닉네임 패널을 닫아야 할 때 Start 씬 재초기화
        if (CurrentScreen != Screen.Start || reloadStart)
        {
            SceneManager.LoadScene(this.startScenePath);
        }

        CurrentScreen = Screen.Start;
        Status = status;
    }


    // 방 종료 후 로비 씬 및 Photon 목록 연결 복원
    private async Task RestoreLobbyAsync(SceneFade sceneFade)
    {
        // 닉네임 상실 또는 앱 종료가 진행 중이면 별도 로비 로드 생략
        if (this.isDestroyed || !HasNickname)
        {
            return;
        }

        CurrentScreen = Screen.Lobby;
        Status = "방 목록을 불러오는 중...";

        if (!SceneManager.GetSceneByPath(this.menuScenePath).isLoaded)
        {
            // 복귀 메뉴가 열리기 전에 기존 잔액의 최신값 조회 시작
            _ = RefreshMenuBalancesAsync();
            await SceneManager.LoadSceneAsync(this.menuScenePath);
        }

        // 로비 씬이 보이는 시점에 화면을 드러내고 연결 지연은 로비에서 안내
        if (sceneFade != null)
        {
            await sceneFade.RevealAsync();
        }

        // MainMenu가 열린 뒤 별도 Runner로 로비 접속
        await JoinLobbyAsync();
    }


    // 별도 GameObject의 새 Runner 생성 및 Shared 로비 접속
    private async Task JoinLobbyAsync()
    {
        // 이미 파괴된 관리 객체의 후속 연결 생성 차단
        if (this.isDestroyed || !HasNickname)
        {
            return;
        }

        // 이전 방 데이터와 목록을 비우고 연결 진행 메시지 전달
        ClearRoom();
        ClearSessions();
        this.acceptsLobbyUpdates = true;
        Status = "방 목록을 불러오는 중...";
        NotifyChanged();

        NetworkRunner joining = CreateRunner(out var settings);

        // Firebase 프로필 확인 후 Fusion 기본 인증으로 Shared 로비 접속
        StartGameResult result = await joining.JoinSessionLobby(SessionLobby.Shared, customAppSettings: settings);

        if (this.isDestroyed)
        {
            return;
        }

        // 실패하거나 현재 Runner가 바뀐 경우 연결 참조 정리와 재시도 안내
        if (!result.Ok || this.runner != joining)
        {
            Debug.LogError($"Photon 로비 접속 실패: {result.ShutdownReason}", this);
            await StopRunnerAsync();
            Status = $"로비 인증 또는 연결 실패 ({result.ShutdownReason}) · 새로고침으로 재시도해 주세요.";
            return;
        }

        // 유효한 접속 완료 후에만 로비 화면과 수신 목록 갱신 통지
        Status = this.hasSessionList ? "KR 로비에 연결되었습니다." : "방 목록을 불러오는 중...";
        SessionListChanged?.Invoke();
    }


    // 동일한 앱과 리전 설정으로 영속 Runner 생성
    private NetworkRunner CreateRunner(out FusionAppSettings settings)
    {
        // 기존 App ID를 가진 설정 복사본을 확보하고 필수 설정 검사
        settings = PhotonAppSettings.Global.AppSettings.GetCopy();

        if (string.IsNullOrWhiteSpace(settings.AppIdFusion))
        {
            throw new InvalidOperationException("Photon Fusion App ID 미설정");
        }

        // KR 리전의 별도 영속 Runner를 생성하고 Scene 관리자와 콜백 연결
        settings.FixedRegion = "kr";

        // 네트워크 상태 레이아웃과 틱레이트가 다른 구버전과의 매칭 분리
        settings.AppVersion = $"{settings.AppVersion}-bot4";
        var runnerObject = new GameObject("Shared NetworkRunner");
        DontDestroyOnLoad(runnerObject);
        this.runner = runnerObject.AddComponent<NetworkRunner>();
        runnerObject.AddComponent<NetworkSceneManagerDefault>();
        this.runner.AddCallbacks(this);
        return this.runner;
    }


    // 로비에서 사용한 Runner로 방 생성 또는 참가 및 실패 복구
    private async Task EnterRoomAsync(string sessionName, string title, bool create, SceneFade sceneFade)
    {
        // 방 요청 전에 로비 작업 잠금을 획득하여 목록 클릭 재진입 차단
        if (!BeginOperation(Screen.Lobby))
        {
            return;
        }

        // 진행 상태를 표시하고 오래된 목록 콜백의 화면 복원 차단
        RoomError = "";
        this.acceptsLobbyUpdates = false;
        Status = create ? "방을 만드는 중..." : JoiningRoomStatus;
        NotifyChanged();
        string creationId = create ? Guid.NewGuid().ToString("N") : null;
        bool duplicateTitle = false;
        try
        {
            // 종료된 Runner로의 요청을 막고 초기 네트워크 Scene 등록 검사
            if (!HasNickname || this.runner == null || this.runner.IsShutdown)
            {
                throw new InvalidOperationException("로비 Runner 종료 상태");
            }

            int waitRoomIndex = SceneUtility.GetBuildIndexByScenePath(this.waitRoomScenePath);

            if (waitRoomIndex < 0)
            {
                throw new InvalidOperationException("Build Profile의 WaitRoom Scene 누락");
            }

            // Fusion이 씬을 교체하는 구간의 첫 프레임부터 화면 가리기
            await sceneFade.CoverAsync(create ? "방을 만드는 중…" : JoiningRoomStatus);

            if (this.isDestroyed || CurrentScreen != Screen.Lobby || !HasNickname)
            {
                return;
            }

            if (this.runner == null || this.runner.IsShutdown)
            {
                throw new InvalidOperationException("씬 전환 중 로비 Runner 종료");
            }

            // 같은 Photon 세션 참가자에게만 WaitRoom을 네트워크 씬으로 로드
            var sceneInfo = new NetworkSceneInfo();
            sceneInfo.AddSceneRef(SceneRef.FromIndex(waitRoomIndex), LoadSceneMode.Single);
            var args = new StartGameArgs
            {
                GameMode = GameMode.Shared,
                SessionName = sessionName,
                PlayerCount = MaxPlayers,
                EnableClientSessionCreation = create,
                Scene = sceneInfo,
                SceneManager = this.runner.GetComponent<NetworkSceneManagerDefault>()
            };

            // 생성 요청에만 공개 속성과 표시 이름을 설정하고 참가 요청의 임의 생성 차단
            if (create)
            {
                args.IsOpen = false;
                args.IsVisible = true;
                args.SessionProperties = new Dictionary<string, SessionProperty>
                {
                    {
                        "title",
                        title
                    },
                    {
                        "kind",
                        RoomKind
                    },
                    {
                        "creationId",
                        creationId
                    }
                };
            }

            NetworkRunner joining = this.runner;

            // 로비에서 사용한 Runner로 생성 또는 참가 요청 후 실제 세션 일치 여부 검사
            StartGameResult result = await joining.StartGame(args);

            if (this.isDestroyed)
            {
                return;
            }

            if (!result.Ok || joining == null || joining != this.runner || joining.SessionInfo.Name != sessionName)
            {
                duplicateTitle = create && (result.ShutdownReason == ShutdownReason.GameClosed ||
                    result.ShutdownReason == ShutdownReason.GameIsFull);
                throw new InvalidOperationException($"Photon 방 요청 실패: {result.ShutdownReason}");
            }

            // 방 요청과 실제 Fusion 씬 동기화가 모두 끝날 때까지 화면 가리기
            float sceneLoadDeadline = Time.realtimeSinceStartup + WaitRoomLoadTimeout;

            while (joining != null && joining == this.runner && !joining.IsShutdown &&
                !this.isWaitRoomSceneReady && CurrentScreen != Screen.Game)
            {
                // 씬 완료 통지가 누락되면 로비 복구 경로로 전환
                if (Time.realtimeSinceStartup >= sceneLoadDeadline)
                {
                    throw new TimeoutException("대기실 씬 동기화 시간 초과");
                }

                await Awaitable.NextFrameAsync();
            }

            if (joining == null || joining != this.runner || joining.IsShutdown)
            {
                throw new InvalidOperationException("대기실 씬 동기화 중 Runner 종료");
            }

            // Shared의 JoinOrCreate 결과가 기존 방인 경우 생성 성공으로 처리하지 않고 즉시 퇴장
            if (create && (!joining.SessionInfo.Properties.TryGetValue("creationId", out SessionProperty actualId) ||
                !actualId.IsString || (string)actualId != creationId))
            {
                duplicateTitle = true;
                throw new InvalidOperationException("이미 사용 중인 방 이름");
            }

            if (!HasNickname)
            {
                throw new InvalidOperationException("닉네임 점유 연결 종료");
            }

            // 생성자 확인 이전에는 플레이어를 스폰하지 않고 성공한 신규 방만 개방
            this.isRoomAccepted = true;
            SpawnLocalPlayer(joining);

            if (create)
            {
                joining.SessionInfo.IsOpen = true;
            }

            // 성공한 방의 대기실로 전환하고 로비 스냅샷 정리
            ClearSessions();

            // Scene 완료 콜백이 먼저 도착한 경우 게임 화면 상태 보존
            if (CurrentScreen != Screen.Game)
            {
                CurrentScreen = Screen.Room;
            }

            Status = "준비 후 방장이 게임을 시작할 수 있습니다.";
            NotifyRoomChanged();
        }
        catch (Exception exception)
        {
            if (this.isDestroyed)
            {
                return;
            }

            // 사용자 입력 중복은 일반 오류로 안내하고 예기치 않은 실패만 예외 기록
            if (!duplicateTitle)
            {
                Debug.LogException(exception, this);
            }

            // 실패한 방 연결을 폐기하고 로비 복원 후 실패 사유 표시
            string roomError = duplicateTitle ? "방 번호가 겹쳤습니다. 방 만들기를 다시 눌러 주세요." :
                (create ? "방을 만들 수 없습니다. 다시 시도해 주세요." : "방에 참가할 수 없습니다.");
            await StopRunnerAsync();
            try
            {
                await RestoreLobbyAsync(sceneFade);
            }
            catch (Exception reconnectError)
            {
                await HandleConnectionErrorAsync(reconnectError);
            }

            Status = roomError;
            RoomError = roomError;
        }

        // 입장 성공과 실패 모두에서 화면을 드러낸 뒤 작업 잠금 해제
        finally
        {
            if (sceneFade != null)
            {
                await sceneFade.RevealAsync();
            }

            EndOperation();
        }
    }


    // 이전 Runner 참조와 콜백을 먼저 정리한 뒤 종료 대기
    private async Task StopRunnerAsync()
    {
        // 이전 Runner를 따로 보관하고 현재 참조와 방 데이터를 먼저 비워 늦은 콜백 차단
        NetworkRunner stopping = this.runner;
        this.runner = null;
        this.acceptsLobbyUpdates = false;
        ClearRoom();
        ClearSessions();

        // 종료 콜백을 해제한 이전 Runner의 연결 종료 대기
        if (stopping != null)
        {
            stopping.RemoveCallbacks(this);
            await ReleaseRunnerAsync(stopping);
        }
    }


    // 관리 객체 수명과 독립적으로 Runner 종료 및 실패 시 잔류 오브젝트 정리
    private static async Task ReleaseRunnerAsync(NetworkRunner stopping)
    {
        // 이미 파괴된 Runner에는 네트워크 API 호출 생략
        if (stopping == null)
        {
            return;
        }

        try
        {
            await stopping.Shutdown();
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
        finally
        {
            // Shutdown 중 예외가 발생해도 별도 영속 GameObject 정리
            if (stopping != null)
            {
                Destroy(stopping.gameObject);
            }
        }
    }


    // 예외 원인 기록 후 현재 화면에서 재시도 제공
    private async Task HandleConnectionErrorAsync(Exception exception)
    {
        // 민감한 SDK 예외 원문 없이 연결 정리와 재시도 안내 전달
        await StopRunnerAsync();

        if (exception.Message == "UNAUTHORIZED")
        {
            // 만료된 계정 상태를 제거하고 Start 로그인 경로 복원
            ReturnToStart(AuthErrorMessage("UNAUTHORIZED"));
            return;
        }

        Status = CurrentScreen == Screen.Start ? "연결에 실패했습니다. 다시 시도해 주세요." :
            "로비 인증 또는 연결에 실패했습니다. 새로고침으로 다시 시도해 주세요.";
    }


    // 이전 방의 데이터와 권한 참조 제거
    private void ClearRoom()
    {
        // 이전 참가자와 방 권한 참조 및 Scene 로딩 상태를 함께 초기화
        this.players.Clear();
        this.isRoomAccepted = false;
        this.isWaitRoomSceneReady = false;
        this.isQuickGameSceneReady = false;
        this.quickMatchRoster = null;
        this.pendingQuickMatchStartTick = null;
        this.hasPublishedQuickMatchRoster = false;
        CurrentMap = null;
        CurrentBushArea = null;
        WaitRoomFloor = null;
        this.roomState = null;
        IsSceneLoading = false;
    }


    // 이전 로비 스냅샷 제거 및 재사용 UI 항목 비활성화 요청
    private void ClearSessions()
    {
        // 이전 목록 스냅샷을 비우고 재사용 UI 항목 숨김 요청
        this.sessions.Clear();
        this.occupiedRoomNames.Clear();
        this.hasSessionList = false;

        // 비표시 분류 버퍼에서도 이전 SessionInfo 참조 해제
        foreach (List<SessionInfo> group in this.groups)
        {
            if (group != null)
            {
                group.Clear();
            }
        }

        SessionListChanged?.Invoke();
    }


    // 인원별 11개 그룹을 통한 안정적인 선형 시간 목록 교체
    public void OnSessionListUpdated(NetworkRunner runner, List<SessionInfo> sessionList)
    {
        // 이전 Runner 또는 방 진입 중 수신된 오래된 목록 콜백 무시
        if (runner != this.runner || !this.acceptsLobbyUpdates)
        {
            return;
        }

        // 이전 분류 결과를 비우고 기존 버퍼 재사용
        foreach (List<SessionInfo> group in this.groups)
        {
            group.Clear();
        }

        // 참가 가능 방만 인원수에 대응하는 그룹에 수신 순서대로 추가
        this.occupiedRoomNames.Clear();
        foreach (SessionInfo session in sessionList)
        {
            if (session != null)
            {
                this.occupiedRoomNames.Add(session.Name);
            }

            if (IsJoinable(session))
            {
                this.groups[session.PlayerCount].Add(session);
            }
        }

        this.sessions.Clear();

        // 높은 인원 그룹부터 연결하여 동률 순서를 유지하는 선형 시간 목록 구성
        for (int count = MaxPlayers; count >= 0; count--)
        {
            this.sessions.AddRange(this.groups[count]);
        }

        // 수신 완료 상태와 새 전체 목록을 UI에 전달
        this.hasSessionList = true;
        Status = "KR 로비에 연결되었습니다.";
        SessionListChanged?.Invoke();
        NotifyChanged();
    }


    // 로컬 플레이어 입장 시 자신의 데이터 객체 하나만 스폰
    public void OnPlayerJoined(NetworkRunner runner, PlayerRef player)
    {
        // 현재 연결에 속하지 않는 입장 콜백 무시
        if (runner != this.runner)
        {
            return;
        }

        // 자신의 입장에서만 초기 데이터를 넣어 객체 하나를 스폰하고 PlayerRef와 연결
        if (player == runner.LocalPlayer && this.isRoomAccepted)
        {
            SpawnLocalPlayer(runner);
        }

        // 입장 결과에 맞춰 참가자 수와 시작 조건 재평가 요청
        NotifyChanged();
    }


    // 닉네임 점유와 방 생성 결과를 확인한 로컬 플레이어만 스폰
    private void SpawnLocalPlayer(NetworkRunner runner)
    {
        // 초기 씬 등록 완료 전 스폰과 이전 연결 및 중복 스폰 차단
        if (runner != this.runner || !HasNickname || !this.isRoomAccepted ||
            !this.isWaitRoomSceneReady || IsSceneLoading ||
            runner.TryGetPlayerObject(runner.LocalPlayer, out _))
        {
            return;
        }

        // 입장 식별자마다 다른 지점을 골라 동시에 들어와도 캐릭터가 겹치지 않도록 배치
        float angle = (runner.LocalPlayer.AsIndex % MaxPlayers) * (Mathf.PI * 2f / MaxPlayers);
        var spawnPosition = new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f) * WaitRoomSpawnRadius;
        SpawnLocalPlayerAt(runner, spawnPosition);
    }


    // 연결이 검증된 로컬 참가자의 네트워크 플레이어 생성
    private void SpawnLocalPlayerAt(NetworkRunner runner, Vector3 spawnPosition)
    {
        // 소유자 초기화 후 Fusion 참가자 식별자에 플레이어 객체 연결
        PlayerRef player = runner.LocalPlayer;
        PlayerRoomState state = runner.Spawn(this.playerPrefab, position: spawnPosition, onBeforeSpawned: (source, networkObject) =>
        {
            networkObject.GetComponent<PlayerRoomState>().Initialize(player);
        }, flags: NetworkSpawnFlags.DontDestroyOnLoad);
        runner.SetPlayerObject(player, state.Object);
    }


    // 퇴장 플레이어의 사전 등록 데이터 제거
    public void OnPlayerLeft(NetworkRunner runner, PlayerRef player)
    {
        // 이전 연결의 퇴장 알림이 현재 방 목록을 변경하지 않도록 차단
        if (runner != this.runner)
        {
            return;
        }

        // 퇴장 식별자의 로컬 등록을 제거하고 대기실 갱신 통지
        this.players.Remove(player);
        NotifyChanged();
    }


    // 실제 종료 사유 기록 및 예기치 않은 연결 종료 화면 복원
    public void OnShutdown(NetworkRunner runner, ShutdownReason shutdownReason)
    {
        // Photon에서 받은 실제 종료 사유를 먼저 기록
        Debug.LogWarning($"Photon ShutdownReason: {shutdownReason}", this);

        // 이미 정리된 이전 Runner의 종료 알림은 현재 상태에 미반영
        if (runner != this.runner)
        {
            return;
        }

        // 종료된 연결과 플레이어 및 목록 참조를 함께 정리
        runner.RemoveCallbacks(this);
        this.runner = null;
        this.acceptsLobbyUpdates = false;
        ClearRoom();
        ClearSessions();

        // 별도 복구 작업이 없는 예상치 못한 종료만 시작 화면의 재연결 안내로 전환
        if (!IsBusy)
        {
            ReturnToStart($"연결이 종료되었습니다. 다시 연결해 주세요. ({shutdownReason})");
            NotifyChanged();
        }

        // 게임 씬 로드 실패로 종료된 경우에도 유지된 오버레이 정리
        CompleteGameFade();
    }


    // 현재 대기실에서 게임 씬 전환에 사용할 오버레이 연결
    public void SetGameSceneFade(SceneFade sceneFade)
    {
        // WaitRoom 씬이 제공한 연출을 Fusion 씬 콜백에서 사용
        this.gameSceneFade = sceneFade;
    }


    // 게임 씬 완료 또는 연결 종료 시 전환 오버레이 해제
    private async void CompleteGameFade()
    {
        // 완료 통지가 겹쳐도 같은 오버레이는 한 번만 해제
        SceneFade sceneFade = this.gameSceneFade;
        this.gameSceneFade = null;

        if (sceneFade == null)
        {
            return;
        }

        try
        {
            await sceneFade.RevealAsync();
        }
        catch (Exception exception)
        {
            Debug.LogException(exception, this);
        }
    }


    // 게임 Scene 전환 중 입력 잠금
    public void OnSceneLoadStart(NetworkRunner runner)
    {
        // 현재 Runner의 Scene 작업만 로딩 상태에 반영
        if (runner != this.runner)
        {
            return;
        }

        // Scene 등록과 전환이 끝날 때까지 중복 입력 잠금
        IsSceneLoading = true;

        // 최초 WaitRoom 등록과 실제 게임 시작 전환 구분
        if (this.isWaitRoomSceneReady && this.roomState != null && !this.roomState.HasEnded &&
            (CurrentScreen == Screen.Room || CurrentScreen == Screen.Loading))
        {
            // 참가자 식별자를 유지하고 게임 진입 시 성장 상태 초기화
            foreach (PlayerRoomState player in this.players.Values)
            {
                if (player != null && player.Object != null && player.Object.IsValid)
                {
                    runner.MakeDontDestroyOnLoad(player.gameObject);
                }
            }

            CurrentScreen = Screen.Loading;
            Status = "게임을 시작하는 중...";

            // 참가자마다 자기 대기실 오버레이를 게임 씬 로드 동안 유지
            if (this.gameSceneFade != null)
            {
                _ = this.gameSceneFade.CoverAsync(GameLoading);
            }

            // 새 씬의 카메라와 입력 시스템이 활성화되기 전 대기실 표시 중단
            SetSceneVisible(this.waitRoomScenePath, false);
        }

        NotifyChanged();
    }


    // 게임 Scene 진입 완료 후 메뉴 숨김
    public void OnSceneLoadDone(NetworkRunner runner)
    {
        // 이전 연결의 Scene 완료 알림 무시
        if (runner != this.runner)
        {
            return;
        }

        // 로딩 잠금을 해제하고 실제 게임 Scene이 있으면 메뉴 숨김 상태로 전환
        IsSceneLoading = false;

        if (HasConfiguredGameScene && SceneManager.GetSceneByPath(this.gameScenePath).isLoaded)
        {
            // 자동 매칭은 참가 요청 검증과 씬 로드가 모두 완료된 시점에 스폰
            if (IsQuickMatchRoom)
            {
                this.isQuickGameSceneReady = true;
            }
            else
            {
                try
                {
                    InitializeGame(runner, false);
                }
                catch (Exception exception)
                {
                    RecoverGameInitialization(runner, exception.Message);
                }
            }
        }
        else if (SceneManager.GetSceneByPath(this.waitRoomScenePath).isLoaded)
        {
            // 대기실 바닥의 실제 표시 영역을 이동 경계로 연결
            WaitRoomFloor = null;

            foreach (GameObject root in SceneManager.GetSceneByPath(this.waitRoomScenePath).GetRootGameObjects())
            {
                if (root.name == "FloorGrid" && root.TryGetComponent(out SpriteRenderer floor))
                {
                    WaitRoomFloor = floor;
                    break;
                }
            }

            if (WaitRoomFloor == null || WaitRoomFloor.sprite == null)
            {
                RecoverGameInitialization(runner, "WaitRoom 씬의 FloorGrid 스프라이트 참조 누락");
                return;
            }

            // 경계와 별도로 대기실 수풀 영역 연결
            BindBushArea(SceneManager.GetSceneByPath(this.waitRoomScenePath));

            // 입장 승인과 WaitRoom 로드가 모두 완료된 참가자만 스폰
            CurrentMap = null;
            CurrentScreen = Screen.Room;
            this.isWaitRoomSceneReady = true;
            if (this.isRoomAccepted)
            {
                SpawnLocalPlayer(runner);
            }
        }

        // 최종 화면과 버튼 상태를 UI에 전달
        NotifyChanged();
    }


    // GamePlay 맵 연결과 진입 경로별 로컬 플레이어 초기화
    private void InitializeGame(NetworkRunner runner, bool spawnInGame)
    {
        // 이전 전투 공간의 맵 참조를 비운 뒤 로드된 맵 확보
        CurrentMap = null;

        foreach (GameObject root in SceneManager.GetSceneByPath(this.gameScenePath).GetRootGameObjects())
        {
            if (root.TryGetComponent(out GamePlayMap map))
            {
                CurrentMap = map;
                break;
            }
        }

        if (CurrentMap == null || !CurrentMap.enabled)
        {
            throw new InvalidOperationException("GamePlay 씬의 유효한 GamePlayMap 누락");
        }

        // 게임 맵 이동 정보와 별도로 현재 씬의 은신 영역 연결
        BindBushArea(SceneManager.GetSceneByPath(this.gameScenePath));

        // 재입장으로 생긴 PlayerRef 빈 번호를 제외한 실제 참가자 순서로 시작점 배정
        int startIndex = 0;

        foreach (PlayerRef player in runner.ActivePlayers)
        {
            if (player.RawEncoded < runner.LocalPlayer.RawEncoded)
            {
                startIndex++;
            }
        }

        // 자동 매칭 참가자는 게임 맵 시작점에서 로컬 플레이어 생성
        Vector2 startPosition = CurrentMap.GetStartPosition(startIndex);

        if (spawnInGame)
        {
            if (this.roomState == null || !this.roomState.HasQuickMatchBotPrefab)
            {
                throw new InvalidOperationException("GamePlay 씬의 빠른 매칭 봇 프리팹 참조 누락");
            }

            startPosition = CurrentMap.GetStartPosition(GetQuickMatchSlot(runner.LocalPlayer));
            SpawnLocalPlayerAt(runner, startPosition);
        }

        // 이동과 성장 초기화가 가능한 로컬 권한을 모두 확보한 뒤 경기 진입
        if (!runner.TryGetPlayerObject(runner.LocalPlayer, out NetworkObject local) ||
            local == null || !local.IsValid || !local.HasStateAuthority ||
            !local.TryGetComponent(out WaitRoomPlayerMovement movement) ||
            !local.TryGetComponent(out PlayerRoomState state))
        {
            throw new InvalidOperationException("GamePlay 로컬 플레이어 초기화 실패");
        }

        movement.TeleportForRespawn(startPosition);
        state.ResetProgress(true);

        SetSceneVisible(this.waitRoomScenePath, false);
        SetSceneVisible(this.gameScenePath, true);
        SceneManager.SetActiveScene(SceneManager.GetSceneByPath(this.gameScenePath));
        CurrentScreen = Screen.Game;
        CompleteGameFade();
        NotifyChanged();
    }


    // 게임 초기화가 실패한 참가자의 연결을 정리하고 재접속 안내
    private async void RecoverGameInitialization(NetworkRunner failedRunner, string reason)
    {
        // 이전 연결의 통지와 파괴 이후 호출 및 진행 중인 정리 작업의 재진입 차단
        if (failedRunner != this.runner || this.isDestroyed || this.isBusy)
        {
            return;
        }

        Debug.LogError(reason, this);
        this.isBusy = true;
        NotifyChanged();

        try
        {
            // 실패한 로컬 초기화로 나머지 참가자의 시작을 막지 않도록 기존 연결 종료 경로 재사용
            await StopRunnerAsync();

            if (!this.isDestroyed)
            {
                ReturnToStart("게임 초기화에 실패했습니다. 다시 연결해 주세요.");
                CompleteGameFade();
            }
        }
        catch (Exception exception)
        {
            Debug.LogException(exception, this);
        }
        finally
        {
            if (!this.isDestroyed)
            {
                EndOperation();
            }
        }
    }


    // 결과 확인 후 연결을 유지한 채 기존 대기실 표시
    public void ReturnToRoom()
    {
        // 종료된 경기의 로컬 참가자에게만 복귀 허용
        if (IsQuickMatchRoom || CurrentScreen != Screen.Game || this.roomState == null || !this.roomState.HasEnded || IsSceneLoading ||
            !this.players.TryGetValue(this.runner.LocalPlayer, out PlayerRoomState player))
        {
            return;
        }

        player.ResetProgress(false);
        CurrentScreen = Screen.Room;
        CurrentMap = null;
        SetSceneVisible(this.gameScenePath, false);
        SetSceneVisible(this.waitRoomScenePath, true);
        Scene room = SceneManager.GetSceneByPath(this.waitRoomScenePath);
        SceneManager.SetActiveScene(room);
        BindBushArea(room);
        float angle = (player.Player.AsIndex % MaxPlayers) * (Mathf.PI * 2f / MaxPlayers);
        player.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(
            new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * WaitRoomSpawnRadius);
        NotifyChanged();
    }


    // 네트워크 등록을 유지하고 현재 화면의 씬 루트만 표시
    private void SetSceneVisible(string path, bool visible)
    {
        // 방 상태는 경기 진행과 방장 승계를 위해 항상 활성 유지
        Scene scene = SceneManager.GetSceneByPath(path);

        if (!scene.isLoaded)
        {
            return;
        }

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            if (root.GetComponent<RoomGameState>() == null && root.GetComponent<SharedSession>() == null)
            {
                root.SetActive(visible);
            }
        }
    }


    // 로드된 전투 씬의 수풀 영역을 플레이어 표시와 피격 상태에 연결
    private void BindBushArea(Scene scene)
    {
        // 이전 씬의 반투명 표시를 복구한 뒤 새 영역 참조 확보
        if (CurrentBushArea != null)
        {
            CurrentBushArea.SetLocalBushConcealment(Vector2.zero, false);
        }

        CurrentBushArea = null;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            PlayerBushArea area = root.GetComponentInChildren<PlayerBushArea>();

            if (area != null && area.enabled)
            {
                CurrentBushArea = area;
                return;
            }
        }
    }


    // 연결 계층의 실패 원인 기록
    public void OnConnectFailed(NetworkRunner runner, NetAddress address, NetConnectFailedReason reason)
    {
        // 연결 계층에서 전달된 실패 사유를 문제 추적용으로 기록
        Debug.LogWarning($"Photon 연결 실패: {reason}", this);
    }


    // 전송 계층의 연결 해제 원인 기록
    public void OnDisconnectedFromServer(NetworkRunner runner, NetDisconnectReason reason)
    {
        // 전송 계층에서 전달된 해제 사유를 종료 로그와 함께 추적
        Debug.LogWarning($"Photon 연결 해제: {reason}", this);
    }


    // Fusion 필수 계약의 미사용 입력 콜백
    public void OnInput(NetworkRunner runner, NetworkInput input)
    {
    }


    // Fusion 필수 계약의 미사용 입력 누락 콜백
    public void OnInputMissing(NetworkRunner runner, PlayerRef player, NetworkInput input)
    {
    }


    // Fusion 필수 계약의 미사용 연결 완료 콜백
    public void OnConnectedToServer(NetworkRunner runner)
    {
    }


    // Shared Mode에서 미사용인 서버 연결 승인 콜백
    public void OnConnectRequest(NetworkRunner runner, NetworkRunnerCallbackArgs.ConnectRequest request, byte[] token)
    {
    }


    // Fusion 필수 계약의 미사용 사용자 메시지 콜백
#pragma warning disable CS0618
    public void OnUserSimulationMessage(NetworkRunner runner, SimulationMessagePtr message)
    {
    }

#pragma warning restore CS0618


    // Fusion 필수 계약의 미사용 인증 응답 콜백
    public void OnCustomAuthenticationResponse(NetworkRunner runner, Dictionary<string, object> data)
    {
    }


    // Shared Mode에서 미사용인 Host 이전 콜백
    public void OnHostMigration(NetworkRunner runner, HostMigrationToken token)
    {
    }


    // Fusion 필수 계약의 미사용 신뢰 전송 콜백
    public void OnReliableDataReceived(NetworkRunner runner, PlayerRef player, ReliableKey key, ReadOnlySpan<byte> data)
    {
    }


    // Fusion 필수 계약의 미사용 신뢰 전송 진행 콜백
    public void OnReliableDataProgress(NetworkRunner runner, PlayerRef player, ReliableKey key, float progress)
    {
    }


    // Fusion 필수 계약의 미사용 관심 영역 진입 콜백
    public void OnObjectEnterAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player)
    {
    }


    // Fusion 필수 계약의 미사용 관심 영역 이탈 콜백
    public void OnObjectExitAOI(NetworkRunner runner, NetworkObject obj, PlayerRef player)
    {
    }
}
