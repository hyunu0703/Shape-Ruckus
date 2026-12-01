using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 대기실 피격 대상의 체력과 회복 및 피해 통지 관리
/// </summary>
public sealed class WaitRoomPlayerHealth : NetworkBehaviour
{
    // 시작 최대 체력과 피격 범위의 기준 스프라이트
    [Min(1)]
    [SerializeField] private int maxHealth = 1000;
    [SerializeField] private SpriteRenderer appearance;
    [SerializeField] private bool regeneratesHealth;

    // 플레이어 부활 처리와 씬 허수아비의 부활 위치 참조
    [SerializeField] private Transform respawnPoint;
    private const float RespawnDelay = 5f;
    private const float InvulnerabilityDuration = 2f;
    private WaitRoomPlayerMovement movement;
    private Vector2 initialPosition;
    private readonly List<WaitRoomPlayerHealth> respawnSources = new();

    // 플레이어의 무피격 대기와 허수아비의 주기 회복
    private const float RecoveryDelay = 3f;
    private const float RecoveryInterval = 0.5f;
    private const float RecoveryFraction = 0.05f;
    private const float DummyRecoveryFraction = 0.2f;

    // 상태 권한의 생존 신호 주기와 브라우저 백그라운드 등으로 멈춘 것으로 보는 기준
    private const float HeartbeatInterval = 0.5f;
    private const double FrozenTimeout = 2.0;
    private int observedHeartbeat;
    private double heartbeatReceivedAt;

    // 최대 및 현재 체력과 대기실 참가 상태
    [Networked]
    internal int MaxHealth { get; private set; }
    [Networked]
    public int CurrentHealth { get; private set; }
    [Networked]
    private int HealthRevision { get; set; }
    [Networked]
    private TickTimer RecoveryTimer { get; set; }
    [Networked]
    private LifeState State { get; set; }
    [Networked]
    private TickTimer StateTimer { get; set; }
    [Networked]
    internal int DamageWindow { get; private set; }
    [Networked]
    private int HeartbeatTick { get; set; }
    private SharedSession session;
    private const int RecentHitCapacity = 256;
    private readonly HashSet<(NetworkBehaviourId Shooter, int Shot)> recentHits = new();
    private readonly Queue<(NetworkBehaviourId Shooter, int Shot)> hitOrder = new();

    private enum LifeState
    {
        Alive,
        Dead,
        Invulnerable
    }

    // 발사자 HUD에서만 사용할 미확정 피해와 마지막 확정 체력
    private const double PredictionTimeout = 2.0;
    private readonly List<PendingDamage> pendingDamage = new();
    private int pendingTotal;
    private int confirmedHealth;
    private int confirmedRevision;
    private int predictedDamageWindow;

    // 피해 표시 및 대상 기준 명중 위치와 탄환 방향 통지
    internal event Action<int, int, bool> DamageDisplayed;
    internal event Action<Vector2, Vector2> Impact;

    public bool IsInWaitRoom => Object != null && Object.IsValid && this.session != null &&
        this.session.CurrentScreen == SharedSession.Screen.Room;
    internal bool IsDead => IsInWaitRoom && State == LifeState.Dead;
    internal int RespawnSeconds => IsDead
        ? Mathf.Max(1, Mathf.CeilToInt(StateTimer.RemainingTime(Runner) ?? 0f))
        : 0;
    // 다른 화면에서 생존 신호가 끊긴 원격 캐릭터 판정
    internal bool IsFrozen => IsInWaitRoom && !Object.HasStateAuthority &&
        Time.unscaledTimeAsDouble - this.heartbeatReceivedAt > FrozenTimeout;
    private bool CanTakeDamage => IsInWaitRoom && State == LifeState.Alive && !IsFrozen;
    internal int DisplayHealth => this.pendingDamage.Count > 0
        ? Mathf.Max(0, this.confirmedHealth - this.pendingTotal)
        : LatestConfirmedHealth;
    internal float DisplayHealthFraction => Mathf.Clamp01((float)DisplayHealth / MaxHealth);
    private int LatestConfirmedHealth => this.confirmedRevision > HealthRevision ? this.confirmedHealth : CurrentHealth;

