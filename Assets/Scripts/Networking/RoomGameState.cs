using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// Master Client 권한을 이어받는 빠른 매칭 경기의 시작과 종료 상태 관리
/// </summary>
public sealed class RoomGameState : NetworkBehaviour, IStateAuthorityChanged
{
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

    // 확정한 빈 슬롯과 해당 슬롯에서 생성한 경기 참가자
    private const int AllQuickMatchSlots = (1 << SharedSession.MaxPlayers) - 1;
    [SerializeField] private PlayerRoomState quickMatchBotPrefab;
    [Networked] private int QuickMatchBotSlots { get; set; }
    [Networked, Capacity(SharedSession.MaxPlayers)]
    private NetworkArray<NetworkId> QuickMatchBots => default;
    [Networked] internal int QuickMatchBotCount { get; private set; }
    private readonly List<PlayerRoomState> spawnedPlayers = new(SharedSession.MaxPlayers);
    internal bool HasQuickMatchBotPrefab => this.quickMatchBotPrefab != null &&
        this.quickMatchBotPrefab.TryGetComponent<QuickMatchBotBrain>(out _);

    // 경기 진행 여부와 남은 시간 조회
    public bool IsMatchRunning => IsStarting && MatchTimer.IsRunning && !MatchTimer.Expired(Runner) && !HasEnded;
    public int RemainingSeconds => MatchTimer.IsRunning ? Mathf.Clamp(Mathf.FloorToInt(MatchTimer.RemainingTime(Runner) ?? 0f), 0, (int)MatchDuration - 1) : (int)MatchDuration - 1;

    // 로컬 세션 참조
    private SharedSession session;


    // Scene에 배치된 유일한 방 상태 객체 등록
    public override void Spawned()
    {
        // 현재 로컬 세션을 확보한 뒤 Scene의 경기 상태 객체로 등록
        this.session = SharedSession.Instance;

        if (this.session != null)
        {
            this.session.RegisterRoom(this);
        }
    }


    // 새 Master Client로의 State Authority 이전 통지
    public void StateAuthorityChanged()
    {
        // 이전받은 State Authority 기준의 화면 상태 재평가 요청
        OnRoomChanged();
    }


    // 마스터 권한의 경기 시작과 종료 시점 확정
    public override void FixedUpdateNetwork()
    {
        // Fusion이 승계시킨 현재 마스터에서만 경기 상태 변경
        if (this.session == null || this.session.RoomState != this ||
            !Object.HasStateAuthority || !Runner.IsSharedModeMasterClient)
        {
            return;
        }

        // 참가자 전원 초기화 이후 경기 시작 틱 확정
        if (!HasEnded && !MatchTimer.IsRunning)
        {
            TryBeginMatch();
        }

        if (!HasEnded && MatchTimer.Expired(Runner))
        {
            CaptureResults();
        }
    }


    // 준비가 끝난 참가자의 슬롯을 확정하고 AI 생성 후 경기 시작
    private void TryBeginMatch()
    {
        // 맵 준비 전 생성과 권한 승계 직후의 초기화 재진입 대기
        if (this.session.CurrentMap == null || !HasQuickMatchBotPrefab)
        {
            return;
        }

        // 시작 명단은 한 번 확정한 뒤 권한 승계에도 유지
        if (!IsStarting)
        {
            if (!AllPlayersInGame(out int occupiedSlots))
            {
                return;
            }

            QuickMatchBotSlots = AllQuickMatchSlots & ~occupiedSlots;
            IsStarting = true;
        }

        // 생성이 진행 중인 경우 슬롯 식별자를 다음 틱에도 보존
        if (!EnsureQuickMatchBots())
        {
            return;
        }

        MatchTimer = TickTimer.CreateFromSeconds(Runner, MatchDuration);
    }


