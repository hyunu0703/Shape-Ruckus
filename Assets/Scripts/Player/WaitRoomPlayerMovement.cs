using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// WaitRoom 로컬 입력 처리와 도형 캐릭터 위치 동기화 및 명중 검증용 최근 위치 기록
/// </summary>
public sealed class WaitRoomPlayerMovement : NetworkBehaviour
{
    // 플레이어 상태와 분리된 외형
    [SerializeField] private SpriteRenderer appearance;

    // 방에 속한 플레이어 위치와 로컬 및 원격 렌더링 보간 참조
    [Networked]
    private Vector2 Position { get; set; }
    [Networked]
    private int TeleportRevision { get; set; }
    private Vector2 previousTickPosition;
    private PropertyReader<int> teleportReader;
    private WaitRoomPlayerHealth health;
    private PlayerRoomState player;
    private PropertyReader<Vector2> positionReader;
    private SharedSession session;

    // 원격 보간에 사용할 마지막 표시 좌표와 생명 구간 및 보간 시점
    private Vector2 lastRenderedPosition;
    private int renderedTeleportRevision;
    private double lastInterpolationTick;
    private bool hasRenderedRemotePosition;

    // 빠른 매칭 봇의 이동 판단 입력
    private QuickMatchBotBrain botBrain;

    // 전투 조건에 사용할 렌더 보간 이전의 네트워크 위치
    internal Vector2 CombatPosition => Position;

    // 경험치 획득 판정에서 반복 컴포넌트 조회 없이 사용할 같은 캐릭터의 플레이어 상태
    internal PlayerRoomState Player => this.player;

    // 키보드와 터치 이동 입력
    private Vector2 moveInput;
    private Vector2 touchMoveInput;

    // 상태 권한의 생존 신호가 지연된 캐릭터 표시 투명도
    private const float FrozenAlphaScale = 0.35f;
    private float baseAlpha = 1f;

    // 본인 은신 상태를 표시할 몸체 투명도와 수풀 표시 복구 참조
    internal const float ConcealedAlphaScale = 0.45f;
    private PlayerBushArea localBushArea;

    // 원격 발사자의 명중 검증에 사용할 상태 권한의 최근 틱 위치 기록
    private const float PositionHistoryDuration = 0.6f;
    private Vector2[] positionHistory;
    private int historyCount;
    private int historyNext;
    private int lastHistoryTick;


    // 외형에 필요한 프리팹 참조 확인
    private void Awake()
    {
        // 같은 도형의 사망 상태와 증강 선택 상태 참조
        this.health = GetComponent<WaitRoomPlayerHealth>();
        TryGetComponent(out this.botBrain);

        // 외형을 표시할 컴포넌트가 누락된 프리팹의 설정 오류 기록
        if (!TryGetComponent(out this.player) || this.appearance == null || this.health == null)
        {
            Debug.LogError("WaitRoomPlayerMovement의 플레이어 상태, 스프라이트 또는 체력 참조 누락", this);
            return;
        }

        // 멈춤 표시 후 복구할 원래 투명도 보관
        this.baseAlpha = this.appearance.color.a;
    }


    // 현재 방의 스폰 위치에서 네트워크 좌표 초기화
    public override void Spawned()
    {
        // 현재 세션과 스냅샷 속성 읽기 참조 보관
        this.session = SharedSession.Instance;
        this.positionReader = GetPropertyReader<Vector2>(nameof(Position));
        this.teleportReader = GetPropertyReader<int>(nameof(TeleportRevision));

        // 로컬 권한만 SharedSession이 정한 스폰 위치 기록
        if (Object.HasStateAuthority)
        {
            Position = transform.position;
        }

        // 첫 화면에서 원점으로 보간되지 않도록 현재 스폰 좌표 저장
        this.previousTickPosition = Position;
        this.lastRenderedPosition = Position;
        this.renderedTeleportRevision = TeleportRevision;
        this.lastInterpolationTick = double.NegativeInfinity;
        this.hasRenderedRemotePosition = false;

        // 틱 간격에 맞춘 고정 크기 위치 기록 버퍼 준비
        this.positionHistory = new Vector2[Mathf.Max(1, Mathf.CeilToInt(PositionHistoryDuration / Runner.DeltaTime))];
        this.historyCount = 0;
        this.historyNext = 0;
    }


    // 틱 직전에 로컬 조이스틱과 WASD 방향을 읽어 같은 프레임 입력을 즉시 반영
    private void ReadLocalMoveInput()
    {
        // 다른 참가자와 비활성 입력에서 이전 방향이 남지 않도록 초기화
        Keyboard keyboard = Keyboard.current;

        if (!CanMove())
        {
            this.moveInput = Vector2.zero;
            return;
        }

        // 조이스틱 입력 우선 적용 및 키보드가 없는 환경 지원
        if (this.touchMoveInput != Vector2.zero || keyboard == null)
        {
            this.moveInput = this.touchMoveInput;
            return;
        }

        // 반대 키 입력은 상쇄하고 대각선에서도 같은 속도 유지
        var direction = new Vector2(
            (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0),
            (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0));
        this.moveInput = Vector2.ClampMagnitude(direction, 1f);
    }


