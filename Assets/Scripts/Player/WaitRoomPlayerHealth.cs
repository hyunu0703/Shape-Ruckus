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

    // 사망 시 생성할 독립 네트워크 경험치
    [SerializeField] private ExperienceBox deathExperiencePrefab;

    // 플레이어 부활 처리와 씬 허수아비의 부활 위치 참조
    [SerializeField] private Transform respawnPoint;
    private const float RespawnDelay = 5f;
    private const float InvulnerabilityDuration = 2f;
    private WaitRoomPlayerMovement movement;
    private Vector2 initialPosition;
    private readonly List<WaitRoomPlayerHealth> respawnSources = new();
    private readonly List<Vector2> respawnEnemyPositions = new(SharedSession.MaxPlayers);

    // 무피격 대기와 주기 회복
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
    [Networked, OnChangedRender(nameof(OnStateChanged))]
    private LifeState State { get; set; }
    [Networked]
    private TickTimer StateTimer { get; set; }
    [Networked]
    internal int DamageWindow { get; private set; }
    [Networked]
    private int HeartbeatTick { get; set; }
    private SharedSession session;
    private const int RecentHitCapacity = 256;

    // 원격 발사자가 본 대상 위치와 최근 실제 위치 사이의 최대 허용 거리
    private const float HitReachTolerance = 0.5f;
    private readonly HashSet<(NetworkBehaviourId Shooter, int Shot, int Window)> recentHits = new();
    private readonly Queue<(NetworkBehaviourId Shooter, int Shot, int Window)> hitOrder = new();

    // 마지막 확정 피해 이후 다른 참가자에게 보이는 시간
    private const float BushRevealDuration = 1f;
    [Networked]
    private TickTimer BushRevealTimer { get; set; }

    // 출처별 보호막의 상태 권한 원본
    [Networked]
    internal int Shield { get; private set; }
    private const int ShieldSourceCount = 2;
    [Networked, Capacity(ShieldSourceCount)]
    private NetworkArray<int> ShieldAmounts => default;
    [Networked, Capacity(ShieldSourceCount)]
    private NetworkArray<TickTimer> ShieldTimers => default;

    // 적의 명중으로 적용되는 둔화와 공격력 약화 및 기절
    [Networked]
    private TickTimer SlowTimer { get; set; }
    [Networked]
    private float SlowFraction { get; set; }
    [Networked]
    private TickTimer WeakenTimer { get; set; }
    [Networked]
    private TickTimer StunTimer { get; set; }
    [Networked]
    private TickTimer StunReadyTimer { get; set; }

    // 반사와 충격파의 이차 피해 식별자 및 범위 표시
    private const double ShockwaveDisplayDuration = 0.3;
    [Networked] private int SecondaryHitId { get; set; }
    private PlayerRoomState player;
    private readonly List<WaitRoomPlayerHealth> shockwaveTargets = new();
    private double shockwaveEndsAt;
    internal Vector2 ShockwavePosition { get; private set; }
    internal float ShockwaveRemaining => Mathf.Clamp01((float)((this.shockwaveEndsAt - Time.timeAsDouble) / ShockwaveDisplayDuration));

    internal enum ShieldSource
    {
        Cyclic,
        LastWall
    }

    private enum LifeState
    {
        Alive,
        Dead,
        Invulnerable
    }

    // 발사자의 미확정 피해와 스냅샷보다 먼저 받은 원격 확정 체력
    private const double PredictionTimeout = 2.0;
    private readonly List<PendingDamage> pendingDamage = new();
    private int pendingTotal;
    private int confirmedHealth;
    private int confirmedShield;
    private int confirmedRevision;
    private int predictedDamageWindow;

    // 본인 화면에서 먼저 닿은 원격 탄환의 임시 표시와 확정 대기 기한
    private const double IncomingPreviewDuration = 0.25;
    private readonly List<(NetworkBehaviourId Shooter, int Shot, int Amount, double Until)> incomingHits = new();
    private int incomingTotal;

    // 피해 표시 및 대상 기준 명중 위치와 탄환 방향 통지
    internal event Action<int, int, bool> DamageDisplayed;
    internal event Action<Vector2, Vector2> Impact;

    // 기존 전투 호출부를 유지하면서 대기실과 GamePlay에서 같은 체력 규칙 사용
    public bool IsInWaitRoom => Object != null && Object.IsValid && this.session != null &&
        (IsPlayer ? (this.player.IsInGame ? this.session.RoomState != null && this.session.RoomState.IsMatchRunning :
            this.session.CurrentScreen == SharedSession.Screen.Room) :
            gameObject.activeInHierarchy && this.session.IsCombatActive);
    internal bool IsDead => IsInWaitRoom && State == LifeState.Dead;
    // 처치 예측부터 사망 스냅샷 도착까지 원격 몸체와 피격 범위 숨김 유지
    internal bool IsPredictedDead => IsInWaitRoom && IsPlayer && !Object.HasStateAuthority &&
        ((this.pendingDamage.Count > 0 && this.predictedDamageWindow == DamageWindow && DisplayHealth == 0) ||
        (this.confirmedRevision > HealthRevision && this.confirmedHealth == 0));
    // 대기 시간 종료 후 증강 선택만 남은 동안에는 0으로 부활 숫자 숨김
    internal int RespawnSeconds => IsDead && !StateTimer.Expired(Runner)
        ?Mathf.Max(1, Mathf.CeilToInt(StateTimer.RemainingTime(Runner) ?? 0f))
        : 0;
    // 다른 화면에서 생존 신호가 끊긴 원격 캐릭터 판정
    internal bool IsFrozen => IsInWaitRoom && !Object.HasStateAuthority &&
        Time.unscaledTimeAsDouble - this.heartbeatReceivedAt > FrozenTimeout;
    private bool CanTakeDamage => IsInWaitRoom && State == LifeState.Alive;
    internal bool CanUseAugments => CanTakeDamage && this.player != null && this.player.Augments != null;
    // 피격 노출과 무관하게 현재 위치가 수풀 안인지 확인
    internal bool IsInsideBush => this.session != null && this.session.CurrentBushArea != null &&
        this.session.CurrentBushArea.IsInsideBush(CombatPosition);
    // 본인과 원격 화면에서 공유할 피격 노출을 제외한 실제 은신 상태
    internal bool IsConcealedInBush => IsInWaitRoom && IsPlayer && !IsDead && IsInsideBush &&
        (!BushRevealTimer.IsRunning || BushRevealTimer.Expired(Runner));
    internal bool IsHiddenInBush => IsConcealedInBush && !this.player.IsLocalHuman;
    internal bool IsPlayer => this.movement != null;
    // Single 모드의 권한 None을 실제 로컬 RPC 수신자로 변환
    internal PlayerRef RpcRecipient => Runner.IsSinglePlayer ? Runner.LocalPlayer : Object.StateAuthority;
    internal Vector2 CombatPosition => this.movement != null ? this.movement.CombatPosition : (Vector2)transform.position;
    internal bool IsStunned => IsInWaitRoom && StunTimer.IsRunning && !StunTimer.Expired(Runner);
    internal float SlowMultiplier => IsInWaitRoom && SlowTimer.IsRunning && !SlowTimer.Expired(Runner) ? 1f - SlowFraction : 1f;
    internal float AttackDamageMultiplier => IsInWaitRoom && WeakenTimer.IsRunning && !WeakenTimer.Expired(Runner)
        ? 1f - AugmentCatalog.WeakenFraction : 1f;
    internal int DisplayHealth => this.incomingTotal > 0
        ? Mathf.Max(0, CurrentHealth - Mathf.Max(0, this.incomingTotal - Shield))
        : this.pendingDamage.Count > 0
        ? Mathf.Max(0, this.confirmedHealth - Mathf.Max(0, this.pendingTotal - this.confirmedShield))
        : LatestConfirmedHealth;
    internal int DisplayShield => this.incomingTotal > 0
        ? Mathf.Max(0, Shield - this.incomingTotal)
        : this.pendingDamage.Count > 0
        ? Mathf.Max(0, this.confirmedShield - this.pendingTotal)
        : this.confirmedRevision > HealthRevision ? this.confirmedShield : Shield;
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
        public readonly bool FeedbackPlayed;


        // 로컬 명중 시 미확정 피해 기록
        public PendingDamage(int shotId, int amount, bool feedbackPlayed)
        {
            // 실제 피해가 늦게 도착해도 표시 체력을 복구할 기한 설정
            ShotId = shotId;
            Amount = amount;
            ExpiresAt = Time.unscaledTimeAsDouble + PredictionTimeout;
            FeedbackPlayed = feedbackPlayed;
        }
    }


    // 피격 범위 참조 검증
    private void Awake()
    {
        // 플레이어에만 이동 및 부활 적용
        TryGetComponent(out this.movement);
        TryGetComponent(out this.player);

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

        // 만료된 출처의 보호막만 제거
        ExpireShields();

        if (State != LifeState.Alive && StateTimer.Expired(Runner))
        {
            if (State == LifeState.Dead)
            {
                // 부활 대기 시간이 지나도 미선택 증강이 남은 동안 사망 유지
                if (this.player.GetPendingAugmentLevel() == 0)
                {
                    Respawn();
                }
            }
            else
            {
                State = LifeState.Alive;
                StateTimer = TickTimer.None;
                DamageWindow++;
            }
        }

        if (this.player != null && this.player.Augments != null)
        {
            this.player.Augments.Tick(Runner.SimulationTime, Runner.DeltaTime);
        }

        // 사망 및 부활 보호 중 자동 회복 차단
        if (!this.regeneratesHealth || State != LifeState.Alive || !RecoveryTimer.Expired(Runner))
        {
            return;
        }

        // 최대 체력 이내에서 회복하고 부족한 경우에만 다음 회복 예약
        float recoveryFraction = this.movement == null ? DummyRecoveryFraction : RecoveryFraction;

        if (IsPlayer && this.player.HasAugment(AugmentCatalog.Id.QuickRebuild))
        {
            recoveryFraction *= AugmentCatalog.RebuildMultiplier;
        }

        int recovered = Mathf.CeilToInt(MaxHealth * recoveryFraction);

        if (IsPlayer)
        {
            // 기본 자동 회복도 증강 회복과 같은 체력 변경 경로 사용
            Heal(recovered);
        }
        else
        {
            CurrentHealth += Mathf.Min(MaxHealth - CurrentHealth, recovered);
            HealthRevision++;
        }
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
        bool hasRespawnPoint = this.session.CurrentMap != null;

        if (hasRespawnPoint)
        {
            // 게임 씬에서는 살아 있는 적의 위치를 전달해 떨어진 부활점 사용
            this.respawnEnemyPositions.Clear();

            foreach (WaitRoomPlayerHealth source in this.respawnSources)
            {
                if (source != this && source.IsPlayer && source.IsInWaitRoom && !source.IsDead)
                {
                    this.respawnEnemyPositions.Add(source.CombatPosition);
                }
            }

            position = this.session.CurrentMap.GetRespawnPosition(this.respawnEnemyPositions);
        }

        foreach (WaitRoomPlayerHealth source in this.respawnSources)
        {
            if (!hasRespawnPoint && source.respawnPoint != null)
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
        ClearShield();
        ClearDebuffs();
        this.player.Augments.ResetLife(Runner.SimulationTime);
    }


    // 대상이 사라질 때 이전 방의 미확정 표시 제거
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // 재스폰한 인스턴스가 이전 확정값을 재사용하지 않도록 초기화
        this.incomingHits.Clear();
        this.incomingTotal = 0;
        this.pendingDamage.Clear();
        this.recentHits.Clear();
        this.hitOrder.Clear();
        this.pendingTotal = 0;
        this.confirmedHealth = 0;
        this.confirmedShield = 0;
        this.confirmedRevision = 0;
        this.observedHeartbeat = 0;
        this.heartbeatReceivedAt = 0;
    }


    // 원격 생존 신호 수신 기록과 응답이 끊긴 예측 표시 복귀
    public override void Render()
    {
        // 빗나간 탄환과 사망 전의 미확정 표시만 회수
        for (int index = this.incomingHits.Count - 1; index >= 0; index--)
        {
            var hit = this.incomingHits[index];

            if (!CanTakeDamage || !Object.HasStateAuthority || Time.unscaledTimeAsDouble >= hit.Until)
            {
                this.incomingTotal -= hit.Amount;
                this.incomingHits.RemoveAt(index);
            }
        }

        // 상태 권한이 갱신한 생존 신호를 이 화면의 수신 시각으로 기록
        if (!Object.HasStateAuthority && HeartbeatTick != this.observedHeartbeat)
        {
            this.observedHeartbeat = HeartbeatTick;
            this.heartbeatReceivedAt = Time.unscaledTimeAsDouble;
        }

        // 첫 탄환 예측 만료나 생명 구간 변경 시 미확정 표시 복구
        if (this.pendingDamage.Count == 0 ||
            (this.predictedDamageWindow == DamageWindow &&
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


    // 사망과 부활에 맞춘 증강창 열기와 닫기 요청
    private void OnStateChanged()
    {
        // 증강이 없는 허수아비 제외
        if (this.player != null)
        {
            this.player.OnLifeStateChanged();
        }
    }


    // 플레이어 도형 또는 독립 피격 대상의 초기 최대 체력 조회
    private int GetInitialMaxHealth()
    {
        // 플레이어가 아닌 대상만 프리팹 설정값 사용
        return this.player != null ? this.player.GetBaseMaxHealth() : this.maxHealth;
    }


    // 새 경기의 체력과 피해 구간 및 일시 상태 초기화
    internal void ResetForMatch()
    {
        // 이전 경기의 지연 피해를 새 생명에서 차단
        MaxHealth = GetInitialMaxHealth();
        CurrentHealth = MaxHealth;
        State = LifeState.Alive;
        StateTimer = TickTimer.None;
        RecoveryTimer = TickTimer.None;
        StunReadyTimer = TickTimer.None;
        BushRevealTimer = TickTimer.None;
        ClearShield();
        ClearDebuffs();
        DamageWindow++;
        HealthRevision++;

        // 증강 상태 재생성으로 재사용되는 피해 ID와 이전 경기 기록 분리
        this.incomingHits.Clear();
        this.incomingTotal = 0;
        this.recentHits.Clear();
        this.hitOrder.Clear();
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
            MaxHealth = GetInitialMaxHealth();
            CurrentHealth = MaxHealth;

            if (this.player != null && this.player.Augments != null)
            {
                this.player.Augments.ResetLife(Runner.SimulationTime);
            }
        }
    }


    // 상태 권한의 생존 중 회복을 최대 체력 이내로 반영
    internal void Heal(int amount)
    {
        // 사망과 무적 및 잘못된 회복 요청 차단
        if (amount <= 0 || !CanUseAugments || !Object.HasStateAuthority)
        {
            return;
        }

        int recovered = Mathf.Min(MaxHealth - CurrentHealth, amount);

        if (recovered > 0)
        {
            CurrentHealth += recovered;
            HealthRevision++;
        }
    }


    // 보호막을 출처별 중첩 없이 생성하고 만료 시각 설정
    internal void GrantShield(int amount, float duration, ShieldSource source)
    {
        // 보호막 상태의 단일 소유자에서 생존과 권한 확인
        if (amount <= 0 || duration <= 0f || !CanUseAugments || !Object.HasStateAuthority)
        {
            return;
        }

        // 다른 출처의 보호막과 만료 시각은 보존하고 같은 출처만 교체
        SetShieldSource(source, amount, duration);
    }


    // 보호막 출처 한 개의 수치와 만료 시각 변경
    private void SetShieldSource(ShieldSource source, int amount, float duration)
    {
        // 네트워크 배열을 상태 권한에서 수정한 뒤 표시 합계 갱신
        var amounts = ShieldAmounts;
        var timers = ShieldTimers;
        amounts.Set((int)source, amount);
        timers.Set((int)source, TickTimer.CreateFromSeconds(Runner, duration));
        RecalculateShield();
    }


    // 출처별 보호막의 합계를 HUD와 피해 예측 원본에 반영
    private void RecalculateShield()
    {
        // 독립 만료되는 보호막을 표시용 합계로 집계
        int total = 0;

        for (int index = 0; index < ShieldSourceCount; index++)
        {
            total += ShieldAmounts[index];
        }

        Shield = total;
        HealthRevision++;
    }


    // 자연 만료된 출처의 보호막만 제거
    private void ExpireShields()
    {
        // 다른 출처의 남은 보호막과 수명 보존
        bool changed = false;
        var amounts = ShieldAmounts;
        var timers = ShieldTimers;

        for (int index = 0; index < ShieldSourceCount; index++)
        {
            if (amounts[index] > 0 && timers[index].Expired(Runner))
            {
                amounts.Set(index, 0);
                timers.Set(index, TickTimer.None);
                changed = true;
            }
        }

        if (changed)
        {
            RecalculateShield();
        }
    }


    // 만료가 가까운 보호막부터 실제 흡수량 차감
    private void ConsumeShield(int amount)
    {
        // 남은 출처 중 가장 빠른 만료 우선 소모
        var amounts = ShieldAmounts;
        var timers = ShieldTimers;

        while (amount > 0)
        {
            int selected = -1;
            float nearestExpiry = float.PositiveInfinity;

            for (int index = 0; index < ShieldSourceCount; index++)
            {
                float remaining = timers[index].RemainingTime(Runner) ?? 0f;

                if (amounts[index] > 0 && remaining < nearestExpiry)
                {
                    selected = index;
                    nearestExpiry = remaining;
                }
            }

            if (selected < 0)
            {
                break;
            }

            int consumed = Mathf.Min(amounts[selected], amount);
            amounts.Set(selected, amounts[selected] - consumed);
            amount -= consumed;
        }

        RecalculateShield();
    }


    // 공격자의 증강에 따른 둔화와 약화 및 기절 적용
    private void ApplyHitDebuffs(PlayerRoomState attacker)
    {
        // 불굴은 둔화와 기절 시간만 줄이고 공격력 약화에는 미적용
        float durationScale = this.player.HasAugment(AugmentCatalog.Id.Indomitable) ? AugmentCatalog.IndomitableDuration : 1f;

        if (attacker.HasAugment(AugmentCatalog.Id.SlowBullet))
        {
            ApplySlow(AugmentCatalog.SlowBulletFraction, AugmentCatalog.SlowDuration * durationScale);
        }

        if (attacker.HasAugment(AugmentCatalog.Id.HeavyBlow))
        {
            ApplySlow(AugmentCatalog.HeavyBlowSlow, AugmentCatalog.SlowDuration * durationScale);
        }

        if (attacker.HasAugment(AugmentCatalog.Id.WeakeningBlow))
        {
            WeakenTimer = TickTimer.CreateFromSeconds(Runner, AugmentCatalog.WeakenDuration);
        }

        // 대상 전체에 재사용 제한을 적용해 여러 공격자의 연속 기절 방지
        if (attacker.HasAugment(AugmentCatalog.Id.ShockBullet) && StunReadyTimer.ExpiredOrNotRunning(Runner))
        {
            StunTimer = TickTimer.CreateFromSeconds(Runner, AugmentCatalog.StunDuration * durationScale);
            StunReadyTimer = TickTimer.CreateFromSeconds(Runner, AugmentCatalog.StunCooldown);
        }
    }


    // 진행 중인 둔화보다 약하지 않은 둔화만 새로 적용
    private void ApplySlow(float fraction, float duration)
    {
        // 서로 다른 둔화는 중첩하지 않고 강한 수치 유지
        if (SlowTimer.ExpiredOrNotRunning(Runner) || fraction >= SlowFraction)
        {
            SlowFraction = fraction;
            SlowTimer = TickTimer.CreateFromSeconds(Runner, duration);
        }
    }


    // 사망과 부활 및 새 경기에서 이전 약화 상태 정리
    private void ClearDebuffs()
    {
        // 기절 재사용 제한은 생명 구간이 바뀌어도 유지
        SlowTimer = TickTimer.None;
        WeakenTimer = TickTimer.None;
        StunTimer = TickTimer.None;
    }


    // 사망과 자연 만료에 따른 보호막 정리
    private void ClearShield()
    {
        // 보호막 표시와 피해 예측이 같은 버전으로 갱신되도록 기록
        Shield = 0;
        var amounts = ShieldAmounts;
        var timers = ShieldTimers;

        for (int index = 0; index < ShieldSourceCount; index++)
        {
            amounts.Set(index, 0);
            timers.Set(index, TickTimer.None);
        }

        HealthRevision++;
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
        // 씬 이동 중 표시에서 빠진 캐릭터와 이 화면에서 처치를 예측해 숨긴 캐릭터 제외
        if (!CanTakeDamage || this.appearance == null || IsPredictedDead)
        {
            bounds = default;
            return false;
        }

        // 렌더링된 상대 위치와 같은 범위 반환
        bounds = this.appearance.bounds;
        return true;
    }


    // 예측 및 승인 명중의 몸체와 충돌 효과 요청
    internal void PlayHitFeedback(Vector2 hitOffset, Vector2 direction)
    {
        // 대기실에서 명중을 받은 화면에 위치와 진행 방향 전달
        if (IsInWaitRoom)
        {
            Impact?.Invoke(hitOffset, direction);
        }
    }


    // 발사자 화면에서 예상 피해 표시
    internal void PreviewDamage(int shotId, int damage, Vector2 hitOffset, Vector2 direction)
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
            this.confirmedShield = DisplayShield;
            this.confirmedRevision = Mathf.Max(this.confirmedRevision, HealthRevision);
        }

        int displayedDamage = Mathf.Min(DisplayHealth + DisplayShield, damage);
        this.pendingDamage.Add(new PendingDamage(shotId, damage, displayedDamage > 0));
        this.pendingTotal += damage;
        DamageDisplayed?.Invoke(shotId, displayedDamage, false);

        // 실제 피해 승인 전에도 발사자 화면의 명중 반응 즉시 표시
        if (displayedDamage > 0)
        {
            PlayHitFeedback(hitOffset, direction);
        }
    }


    // 본인에게 도달한 탄환은 체력과 보호막 표시만 선반영
    internal void PreviewIncomingHit(NetworkBehaviourId shooter, int shotId, int amount)
    {
        // 이미 확정되거나 거부된 탄환과 본인 이외의 대상 제외
        if (!CanTakeDamage || !Object.HasStateAuthority || this.player == null || !this.player.IsLocalHuman ||
            amount <= 0 || this.recentHits.Contains((shooter, shotId, DamageWindow)))
        {
            return;
        }

        // 실제 피해와 사망 및 증강 처리는 명중 요청 수신 시에만 실행
        this.incomingHits.Add((shooter, shotId, amount, Time.unscaledTimeAsDouble + IncomingPreviewDuration));
        this.incomingTotal += amount;
    }


    // 명중 승인과 거부 또는 탄환 정지 시 해당 발사자의 예측 한 건만 회수
    internal void ClearIncomingHit(NetworkBehaviourId shooter, int shotId)
    {
        // 발사자마다 탄환 번호가 같을 수 있어 두 식별자를 함께 비교
        for (int index = 0; index < this.incomingHits.Count; index++)
        {
            var hit = this.incomingHits[index];

            if (hit.Shooter == shooter && hit.Shot == shotId)
            {
                this.incomingTotal -= hit.Amount;
                this.incomingHits.RemoveAt(index);
                return;
            }
        }
    }


    // 피격 결과를 현재 체력에 반영
    internal void ApplyDamage(NetworkBehaviourId shooter, int shotId, int damageWindow, int damage,
        PlayerRef attacker, Vector2 hitOffset, Vector2 direction, int attackId = 0, float damageBonus = 0f,
        bool isSecondary = false, bool isReflected = false, Vector2? shooterViewPosition = null)
    {
        // 대기실에 있는 대상의 상태 소유자만 체력 변경
        if (!IsInWaitRoom || !Object.HasStateAuthority || damage <= 0)
        {
            return;
        }

        // 예측치를 실제 피해와 중복 차감하지 않도록 판정 전에 제외
        ClearIncomingHit(shooter, shotId);

        // 생존 구간별로 탄환을 구분하여 같은 구간의 중복 확정 차단
        var hit = (shooter, shotId, damageWindow);

        if (!this.recentHits.Add(hit))
        {
            return;
        }

        this.hitOrder.Enqueue(hit);

        if (this.hitOrder.Count > RecentHitCapacity)
        {
            this.recentHits.Remove(this.hitOrder.Dequeue());
        }

        // 원격 발사자가 본 위치가 최근 실제 위치와 너무 멀면 허용 지연을 넘은 명중으로 보고 거부
        bool isOutOfReach = shooterViewPosition.HasValue && this.movement != null &&
            !this.movement.IsNearRecentPosition(shooterViewPosition.Value, HitReachTolerance);

        // 통신이나 프레임 지연과 무관하게 현재 생명 구간의 피해만 승인하고 거부 시 발사자 예측 표시 복구
        if (!CanTakeDamage || damageWindow != DamageWindow || isOutOfReach)
        {
            // 피해를 먼저 표시한 원격 사람 발사자에게만 거부 결과 전달
            if (!isSecondary && attacker != PlayerRef.None && attacker != Runner.LocalPlayer)
            {
                RPC_RejectDamage(shotId, CurrentHealth, Shield, HealthRevision, attacker);
            }

            return;
        }

        // 새 명중 시 무피격 대기 재시작
        if (this.regeneratesHealth)
        {
            RecoveryTimer = TickTimer.CreateFromSeconds(Runner, RecoveryDelay);
        }

        // 이미 만료된 보호막으로 늦은 명중 피해를 흡수하지 않도록 정리
        ExpireShields();
        WaitRoomPlayerHealth source = FindCombatHealth(shooter);
        int rawDamage = CalculateDamageParts(damage, damageBonus, Shield, CurrentHealth, source, !isSecondary,
            out int absorbed, out int appliedDamage);
        ConsumeShield(absorbed);

        if (IsPlayer && appliedDamage >= CurrentHealth && this.player.Augments.TrySurviveLethal(Runner.SimulationTime))
        {
            // 치명적인 피해를 체력 1이 남는 만큼만 적용
            appliedDamage = CurrentHealth - 1;
        }

        CurrentHealth -= appliedDamage;
        HealthRevision++;

        // 보호막 피해를 포함한 실제 피격만 전체 참가자의 노출 종료 시각 갱신
        if (IsPlayer && appliedDamage + absorbed > 0)
        {
            BushRevealTimer = TickTimer.CreateFromSeconds(Runner, BushRevealDuration);
        }

        // 플레이어만 체력 소진 시 사망하고 일반 회복 예약 취소
        if (CurrentHealth == 0 && this.movement != null)
        {
            State = LifeState.Dead;
            this.player.RecordDeath();
            DropDeathExperience();
            StateTimer = TickTimer.CreateFromSeconds(Runner, RespawnDelay);
            RecoveryTimer = TickTimer.None;
            ClearShield();
            ClearDebuffs();
            this.player.Augments.ResetLife(Runner.SimulationTime);
        }

        // 플레이어끼리 승인된 피해만 전투 판정과 명중 및 처치 보상에 전달
        if (IsPlayer && source != null && source.IsPlayer && source != this)
        {
            int actualDamage = appliedDamage + absorbed;
            this.player.Augments.OnDamaged(actualDamage, !isSecondary, Runner.SimulationTime);

            if (!isSecondary && CanTakeDamage)
            {
                // 살아남은 대상에만 명중 약화와 피해 상한 안의 출혈 적용
                ApplyHitDebuffs(source.player);

                if (source.player.HasAugment(AugmentCatalog.Id.Bleeding))
                {
                    float damageLimit = damage * (1f + source.player.LimitDamageBonus(float.PositiveInfinity));
                    float bleedDamage = Mathf.Min(rawDamage * AugmentCatalog.BleedFraction, damageLimit - rawDamage);
                    this.player.Augments.AddBleed(shooter, attackId, bleedDamage, Runner.SimulationTime);
                }
            }

            RPC_PlayerHit(shooter, attackId, State == LifeState.Dead, !isSecondary, actualDamage, isReflected,
                source.RpcRecipient);

            if (!isSecondary && actualDamage > 0 && this.player.HasAugment(AugmentCatalog.Id.ThornWall))
            {
                // 보호막 흡수를 포함한 받은 피해를 사용하고 반사 재발동은 차단
                int reflected = AugmentCatalog.HealthAmount(actualDamage, AugmentCatalog.ThornFraction);
                RPC_SecondaryHit(-++SecondaryHitId, source.Id, source.DamageWindow, reflected, source.RpcRecipient);
            }
        }

        RPC_ConfirmDamage(shotId, appliedDamage + absorbed, CurrentHealth, Shield,
            HealthRevision, DamageWindow, attacker, hitOffset, direction, isSecondary);
    }


    // 확정 사망 위치에서 레벨 구간별 경험치 생성
    private void DropDeathExperience()
    {
        // 플레이어 프리팹의 필수 드랍 참조 검증
        if (this.deathExperiencePrefab == null)
        {
            Debug.LogError("플레이어 사망 경험치 프리팹 참조 누락", this);
            return;
        }

        // 사망 시 확정 레벨 기준으로 1~5 / 6~11 / 12~15 / 16~18 구분
        this.player.GetLevelProgress(out int level, out _, out _);
        int count = level <= 5 ? 1 : level <= 11 ? 2 : level <= 15 ? 3 : 4;

        // 화면 보간 위치 대신 사망을 확정한 네트워크 위치 사용
        Vector2 deathPosition = CombatPosition;
        var dropPosition = new Vector3(deathPosition.x, deathPosition.y, transform.position.z);

        for (int index = 0; index < count; index++)
        {
            // 사망자 상태 권한에서만 생성하고 각 목적지와 수명을 복제
            Runner.Spawn(this.deathExperiencePrefab, position: dropPosition,
                onBeforeSpawned: (runner, instance) => instance.GetComponent<ExperienceBox>().InitializeDeathDrop());
        }
    }


    // 발사자와 피격자 화면에서 확정 전 증폭 피해 예측
    internal int PreviewIncomingDamage(int damage, float damageBonus, WaitRoomPlayerHealth source)
    {
        // 표시 중 체력과 보호막을 사용해 기존 예측 수치에 대상 조건 반영
        CalculateDamageParts(damage, damageBonus, DisplayShield, DisplayHealth, source, true,
            out int shieldDamage, out int healthDamage);
        return shieldDamage + healthDamage;
    }


    // 피해 증가와 감소의 합산 상한을 적용한 보호막과 체력 피해 계산
    private int CalculateDamageParts(int damage, float damageBonus, int shield, int health, WaitRoomPlayerHealth source,
        bool isNormalAttack, out int shieldDamage, out int healthDamage)
    {
        // 허수아비와 이차 피해에는 대상 체력과 거리 조건 미적용
        if (isNormalAttack && source != null && source.player != null)
        {
            damageBonus += IsPlayer ? source.player.Augments.GetTargetBonus(this, health) : 0f;
            damageBonus = source.player.LimitDamageBonus(damageBonus);
        }

        // 감소 전 피해는 출혈 계산에 사용하고 실제 피해는 보호막부터 차감
        int rawDamage = Mathf.RoundToInt(damage * (1f + damageBonus));
        float reduction = this.player != null ? this.player.DamageReduction : 0f;
        int reducedDamage = Mathf.RoundToInt(rawDamage * (1f - reduction));
        shieldDamage = Mathf.Min(shield, reducedDamage);
        healthDamage = Mathf.Min(health, reducedDamage - shieldDamage);
        return rawDamage;
    }


    // 피해 발신 행동에서 전투 체력 소유자 조회
    private WaitRoomPlayerHealth FindCombatHealth(NetworkBehaviourId sourceId)
    {
        // 일반 공격과 반사 및 충격파의 발신자 종류 구분
        if (!Runner.TryFindBehaviour(sourceId, out NetworkBehaviour source))
        {
            return null;
        }

        return source is WaitRoomPlayerShooting shooting ? shooting.CombatHealth : source as WaitRoomPlayerHealth;
    }


    // 피격 대상이 승인한 명중 결과를 발신자 상태 권한에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_PlayerHit(NetworkBehaviourId sourceId, int attackId, bool killed, bool isNormalAttack,
        int actualDamage, bool isReflected, [RpcTarget] PlayerRef recipient)
    {
        // 허수아비와 사라진 발신자 및 방 이탈 후 보상 제외
        WaitRoomPlayerHealth source = FindCombatHealth(sourceId);

        if (!IsInWaitRoom || source == null || !source.IsPlayer || !source.Object.HasStateAuthority || !source.IsInWaitRoom)
        {
            return;
        }

        // 한 생명 구간에 한 번만 전달되는 처치를 공격자 기록에 반영
        if (killed)
        {
            source.player.RecordKill();
        }

        source.player.Augments.OnPlayerHit(Id, attackId, killed, isNormalAttack, actualDamage, isReflected, Runner.SimulationTime);
    }


    // 반사 피해를 피격자의 현재 생명 구간에 한 번만 요청
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_SecondaryHit(int eventId, NetworkBehaviourId targetId, int damageWindow, int damage,
        [RpcTarget] PlayerRef recipient)
    {
        // 체력 변경은 대상의 상태 권한에서 기존 피해 검증 경로 사용
        if (IsInWaitRoom && Runner.TryFindBehaviour(targetId, out WaitRoomPlayerHealth target) && target != this)
        {
            target.ApplyDamage(Id, eventId, damageWindow, damage, Object.StateAuthority,
                Vector2.zero, Vector2.zero, isSecondary: true, isReflected: true);
        }
    }


    // 누적 피격으로 발동한 충격파를 모든 화면에 요청
    internal void TriggerShockwave(int damage)
    {
        // 발동한 플레이어의 상태 권한에서만 중심과 피해 확정
        if (Object.HasStateAuthority)
        {
            RPC_Shockwave(++SecondaryHitId, CombatPosition, damage);
        }
    }


    // 충격파 범위 표시와 반경 안의 적 플레이어 피해 처리
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_Shockwave(int eventId, Vector2 origin, int damage)
    {
        // 방을 떠난 뒤의 충격파와 허수아비에 대한 증강 피해 제외
        if (!IsInWaitRoom)
        {
            return;
        }

        ShockwavePosition = origin;
        this.shockwaveEndsAt = Time.timeAsDouble + ShockwaveDisplayDuration;
        Runner.GetAllBehaviours(this.shockwaveTargets);

        foreach (WaitRoomPlayerHealth target in this.shockwaveTargets)
        {
            if (target == this || !target.IsPlayer || !target.Object.HasStateAuthority ||
                !target.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            Vector2 closest = bounds.ClosestPoint(origin);

            if ((closest - origin).sqrMagnitude <= AugmentCatalog.ShockwaveRadius * AugmentCatalog.ShockwaveRadius)
            {
                target.ApplyDamage(Id, eventId, target.DamageWindow, damage, Object.StateAuthority,
                    Vector2.zero, ((Vector2)target.transform.position - origin).normalized, isSecondary: true);
            }
        }

        this.shockwaveTargets.Clear();
    }


    // 피해 확정값을 모든 화면의 HUD에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ConfirmDamage(int shotId, int damage, int health, int shield, int revision, int damageWindow,
        PlayerRef attacker, Vector2 hitOffset, Vector2 direction, bool isSecondary, RpcInfo info = default)
    {
        // 방을 떠난 클라이언트의 표시 갱신 제외
        if (!IsInWaitRoom)
        {
            return;
        }

        // 발사자 화면에서 이미 재생한 예측 효과의 중복 재생 차단
        bool hasPredictedFeedback = false;

        if (Runner.LocalPlayer == attacker && !info.IsInvokeLocal && !isSecondary)
        {
            foreach (PendingDamage pending in this.pendingDamage)
            {
                if (pending.ShotId == shotId)
                {
                    hasPredictedFeedback = pending.FeedbackPlayed;
                    break;
                }
            }
        }

        // 피해자와 관전자의 승인 효과 및 이전 생명의 늦은 효과 차단
        if (!hasPredictedFeedback && damage > 0 && damageWindow >= DamageWindow &&
            (State != LifeState.Invulnerable || damageWindow > DamageWindow))
        {
            PlayHitFeedback(hitOffset, direction);
        }

        // 다른 참가자와 봇의 공격도 스냅샷을 기다리지 않고 현재 생명의 체력과 보호막에 반영
        if (!info.IsInvokeLocal && damageWindow == DamageWindow)
        {
            CacheConfirmedHealth(health, shield, revision);
        }

        // 발사자 본인의 탄환만 예측 목록에서 제거
        if (Runner.LocalPlayer == attacker && !info.IsInvokeLocal && !isSecondary)
        {
            ReconcileDamage(shotId, damage);
            return;
        }

        // 피해자와 관전자 및 스스로 확정한 발사자에게 확정 숫자 표시
        if (damage > 0 && revision >= HealthRevision)
        {
            DamageDisplayed?.Invoke(0, damage, false);
        }
    }


    // 거부된 명중을 발사자 화면의 예측 체력과 피해 숫자에서 제거
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_RejectDamage(int shotId, int health, int shield, int revision, [RpcTarget] PlayerRef attacker)
    {
        // 방을 떠난 발사자의 표시 갱신 제외
        if (IsInWaitRoom)
        {
            CacheConfirmedHealth(health, shield, revision);
            ReconcileDamage(shotId, 0);
        }
    }


    // 원격 상태 권한의 승인 또는 거부 결과를 표시 기준으로 저장
    private void CacheConfirmedHealth(int health, int shield, int revision)
    {
        // 늦게 온 이전 확정값으로 기준 체력이 되돌아가지 않도록 보호
        if (revision >= this.confirmedRevision)
        {
            this.confirmedHealth = health;
            this.confirmedShield = shield;
            this.confirmedRevision = revision;
        }
    }


    // 확정된 탄환의 예측 피해와 숫자 보정
    private void ReconcileDamage(int shotId, int damage)
    {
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
