using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 대기실 피격 대상의 체력과 회복 및 피해 통지 관리
/// </summary>
public sealed class WaitRoomPlayerHealth : NetworkBehaviour
{
    // 최대 체력과 피격 범위의 기준 스프라이트
    [Min(1)]
    [SerializeField] private int maxHealth = 1000;
    [SerializeField] private SpriteRenderer appearance;
    [SerializeField] private bool regeneratesHealth;

    // 무피격 대기와 회복 주기
    private const float RecoveryDelay = 3f;
    private const float RecoveryInterval = 0.5f;
    private const float RecoveryFraction = 0.05f;

    // 현재 체력과 대기실 참가 상태
    [Networked]
    public int CurrentHealth { get; private set; }
    [Networked]
    private int HealthRevision { get; set; }
    [Networked]
    private TickTimer RecoveryTimer { get; set; }
    private SharedSession session;

    // 발사자 HUD에서만 사용할 미확정 피해와 마지막 확정 체력
    private const double PredictionTimeout = 2.0;
    private readonly List<PendingDamage> pendingDamage = new();
    private int pendingTotal;
    private int confirmedHealth;
    private int confirmedRevision;

    // 실제 피해량과 대상 기준 명중 위치 및 탄환 방향 통지
    public event Action<int, Vector2, Vector2> Hit;
    internal event Action<int, int, bool> DamageDisplayed;

    // 확정된 피해와 독립적으로 재생할 명중 위치와 방향 통지
    public event Action<Vector2, Vector2> Impact;

    public bool IsInWaitRoom => Object != null && Object.IsValid && this.session != null &&
        this.session.CurrentScreen == SharedSession.Screen.Room;
    internal int DisplayHealth => this.pendingDamage.Count > 0
        ? Mathf.Max(0, this.confirmedHealth - this.pendingTotal)
        : LatestConfirmedHealth;
    internal float DisplayHealthFraction => Mathf.Clamp01((float)DisplayHealth / this.maxHealth);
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
        // 외형과 동일한 피격 범위에 필요한 참조 누락 기록
        if (this.appearance == null)
        {
            Debug.LogError("WaitRoomPlayerHealth의 SpriteRenderer 참조 누락", this);
        }
    }


    // 무피격 대기 종료 후 체력 회복
    public override void FixedUpdateNetwork()
    {
        // 상태 소유자만 예약한 회복 틱에 체력 변경
        if (!this.regeneratesHealth || !Object.HasStateAuthority || !IsInWaitRoom || !RecoveryTimer.Expired(Runner))
        {
            return;
        }

        // 최대 체력 이내에서 회복하고 부족한 경우에만 다음 회복 예약
        int recovered = Mathf.CeilToInt(this.maxHealth * RecoveryFraction);
        CurrentHealth = Mathf.Min(this.maxHealth, CurrentHealth + recovered);
        HealthRevision++;
        RecoveryTimer = CurrentHealth < this.maxHealth
            ? TickTimer.CreateFromSeconds(Runner, RecoveryInterval)
            : TickTimer.None;
    }


    // 대상이 사라질 때 이전 방의 미확정 표시 제거
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // 재스폰한 인스턴스가 이전 확정값을 재사용하지 않도록 초기화
        this.pendingDamage.Clear();
        this.pendingTotal = 0;
        this.confirmedHealth = 0;
        this.confirmedRevision = 0;
    }


    // 응답이 끊긴 경우 네트워크 체력 표시로 복귀
    public override void Render()
    {
        // 대기 중인 첫 탄환이 만료되면 포함 여부를 알 수 없는 예측 묶음 해제
        if (this.pendingDamage.Count == 0 || Time.unscaledTimeAsDouble < this.pendingDamage[0].ExpiresAt)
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

        if (Object.HasStateAuthority)
        {
            CurrentHealth = this.maxHealth;
        }
    }


    // 외형 기준의 현재 피격 범위 조회
    public bool TryGetHitBounds(out Bounds bounds)
    {
        // 씬 이동 중 표시에서 빠진 캐릭터 제외
        if (!IsInWaitRoom || this.appearance == null)
        {
            bounds = default;
            return false;
        }

        // 렌더링된 상대 위치와 같은 범위 반환
        bounds = this.appearance.bounds;
        return true;
    }


    // 발사자 화면에서 충돌 연출과 예상 피해 표시
    internal void PreviewHit(int shotId, int damage, Vector2 hitOffset, Vector2 direction)
    {
        // 대기실 명중에 한해 공격자 화면의 충돌 효과 재생
        if (!IsInWaitRoom)
        {
            return;
        }

        Impact?.Invoke(hitOffset, direction);

        // 같은 클라이언트가 피해를 확정하는 경우 즉시 호출되는 확정값 사용
        if (Object.HasStateAuthority)
        {
            return;
        }

        // 첫 명중 시 기준 체력을 고정해 확정 RPC보다 먼저 도착한 스냅샷의 이중 차감 방지
        if (this.pendingDamage.Count == 0)
        {
            this.confirmedHealth = LatestConfirmedHealth;
            this.confirmedRevision = Mathf.Max(this.confirmedRevision, HealthRevision);
        }

        int displayedDamage = Mathf.Min(DisplayHealth, damage);
        this.pendingDamage.Add(new PendingDamage(shotId, damage));
        this.pendingTotal += damage;
        DamageDisplayed?.Invoke(shotId, displayedDamage, false);
    }


    // 피격 결과를 현재 체력에 반영
    internal void ApplyDamage(int shotId, int damage, Vector2 hitOffset, Vector2 direction, PlayerRef attacker)
    {
        // 대기실에 있는 대상의 상태 소유자만 체력 변경
        if (!IsInWaitRoom || !Object.HasStateAuthority || damage <= 0)
        {
            return;
        }

        // 새 명중 시 무피격 대기 재시작
        if (this.regeneratesHealth)
        {
            RecoveryTimer = TickTimer.CreateFromSeconds(Runner, RecoveryDelay);
        }

        // 체력은 네트워크 속성으로 복제하고 명중 정보는 화면 연출로 전달
        int appliedDamage = Mathf.Min(CurrentHealth, damage);
        CurrentHealth -= appliedDamage;
        HealthRevision++;
        RPC_ShowHit(shotId, appliedDamage, CurrentHealth, HealthRevision, hitOffset, direction, attacker);
    }


    // 피해 이벤트를 모든 관전자 화면에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ShowHit(int shotId, int damage, int health, int revision, Vector2 hitOffset, Vector2 direction,
        PlayerRef attacker, RpcInfo info = default)
    {
        // 방을 떠난 클라이언트의 표시 갱신 제외
        if (!IsInWaitRoom)
        {
            return;
        }

        // 몸체 반응은 확정된 명중으로 재생
        Hit?.Invoke(damage, hitOffset, direction);

        // 원격 대상의 피해를 예측한 발사자에게 체력과 기존 숫자 보정
        bool isAttacker = Runner.LocalPlayer == attacker;

        if (isAttacker && !info.IsInvokeLocal)
        {
            ReconcileDamage(shotId, damage, health, revision);
            return;
        }

        // 피해자와 관전자 및 스스로 확정한 발사자에게 확정 숫자 표시
        DamageDisplayed?.Invoke(0, damage, false);

        if (!isAttacker)
        {
            Impact?.Invoke(hitOffset, direction);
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
