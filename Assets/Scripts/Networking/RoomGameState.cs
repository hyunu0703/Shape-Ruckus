using System;
using Fusion;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// Master Client 권한을 이어받는 방 전체 시작 상태와 Scene 전환 관리
/// </summary>
public sealed class RoomGameState : NetworkBehaviour, IStateAuthorityChanged
{
    // GamePlay에 배치된 자동 매칭 전용 상태 객체 여부
    [SerializeField] private bool startsInGame;

    // 방 전체 게임 시작 상태 동기화
    [Networked, OnChangedRender(nameof(OnRoomChanged))]
    public NetworkBool IsStarting { get; private set; }

    // 권한 승계 후에도 유지되는 경기 종료 시각과 확정 결과
    private const float MatchDuration = 300f;
    [Networked] private TickTimer MatchTimer { get; set; }
    [Networked] public NetworkBool HasEnded { get; private set; }
    [Networked] public int ResultCount { get; private set; }
    [Networked, Capacity(SharedSession.MaxPlayers)]
    public NetworkArray<MatchResult> Results => default;
    // 빠른 매칭에서 비어 있는 시작점과 실제 생성된 AI 수
    private const int AllQuickMatchSlots = (1 << SharedSession.MaxPlayers) - 1;
    [Networked] private int QuickMatchBotSlots { get; set; }
    [Networked] internal int QuickMatchBotCount { get; private set; }
    private bool hasShownQuickMatchBots;
    private bool isUnloading;
    public bool IsMatchRunning => IsStarting && MatchTimer.IsRunning && !MatchTimer.Expired(Runner) && !HasEnded;
    public int RemainingSeconds => MatchTimer.IsRunning ? Mathf.Clamp(Mathf.FloorToInt(MatchTimer.RemainingTime(Runner) ?? 0f), 0, (int)MatchDuration - 1) : (int)MatchDuration - 1;

    // 로컬 세션 참조
    private SharedSession session;

    // SetMasterClient 요청이 반영되기 전 같은 대상에게 중복 요청 방지
    private PlayerRef requestedMaster;
    private PlayerRef renderedMaster;
    private bool renderedMasterSettled;

    // Fusion이 임시로 지정한 방장의 승계가 끝난 뒤에만 준비와 시작 허용
    public bool IsMasterSettled => Runner != null && Runner.IsRunning &&
        Runner.GetMasterClient() != PlayerRef.None && Runner.GetMasterClient() == GetNextMaster();

    // 게임 씬 등록 여부와 방장 권한 및 플레이어 준비 조건 조회
    public bool CanStart => !this.startsInGame && this.session != null &&
        this.session.HasConfiguredGameScene &&
        Object != null &&
        Object.IsValid &&
        Object.HasStateAuthority &&
        Runner.IsSharedModeMasterClient &&
        IsMasterSettled &&
        !IsStarting &&
        this.session.CurrentScreen == SharedSession.Screen.Room &&
        !this.session.IsBusy &&
        !this.session.IsSceneLoading &&
        this.session.AreAllPlayersReady();


    // Scene에 배치된 유일한 방 상태 객체 등록
    public override void Spawned()
    {
        // 현재 로컬 세션을 확보한 뒤 Scene의 방 전체 상태 객체로 등록
        this.session = SharedSession.Instance;

        if (this.session != null && this.startsInGame == this.session.IsQuickMatchRoom)
        {
            this.session.RegisterRoom(this);
        }
    }


    // 새 Master Client로의 State Authority 이전 통지
    public void StateAuthorityChanged()
    {
        this.requestedMaster = PlayerRef.None;
        // 이전받은 State Authority를 기준으로 방장 표시와 시작 버튼 재평가 요청
        OnRoomChanged();
    }