    // 로컬 터치 컨트롤에서 계산한 이동 방향 보관
    internal void SetTouchMoveInput(Vector2 direction)
    {
        // 다음 입력 프레임에 사용할 조이스틱 방향 저장
        this.touchMoveInput = direction;
    }


    // 입력 프레임에서 보관한 방향으로 Fusion 틱의 방 좌표 이동
    public override void FixedUpdateNetwork()
    {
        // 원격 참가자의 표시 좌표는 수신 스냅샷만 사용
        if (!Object.HasStateAuthority)
        {
            return;
        }

        // 정지한 틱에도 보간 시작점을 갱신해 마지막 이동 구간 반복 방지
        this.previousTickPosition = Position;

        // 봇의 증강 선택과 행동 평가를 공통 이동 조건 확인 전에 실행하고 사람은 현재 프레임 입력 사용
        if (this.botBrain != null)
        {
            this.moveInput = this.botBrain.ReadMovement(this.session, this.appearance.bounds.extents);
        }
        else
        {
            ReadLocalMoveInput();
        }

        if (CanMove())
        {
            // 현재 레벨의 이동 속도에 상한을 적용한 증강 보너스와 둔화를 차례로 반영
            float multiplier = (1f + this.player.Augments.GetMovementBonus(Runner.SimulationTime)) * this.health.SlowMultiplier;
            Vector2 displacement = this.moveInput * (this.player.GetBaseMoveSpeed() * multiplier * Runner.DeltaTime);
            GamePlayMap map = this.session.CurrentMap;

            // 맵 연결 전 이동을 막고 게임 맵 충돌에 플레이어 크기를 반영한 이동 제한 적용
            if (map != null)
            {
                Position = map.ResolveMovement(Position, displacement, this.appearance.bounds.extents);
            }
        }

        RecordPosition();
    }


    // 이번 틱의 확정 위치를 원형 버퍼에 저장
    private void RecordPosition()
    {
        // 권한 재획득 등으로 틱이 끊기면 이전 구간과 섞이지 않도록 기록 재시작
        int tick = Runner.Tick.Raw;

        if (this.historyCount > 0 && tick - this.lastHistoryTick > 1)
        {
            this.historyCount = 0;
            this.historyNext = 0;
        }

        // 가장 오래된 기록을 덮어쓰며 최근 구간만 유지
        this.positionHistory[this.historyNext] = Position;
        this.historyNext = (this.historyNext + 1) % this.positionHistory.Length;
        this.historyCount = Mathf.Min(this.historyCount + 1, this.positionHistory.Length);
        this.lastHistoryTick = tick;
    }


    // 원격 발사자가 본 위치가 최근 기록 구간 안의 실제 위치와 가까운지 확인
    internal bool IsNearRecentPosition(Vector2 point, float tolerance)
    {
        // 기록이 검증 구간을 다 채우기 전에는 판단 근거가 부족하므로 명중 허용
        if (this.positionHistory == null || this.historyCount < this.positionHistory.Length)
        {
            return true;
        }

        // 기록된 틱 위치 중 하나라도 허용 거리 안이면 지연 범위 내 명중으로 인정
        float limit = tolerance * tolerance;

        for (int index = 0; index < this.historyCount; index++)
        {
            if ((this.positionHistory[index] - point).sqrMagnitude <= limit)
            {
                return true;
            }
        }

        return false;
    }


    // 현재 WaitRoom과 로컬 상태 권한 및 증강 선택 입력 잠금 확인
    private bool CanMove()
    {
        // 스폰 완료 전에 Runner와 네트워크 속성 접근 차단
        return Object != null && Object.IsValid && Object.HasStateAuthority &&
            this.player != null && (this.player.IsLocalHuman || this.player.IsBot) && this.session != null &&
            this.session.IsCombatActive && !this.session.IsBusy &&
            !this.session.IsSceneLoading && this.health != null && !this.health.IsDead && !this.health.IsStunned &&
            !this.player.BlocksCombatInput;
    }


    // 경험치 충돌에 사용할 살아 있는 플레이어의 네트워크 위치와 범위 제공
    internal bool TryGetPickupBounds(out Vector2 center, out Vector2 extents)
    {
        // 유효한 대기실 캐릭터만 경험치 획득 후보에 포함
        center = default;
        extents = default;

        if (this.appearance == null || this.health == null || !this.health.IsInWaitRoom || this.health.IsDead)
        {
            return false;
        }

        // 렌더 프레임 보간 위치를 네트워크 틱 위치로 교체
        Bounds bounds = this.appearance.bounds;
        center = Position + (Vector2)(bounds.center - transform.position);
        extents = bounds.extents;
        return true;
    }


    // 상태 권한의 부활 위치를 보간 없이 적용
    internal void TeleportForRespawn(Vector2 position)
    {
        // 원격 스냅샷의 위치 불연속 표시와 이전 입력 제거
        Position = position;
        this.previousTickPosition = position;
        this.moveInput = Vector2.zero;
        this.touchMoveInput = Vector2.zero;
        transform.position = new Vector3(position.x, position.y, transform.position.z);
        TeleportRevision++;

        // 부활 전 위치 기록으로 새 위치의 명중이 거부되지 않도록 기록 재시작
        this.historyCount = 0;
        this.historyNext = 0;
    }