    // 비어 있는 확정 슬롯마다 마스터 권한을 따르는 참가자 생성
    private bool EnsureQuickMatchBots()
    {
        // 동기화된 객체 ID가 있는 슬롯은 복제가 늦어도 중복 스폰 방지
        int count = 0;
        var bots = QuickMatchBots;
        this.spawnedPlayers.Clear();
        Runner.GetAllBehaviours(this.spawnedPlayers);

        // 오브젝트가 슬롯 배열보다 먼저 복제된 승계 시점에 식별자 복원
        foreach (PlayerRoomState player in this.spawnedPlayers)
        {
            if (player != null && player.IsBot && player.BotSlot < SharedSession.MaxPlayers && bots[player.BotSlot] == default)
            {
                bots.Set(player.BotSlot, player.Object.Id);
            }
        }

        for (int slot = 0; slot < SharedSession.MaxPlayers; slot++)
        {
            if ((QuickMatchBotSlots & (1 << slot)) == 0)
            {
                continue;
            }

            count++;

            if (bots[slot] != default)
            {
                continue;
            }

            int botSlot = slot;
            int displayNumber = count;
            Vector2 position = this.session.CurrentMap.GetStartPosition(botSlot);
            PlayerRoomState bot = Runner.Spawn(this.quickMatchBotPrefab, position: position,
                onBeforeSpawned: (runner, networkObject) =>
                    networkObject.GetComponent<PlayerRoomState>().InitializeBot(botSlot, displayNumber),
                flags: NetworkSpawnFlags.DontDestroyOnLoad);

            if (bot == null)
            {
                return false;
            }

            // 실제 캐릭터의 체력과 성장 및 탄약 초기화 후 슬롯에 기록
            bot.ResetProgress(true);
            bots.Set(slot, bot.Object.Id);
        }

        QuickMatchBotCount = count;
        return true;
    }


    // 순위표와 종료 결과에서 슬롯에 속한 참가자 조회
    internal PlayerRoomState GetQuickMatchBot(int slot)
    {
        // 슬롯의 복제 객체가 아직 준비되지 않았을 때 조회 유보
        if (QuickMatchBots[slot] != default &&
            Runner.TryFindObject(QuickMatchBots[slot], out NetworkObject bot) &&
            bot.TryGetComponent(out PlayerRoomState player) && player.IsBot && player.BotSlot == slot)
        {
            return player;
        }

        return null;
    }


    // 확정 명단에 속한 참가자 전원의 경기 진입 여부 조회
    private bool AllPlayersInGame(out int occupiedSlots)
    {
        // 아직 복제되지 않은 플레이어의 완료 오판 방지
        int humanCount = 0;
        occupiedSlots = 0;

        foreach (PlayerRef id in Runner.ActivePlayers)
        {
            // 명단 확정 이후 입장자와 이미 퇴장한 참가자 제외
            int slot = this.session.GetQuickMatchSlot(id);

            if (slot < 0 || !Runner.IsPlayerCommitted(id))
            {
                continue;
            }

            if (!this.session.Players.TryGetValue(id, out PlayerRoomState player) ||
                player == null || !player.IsInGame)
            {
                return false;
            }

            humanCount++;
            occupiedSlots |= 1 << slot;
        }

        return humanCount > 0;
    }


    // 종료 틱의 참가자 정보와 전투 기록을 결과 원본으로 고정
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

            results.Set(count++, player.CreateMatchResult());
        }

        // 실제 전투 참가자의 획득 점수를 같은 결과에 보존
        for (int slot = 0; slot < SharedSession.MaxPlayers && count < SharedSession.MaxPlayers; slot++)
        {
            PlayerRoomState bot = GetQuickMatchBot(slot);

            if (bot != null)
            {
                results.Set(count++, bot.CreateMatchResult());
            }
        }

        ResultCount = count;
        HasEnded = true;
        OnRoomChanged();
    }


    // 시작 상태와 권한 변경을 로컬 UI에 전달
    private void OnRoomChanged()
    {
        // 현재 경기에 등록된 상태 객체의 변경만 세션에 전달
        if (this.session != null && this.session.RoomState == this)
        {
            this.session.NotifyChanged();
        }
    }
}

/// <summary>
/// 경기 종료 시 참가자 식별 정보와 외형 및 전투 기록 스냅샷
/// </summary>
public struct MatchResult : INetworkStruct
{
    // 결과 표시용 확정 데이터
    public PlayerRef Player;
    public NetworkString<_32> Nickname;
    public int Score;
    public int Kills;
    public int Deaths;

    // 시상대에 표시할 도감의 도형과 표정 순서
    public int ShapeIndex;
    public int ExpressionIndex;
}