    // 콜백과 권한 이전의 도착 순서에 관계없이 현재 방장이 최종 승계를 완료
    public override void FixedUpdateNetwork()
    {
        if (this.session == null || this.session.RoomState != this ||
            !Object.HasStateAuthority || !Runner.IsSharedModeMasterClient)
        {
            return;
        }

        // 직접 진입과 수동 시작 모두 전원 플레이어 초기화 이후 경기 시작 틱 확정
        if ((this.startsInGame || IsStarting) && !HasEnded && !MatchTimer.IsRunning &&
            AllPlayersInGame(true, out int humanCount, out int occupiedSlots))
        {
            // 경기 시작 직전까지 반영된 실제 인원을 기준으로 AI 슬롯 확정
            if (this.startsInGame)
            {
                QuickMatchBotCount = SharedSession.MaxPlayers - humanCount;
                QuickMatchBotSlots = AllQuickMatchSlots & ~occupiedSlots;
            }

            IsStarting = true;
            MatchTimer = TickTimer.CreateFromSeconds(Runner, MatchDuration);
        }

        if (!HasEnded && MatchTimer.Expired(Runner))
        {
            CaptureResults();
        }

        // 빠른 매칭은 Fusion의 마스터 승계를 그대로 사용
        if (this.startsInGame)
        {
            return;
        }

        if (IsStarting && HasEnded && !this.isUnloading && AllPlayersInGame(false, out _, out _))
        {
            FinishReturn();
        }

        PlayerRef next = GetNextMaster();
        if (next == PlayerRef.None || next == Runner.LocalPlayer)
        {
            this.requestedMaster = PlayerRef.None;
            return;
        }

        if (this.requestedMaster != next)
        {
            Runner.SetMasterClient(next);
            this.requestedMaster = next;
        }
    }


    // Fusion의 방장 지정과 객체 권한 변경이 서로 다른 시점에 도착해도 UI 갱신
    public override void Render()
    {
        // 수동 방에 함께 로드된 GamePlay 상태는 화면 갱신에서 제외
        if (this.session == null || this.session.RoomState != this)
        {
            return;
        }

        // 새 마스터도 보존된 슬롯을 읽고 씬마다 표시 객체를 한 번만 생성
        if (this.startsInGame && IsStarting && !this.hasShownQuickMatchBots && this.session.CurrentMap != null)
        {
            this.hasShownQuickMatchBots = true;

            if (QuickMatchBotCount > 0)
            {
                this.session.ShowQuickMatchBots(QuickMatchBotSlots);
            }
        }

        PlayerRef master = Runner.GetMasterClient();
        bool settled = IsMasterSettled;
        if (this.renderedMaster != master || this.renderedMasterSettled != settled)
        {
            this.renderedMaster = master;
            this.renderedMasterSettled = settled;
            OnRoomChanged();
        }
    }


    // Fusion 2의 재사용되지 않는 PlayerRef는 실제 입장 순서이며 UI 정렬과 무관
    private PlayerRef GetNextMaster()
    {
        PlayerRef next = PlayerRef.None;
        foreach (PlayerRef player in Runner.ActivePlayers)
        {
            if (next == PlayerRef.None || player.RawEncoded < next.RawEncoded)
            {
                next = player;
            }
        }

        return next;
    }