    // 렌더 프레임마다 로컬 틱 또는 원격 스냅샷 사이 위치 표시
    public override void Render()
    {
        // WaitRoom을 벗어날 때 게임 씬에 대기실 외형이 남지 않도록 숨김
        if (this.appearance == null || this.health == null)
        {
            return;
        }

        bool isInWaitRoom = this.session != null && this.session.IsCombatActive && this.health.IsInWaitRoom &&
            (this.player.IsInGame == (this.session.CurrentScreen == SharedSession.Screen.Game));
        bool isLocalConcealed = this.player.IsLocalHuman && this.health.IsConcealedInBush;

        // 본인 화면에서만 현재 수풀을 흐리게 표시하고 맵 전환 시 이전 표시 복구
        if (this.player.IsLocalHuman)
        {
            PlayerBushArea map = this.session != null ? this.session.CurrentBushArea : null;

            if (this.localBushArea != null && this.localBushArea != map)
            {
                this.localBushArea.SetLocalBushConcealment(Vector2.zero, false);
            }

            this.localBushArea = map;

            if (this.localBushArea != null)
            {
                this.localBushArea.SetLocalBushConcealment(Position, isLocalConcealed);
            }
        }

        // 확정 사망과 이 화면에서 처치를 예측한 대상의 몸체 숨김
        this.appearance.enabled = isInWaitRoom && this.health != null && !this.health.IsDead && !this.health.IsPredictedDead;

        if (!this.appearance.enabled)
        {
            return;
        }

        // 은신 중에도 위치 보간과 피격 범위를 유지하고 몸체 렌더링만 중단
        this.appearance.enabled = !this.health.IsHiddenInBush;

        // 본인 은신은 반투명으로 표시하고 원격 멈춤 표시는 기존 배율 유지
        Color color = this.appearance.color;
        float alphaScale = isLocalConcealed ? ConcealedAlphaScale : this.health.IsFrozen ? FrozenAlphaScale : 1f;
        color.a = this.baseAlpha * alphaScale;
        this.appearance.color = color;

        Vector2 position = this.lastRenderedPosition;
        int teleportRevision = TeleportRevision;

        if (Object.HasStateAuthority)
        {
            // 로컬 입력 지연을 줄이기 위해 마지막 이동량만큼 앞서 표시
            position = Position;

            // 이동 입력이 없으면 멈춘 위치를 넘어서 그리지 않도록 최신 위치 그대로 사용
            if (this.moveInput != Vector2.zero)
            {
                position = Position + (Position - this.previousTickPosition) * Runner.LocalAlpha;
            }

            // 권한을 넘긴 첫 프레임에 이 화면 좌표부터 이어 가도록 원격 보간 기록 초기화
            this.renderedTeleportRevision = teleportRevision;
            this.lastInterpolationTick = double.NegativeInfinity;
            this.hasRenderedRemotePosition = false;
        }
        else
        {
            // 새 부활 구간의 최신 좌표를 한 번 표시하고 이전 시점 폐기
            if (teleportRevision != this.renderedTeleportRevision)
            {
                position = Position;
                this.renderedTeleportRevision = teleportRevision;
                this.lastInterpolationTick = double.NegativeInfinity;
            }
            else if (this.hasRenderedRemotePosition && TryGetSnapshotsBuffers(out var from, out var to, out float alpha))
            {
                // 양쪽 스냅샷의 부활 번호와 alpha가 반영된 틱 시점을 확인해 이전 화면으로 되감기는 현상 차단
                int fromRevision = this.teleportReader.Read(from);
                int toRevision = this.teleportReader.Read(to);
                double interpolationTick = from.Tick.Raw + ((double)to.Tick.Raw - from.Tick.Raw) * alpha;

                if (fromRevision == this.renderedTeleportRevision && toRevision == this.renderedTeleportRevision &&
                    interpolationTick >= this.lastInterpolationTick)
                {
                    position = Vector2.Lerp(this.positionReader.Read(from), this.positionReader.Read(to), alpha);
                    this.lastInterpolationTick = interpolationTick;
                }
            }

            // 최초 스폰과 권한 전환 직후에는 저장한 좌표 유지
            this.hasRenderedRemotePosition = true;
        }

        // 다음 프레임의 원격 보간 실패나 권한 전환에 대비해 표시 좌표 보관
        this.lastRenderedPosition = position;
        transform.position = new Vector3(position.x, position.y, transform.position.z);
    }


    // 플레이어 비활성화 시 본인 화면의 수풀 표시 복구
    private void OnDisable()
    {
        // 네트워크 객체 해제 후에도 저장한 맵 참조만으로 표시 정리
        if (this.localBushArea != null)
        {
            this.localBushArea.SetLocalBushConcealment(Vector2.zero, false);
            this.localBushArea = null;
        }
    }
}