    /// <summary>
    /// 해당 대상에 아직 확정되지 않은 로컬 탄환 피해
    /// </summary>
    private readonly struct PendingDamage
    {
        // 탄환 식별자와 보정 전 차감량 및 대기 기한
        public readonly int ShotId;
        public readonly int Amount;
        public readonly double ExpiresAt;


        // 로컬 명중 시 미확정 피해 기록
        public PendingDamage(int shotId, int amount)
        {
            // 실제 피해가 늦게 도착해도 표시 체력을 복구할 기한 설정
            ShotId = shotId;
            Amount = amount;
            ExpiresAt = Time.unscaledTimeAsDouble + PredictionTimeout;
        }
    }


    // 피격 범위 참조 검증
    private void Awake()
    {
        // 플레이어에만 이동 및 부활 적용
        TryGetComponent(out this.movement);

        // 외형과 동일한 피격 범위에 필요한 참조 누락 기록
        if (this.appearance == null)
        {
            Debug.LogError("WaitRoomPlayerHealth의 SpriteRenderer 참조 누락", this);
        }
    }


    // 상태 전이와 대상별 체력 회복
    public override void FixedUpdateNetwork()
    {
        // 상태 소유자의 틱에서만 생존 신호와 부활 및 무적 종료 확정
        if (!Object.HasStateAuthority)
        {
            return;
        }

        // 씬 이동 중에도 일정 주기로 생존 신호를 갱신해 다른 화면의 멈춤 오판 방지
        int heartbeatTicks = Mathf.Max(1, Mathf.RoundToInt(HeartbeatInterval / Runner.DeltaTime));

        if (Runner.Tick.Raw - HeartbeatTick >= heartbeatTicks)
        {
            HeartbeatTick = Runner.Tick.Raw;
        }

        if (!IsInWaitRoom)
        {
            return;
        }

        if (State != LifeState.Alive && StateTimer.Expired(Runner))
        {
            if (State == LifeState.Dead)
            {
                Respawn();
            }
            else
            {
                State = LifeState.Alive;
                StateTimer = TickTimer.None;
                DamageWindow++;
            }
        }

        // 사망 및 부활 보호 중 자동 회복 차단
        if (!this.regeneratesHealth || State != LifeState.Alive || !RecoveryTimer.Expired(Runner))
        {
            return;
        }

        // 최대 체력 이내에서 회복하고 부족한 경우에만 다음 회복 예약
        float recoveryFraction = this.movement == null ? DummyRecoveryFraction : RecoveryFraction;
        int recovered = Mathf.CeilToInt(MaxHealth * recoveryFraction);
        CurrentHealth += Mathf.Min(MaxHealth - CurrentHealth, recovered);
        HealthRevision++;
        RecoveryTimer = CurrentHealth < MaxHealth
            ? TickTimer.CreateFromSeconds(Runner, RecoveryInterval)
            : TickTimer.None;
    }


    // 허수아비 위로 이동하고 최대 체력과 부활 보호 적용
    private void Respawn()
    {
        // 같은 Runner에 등록된 씬 허수아비의 위치 사용
        Runner.GetAllBehaviours(this.respawnSources);
        Vector2 position = this.initialPosition;
        bool hasRespawnPoint = false;

        foreach (WaitRoomPlayerHealth source in this.respawnSources)
        {
            if (source.respawnPoint != null)
            {
                position = source.respawnPoint.position;
                hasRespawnPoint = true;
                break;
            }
        }

        this.respawnSources.Clear();

        if (!hasRespawnPoint)
        {
            Debug.LogError("WaitRoom 허수아비의 부활 위치 참조 누락", this);
        }

        // 플레이어 이동 상태와 체력 상태를 같은 틱에 갱신
        this.movement.TeleportForRespawn(position);
        CurrentHealth = MaxHealth;
        HealthRevision++;
        State = LifeState.Invulnerable;
        DamageWindow++;
        StateTimer = TickTimer.CreateFromSeconds(Runner, InvulnerabilityDuration);
    }