    // 네트워크 권한과 준비 조건 재검증 후 동기화 Scene 전환
    public async void TryStartGame(string gameScenePath)
    {
        // UI 버튼 상태와 별도로 방장 권한과 전원 준비 및 중복 시작 조건 재검사
        if (!CanStart)
        {
            return;
        }

        // 등록된 게임 Scene 경로를 Fusion 로딩에 필요한 빌드 인덱스로 변환
        int gameIndex = SceneUtility.GetBuildIndexByScenePath(gameScenePath);

        if (gameIndex < 0)
        {
            Debug.LogError("Build Profile의 게임 Scene 누락", this);
            return;
        }

        NetworkRunner runner = Runner;

        // 시작 상태 변경부터 Scene 요청까지 동일한 실패 복구 경계로 처리
        try
        {
            // 현재 참가자의 시작 상태를 잠그고 추가 참가와 로비 노출 차단
            MatchTimer = TickTimer.None;
            HasEnded = false;
            ResultCount = 0;
            IsStarting = true;
            runner.SessionInfo.IsOpen = false;
            runner.SessionInfo.IsVisible = false;
            OnRoomChanged();
            await runner.LoadScene(SceneRef.FromIndex(gameIndex), LoadSceneMode.Additive);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);

            // 전환 실패 시 불완전한 방 재개 대신 연결 종료 후 재시도 제공
            if (runner != null && !runner.IsShutdown)
            {
                // async void 경계 밖으로 종료 실패 예외가 전파되지 않도록 기록
                try
                {
                    await runner.Shutdown();
                }
                catch (Exception shutdownException)
                {
                    Debug.LogException(shutdownException);
                }
            }
        }
    }


    // 현재 참가자 전원의 경기 진입 또는 결과 확인 완료 여부 조회
    private bool AllPlayersInGame(bool expected, out int humanCount, out int occupiedSlots)
    {
        // 아직 복제되지 않은 플레이어의 완료 오판 방지
        humanCount = 0;
        occupiedSlots = 0;

        foreach (PlayerRef id in Runner.ActivePlayers)
        {
            // 빠른 매칭의 명단 확정 이후 입장자와 이미 퇴장한 참가자 제외
            int slot = this.startsInGame ? this.session.GetQuickMatchSlot(id) : -1;

            if (this.startsInGame && (slot < 0 || !Runner.IsPlayerCommitted(id)))
            {
                continue;
            }

            if (!this.session.Players.TryGetValue(id, out PlayerRoomState player) ||
                player == null || player.IsInGame != expected)
            {
                return false;
            }

            humanCount++;

            if (this.startsInGame)
            {
                occupiedSlots |= 1 << slot;
            }
        }

        return humanCount > 0;
    }


    // 종료 틱의 닉네임과 누적 점수를 결과 원본으로 고정
    private void CaptureResults()
    {
        // 결과 확인 중 퇴장과 초기화가 발생해도 점수 보존
        int count = 0;
        var results = Results;

        foreach (PlayerRoomState player in this.session.Players.Values)
        {
            if (player == null || !player.IsInGame || count >= SharedSession.MaxPlayers)
            {
                continue;
            }

            results.Set(count++, new MatchResult { Player = player.Player, Nickname = player.Nickname, Score = player.Score });
        }

        // 전투 입력이 없는 AI 슬롯도 경기 결과에 참가자로 표시
        for (int index = 0; index < QuickMatchBotCount && count < SharedSession.MaxPlayers; index++)
        {
            results.Set(count++, new MatchResult { Nickname = $"AI {index + 1:00}" });
        }

        ResultCount = count;
        HasEnded = true;
        OnRoomChanged();
    }


    // 전원 결과 확인 후 게임 씬만 해제하고 같은 방 재개
    private async void FinishReturn()
    {
        // 중복 씬 해제 방지
        this.isUnloading = true;

        try
        {
            int index = SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/GamePlay.unity");
            await Runner.UnloadScene(SceneRef.FromIndex(index));

            if (Object != null && Object.IsValid && Object.HasStateAuthority)
            {
                MatchTimer = TickTimer.None;
                IsStarting = false;
                Runner.SessionInfo.IsOpen = true;
                Runner.SessionInfo.IsVisible = true;
                OnRoomChanged();
            }
        }
        catch (Exception exception)
        {
            // 실패한 씬 상태에서 재시작 차단
            Debug.LogException(exception, this);
        }
        finally
        {
            this.isUnloading = false;
        }
    }


    // 시작 상태와 권한 변경을 로컬 UI에 전달
    private void OnRoomChanged()
    {
        // 복제 상태와 권한 변경을 세션에 전달하여 화면 전환과 입력 잠금 갱신
        if (this.session != null && this.session.RoomState == this)
        {
            this.session.NotifyRoomChanged();
        }
    }
}

/// <summary>
/// 경기 종료 시 참가자 식별자와 닉네임 및 점수 스냅샷
/// </summary>
public struct MatchResult : INetworkStruct
{
    // 결과 표시용 확정 데이터
    public PlayerRef Player;
    public NetworkString<_32> Nickname;
    public int Score;
}