    // 대상이 사라질 때 이전 방의 미확정 표시 제거
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // 재스폰한 인스턴스가 이전 확정값을 재사용하지 않도록 초기화
        this.pendingDamage.Clear();
        this.recentHits.Clear();
        this.hitOrder.Clear();
        this.pendingTotal = 0;
        this.confirmedHealth = 0;
        this.confirmedRevision = 0;
        this.observedHeartbeat = 0;
        this.heartbeatReceivedAt = 0;
    }


    // 원격 생존 신호 수신 기록과 응답이 끊긴 예측 표시 복귀
    public override void Render()
    {
        // 상태 권한이 갱신한 생존 신호를 이 화면의 수신 시각으로 기록
        if (!Object.HasStateAuthority && HeartbeatTick != this.observedHeartbeat)
        {
            this.observedHeartbeat = HeartbeatTick;
            this.heartbeatReceivedAt = Time.unscaledTimeAsDouble;
        }

        // 첫 탄환 만료나 대상 멈춤 시 포함 여부를 알 수 없는 예측 묶음 해제
        if (this.pendingDamage.Count == 0 ||
            (this.predictedDamageWindow == DamageWindow && !IsFrozen &&
            Time.unscaledTimeAsDouble < this.pendingDamage[0].ExpiresAt))
        {
            return;
        }

        foreach (PendingDamage pending in this.pendingDamage)
        {
            DamageDisplayed?.Invoke(pending.ShotId, 0, true);
        }

        this.pendingDamage.Clear();
        this.pendingTotal = 0;
    }


    // 입장 시 체력 초기화
    public override void Spawned()
    {
        // 체력은 캐릭터의 상태 권한에서만 초기화
        this.session = SharedSession.Instance;

        // 원격 캐릭터는 스폰 시점부터 생존 신호 대기 시간 측정
        this.observedHeartbeat = HeartbeatTick;
        this.heartbeatReceivedAt = Time.unscaledTimeAsDouble;

        if (Object.HasStateAuthority)
        {
            this.initialPosition = transform.position;
            MaxHealth = this.maxHealth;
            CurrentHealth = MaxHealth;
        }
    }


    // 레벨업으로 최대 체력을 올리고 생존 중인 캐릭터의 체력 회복
    internal void IncreaseMaxHealth(int increase)
    {
        // 상태 권한에서만 성장 결과 확정
        if (increase <= 0 || Object == null || !Object.IsValid || !Object.HasStateAuthority)
        {
            return;
        }

        // 생존 중에는 잃은 체력량을 유지하고 사망 중에는 부활 시 새 최대 체력 적용
        MaxHealth += increase;

        if (State != LifeState.Dead)
        {
            CurrentHealth += increase;
            HealthRevision++;
        }
    }


    // 시작 증강의 최대 체력 적용
    internal void SetMaxHealth(int newMaxHealth)
    {
        // 유효한 체력 변경을 상태 권한에서만 확정
        if (newMaxHealth <= 0 || Object == null || !Object.IsValid || !Object.HasStateAuthority)
        {
            return;
        }

        // 기존 피해량을 유지하고 사망 중에는 부활 시 새 최대 체력 사용
        int missingHealth = MaxHealth - CurrentHealth;
        MaxHealth = newMaxHealth;

        if (State != LifeState.Dead)
        {
            CurrentHealth = Mathf.Max(1, MaxHealth - missingHealth);
        }

        HealthRevision++;
    }


    // 외형 기준의 현재 피격 범위 조회
    public bool TryGetHitBounds(out Bounds bounds)
    {
        // 씬 이동 중 표시에서 빠진 캐릭터 제외
        if (!CanTakeDamage || this.appearance == null)
        {
            bounds = default;
            return false;
        }

        // 렌더링된 상대 위치와 같은 범위 반환
        bounds = this.appearance.bounds;
        return true;
    }


    // 승인된 명중의 몸체와 충돌 효과 요청
    internal void PlayHitFeedback(Vector2 hitOffset, Vector2 direction)
    {
        // 대기실에서 명중을 받은 화면에 위치와 진행 방향 전달
        if (IsInWaitRoom)
        {
            Impact?.Invoke(hitOffset, direction);
        }
    }


    // 발사자 화면에서 예상 피해 표시
    internal void PreviewDamage(int shotId, int damage)
    {
        // 같은 화면에서 실제 피해를 확정할 수 있으면 확정값 사용
        if (!CanTakeDamage || Object.HasStateAuthority)
        {
            return;
        }

        // 첫 명중 시 기준 체력을 고정해 확정 RPC보다 먼저 도착한 스냅샷의 이중 차감 방지
        if (this.pendingDamage.Count == 0)
        {
            this.predictedDamageWindow = DamageWindow;
            this.confirmedHealth = LatestConfirmedHealth;
            this.confirmedRevision = Mathf.Max(this.confirmedRevision, HealthRevision);
        }

        int displayedDamage = Mathf.Min(DisplayHealth, damage);
        this.pendingDamage.Add(new PendingDamage(shotId, damage));
        this.pendingTotal += damage;
        DamageDisplayed?.Invoke(shotId, displayedDamage, false);
    }


    // 피격 결과를 현재 체력에 반영
    internal void ApplyDamage(NetworkBehaviourId shooter, int shotId, int damageWindow, int damage,
        PlayerRef attacker, Vector2 hitOffset, Vector2 direction)
    {
        // 대기실에 있는 대상의 상태 소유자만 체력 변경
        if (!IsInWaitRoom || !Object.HasStateAuthority || damage <= 0)
        {
            return;
        }

        // 명중 순서와 무관하게 같은 탄환의 중복 확정 차단
        var hit = (shooter, shotId);

        if (!this.recentHits.Add(hit))
        {
            return;
        }

        this.hitOrder.Enqueue(hit);

        if (this.hitOrder.Count > RecentHitCapacity)
        {
            this.recentHits.Remove(this.hitOrder.Dequeue());
        }

        // 사망이나 부활 보호 중 요청과 이전 생명 구간 및 이 화면이 멈춘 동안 쌓인 명중 거절
        bool resumedFromFreeze = Time.unscaledDeltaTime > FrozenTimeout;

        if (!CanTakeDamage || damageWindow != DamageWindow || resumedFromFreeze)
        {
            RPC_ConfirmDamage(shotId, 0, CurrentHealth, HealthRevision, DamageWindow, attacker, hitOffset, direction);
            return;
        }

        // 플레이어는 명중마다 무피격 대기 재시작, 허수아비는 진행 중인 회복 주기 유지
        if (this.regeneratesHealth && (this.movement != null || !RecoveryTimer.IsRunning))
        {
            float delay = this.movement == null ? RecoveryInterval : RecoveryDelay;
            RecoveryTimer = TickTimer.CreateFromSeconds(Runner, delay);
        }

        // 체력을 복제하고 확정 피해와 체력 버전을 HUD에 전달
        int appliedDamage = Mathf.Min(CurrentHealth, damage);
        CurrentHealth -= appliedDamage;
        HealthRevision++;
        // 플레이어만 체력 소진 시 사망하고 일반 회복 예약 취소
        if (CurrentHealth == 0 && this.movement != null)
        {
            State = LifeState.Dead;
            StateTimer = TickTimer.CreateFromSeconds(Runner, RespawnDelay);
            RecoveryTimer = TickTimer.None;
        }

        RPC_ConfirmDamage(shotId, appliedDamage, CurrentHealth, HealthRevision, DamageWindow, attacker, hitOffset, direction);
    }


    // 피해 확정값을 모든 화면의 HUD에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ConfirmDamage(int shotId, int damage, int health, int revision, int damageWindow,
        PlayerRef attacker, Vector2 hitOffset, Vector2 direction, RpcInfo info = default)
    {
        // 방을 떠난 클라이언트의 표시 갱신 제외
        if (!IsInWaitRoom)
        {
            return;
        }

        // 승인된 명중만 효과 재생하고 이전 생명의 늦은 효과 차단
        if (damage > 0 && damageWindow >= DamageWindow && (State != LifeState.Invulnerable || damageWindow > DamageWindow))
        {
            PlayHitFeedback(hitOffset, direction);
        }

        // 원격 대상의 피해를 예측한 발사자에게 체력과 기존 숫자 보정
        if (Runner.LocalPlayer == attacker && !info.IsInvokeLocal)
        {
            ReconcileDamage(shotId, damage, health, revision);
            return;
        }

        // 피해자와 관전자 및 스스로 확정한 발사자에게 확정 숫자 표시
        if (damage > 0 && revision >= HealthRevision)
        {
            DamageDisplayed?.Invoke(0, damage, false);
        }
    }


    // 확정된 체력과 아직 미확정인 로컬 피해 결합
    private void ReconcileDamage(int shotId, int damage, int health, int revision)
    {
        // 늦게 온 이전 확정값으로 기준 체력이 되돌아가지 않도록 보호
        if (revision >= this.confirmedRevision)
        {
            this.confirmedHealth = health;
            this.confirmedRevision = revision;
        }

        // 동일 발사자와 대상 사이의 순서가 보장된 확정에서 해당 탄환 차감 제거
        for (int index = 0; index < this.pendingDamage.Count; index++)
        {
            PendingDamage pending = this.pendingDamage[index];

            if (pending.ShotId == shotId)
            {
                this.pendingTotal -= pending.Amount;
                this.pendingDamage.RemoveAt(index);
                DamageDisplayed?.Invoke(shotId, damage, true);
                return;
            }
        }
    }
}
