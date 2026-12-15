using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 골드 증강의 공격 준비와 명중 보상 및 실버 조합 효과 관리
/// </summary>
internal sealed class GoldAugmentState
{
    // 선택 원본과 전투 상태 소유자에 대한 명시적 의존
    private readonly PlayerRoomState player;
    private readonly WaitRoomPlayerHealth health;
    private readonly WaitRoomPlayerShooting shooting;

    // 저체력과 보호막 및 일시 강화의 수명
    private double retaliationUntil;
    private double momentumUntil;
    private double lastAttackAt;
    private float overhealRemainder;

    // 일반 공격 단위 중복 방지와 집중 대상
    private const int RecentAttackCapacity = 256;
    private readonly HashSet<int> recentAttacks = new();
    private readonly Queue<int> attackOrder = new();
    private readonly Dictionary<NetworkBehaviourId, PursuitState> pursuitTargets = new();
    private NetworkBehaviourId focusTarget;
    private int focusStacks;
    private double focusUntil;

    // 스킬 구현 전 후보에서 제외한 효과의 연동 상태
    private double crossNormalUntil;
    private double crossSkillUntil;
    private readonly HashSet<int> recentSkills = new();
    private readonly Queue<int> skillOrder = new();

    /// <summary>
    /// 한 번의 일반 공격 시작 시 고정할 피해 보너스
    /// </summary>
    internal readonly struct AttackModifiers
    {
        // 투사체 수와 무관한 공격 단위 강화 정보
        internal readonly float DamageBonus;
        internal readonly int FlatDamage;
        internal readonly NetworkBehaviourId FocusTarget;
        internal readonly float FocusBonus;


        // 공격 시작 상태를 모든 투사체에 공유할 값으로 고정
        internal AttackModifiers(float damageBonus, int flatDamage, NetworkBehaviourId focusTarget, float focusBonus)
        {
            // 이후 명중과 선택 변화에 의한 같은 공격 내 배율 변동 방지
            DamageBonus = damageBonus;
            FlatDamage = flatDamage;
            FocusTarget = focusTarget;
            FocusBonus = focusBonus;
        }
    }

    /// <summary>
    /// 대상별 연속 명중 횟수와 둔화 재발동 제한
    /// </summary>
    private struct PursuitState
    {
        // 대상별 독립적인 둔화 진행 상태
        internal int Hits;
        internal double ReadyAt;
    }


    // 플레이어와 체력 및 게이지 상태 소유자 연결
    internal GoldAugmentState(PlayerRoomState player, WaitRoomPlayerHealth health, WaitRoomPlayerShooting shooting)
    {
        // 전투 규칙에서 사용할 필수 참조 보관
        this.player = player;
        this.health = health;
        this.shooting = shooting;
    }


    // 선택 직후 추가 탄약 칸 적용
    internal void OnSelected(GoldAugmentCatalog.Id id)
    {
        // 이미 충전한 탄약을 유지하며 추가 최대치 한 칸 지급
        if (id == GoldAugmentCatalog.Id.ReserveMagazine)
        {
            this.shooting.AddCapacityAmmo();
        }
    }


    // 생존 틱의 저체력 보호막과 긴급 장전 처리
    internal void Tick(double now)
    {
        // 기존 실버와 같은 생존 및 부활 보호 기준 적용
        if (!this.health.CanUseAugments || this.health.CurrentHealth > this.health.MaxHealth * SilverAugmentCatalog.LowHealthThreshold)
        {
            return;
        }

        if (Has(GoldAugmentCatalog.Id.EmergencyBarrier) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.EmergencyBarrier))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.EmergencyBarrier, now + GoldAugmentCatalog.EmergencyShieldCooldown);
            this.health.GrantShield(SilverAugmentCatalog.HealthAmount(this.health.MaxHealth,
                GoldAugmentCatalog.EmergencyShieldFraction), GoldAugmentCatalog.EmergencyShieldDuration,
                WaitRoomPlayerHealth.ShieldSource.Emergency);
        }

        if (Has(GoldAugmentCatalog.Id.EmergencyReload) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.EmergencyReload))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.EmergencyReload, now + GoldAugmentCatalog.EmergencyReloadCooldown);
            this.shooting.RestoreAmmo(GoldAugmentCatalog.EmergencyAmmo);
        }
    }


    // 일반 공격 시작 시 보너스를 고정하고 일회 강화 소비
    internal AttackModifiers BeginNormalAttack(double now)
    {
        // 공격 준비와 교차 강화는 피해 증가, 체력과 반격은 고정 추가 피해로 분리
        float bonus = Has(GoldAugmentCatalog.Id.AttackPreparation) &&
            now - this.lastAttackAt >= GoldAugmentCatalog.PreparationDelay ? GoldAugmentCatalog.PreparationBonus : 0f;
        int flatDamage = Has(GoldAugmentCatalog.Id.HealthPower)
            ? SilverAugmentCatalog.HealthAmount(this.health.MaxHealth, GoldAugmentCatalog.HealthDamageFraction) : 0;

        if (now < this.retaliationUntil)
        {
            flatDamage += SilverAugmentCatalog.HealthAmount(this.health.MaxHealth, GoldAugmentCatalog.RetaliationFraction);
        }

        if (now < this.crossNormalUntil)
        {
            bonus += GoldAugmentCatalog.CrossBonus;
        }

        float focusBonus = Has(GoldAugmentCatalog.Id.FocusFire) && now < this.focusUntil
            ? this.focusStacks * GoldAugmentCatalog.FocusBonusPerHit : 0f;
        this.lastAttackAt = now;
        this.retaliationUntil = 0;
        this.crossNormalUntil = 0;
        return new AttackModifiers(bonus, flatDamage, this.focusTarget, focusBonus);
    }


    // 승인된 플레이어 명중과 처치 및 보호막 파괴 보상 처리
    internal void OnPlayerHit(NetworkBehaviourId target, int targetWindow, int attackId, bool killed,
        bool isNormalAttack, bool brokeShield, double now)
    {
        // 사망 폭발의 처치도 영구 성장에 반영하고 회복과 일시 효과는 별도 제한
        if (killed && this.health.IsInWaitRoom)
        {
            this.player.AddFeastStack();
        }

        // 사망 후 도착한 승인으로 일시 효과와 장전 보상 생성 차단
        if (!this.health.CanUseAugments)
        {
            return;
        }

        if (isNormalAttack && this.recentAttacks.Add(attackId))
        {
            this.attackOrder.Enqueue(attackId);

            if (this.attackOrder.Count > RecentAttackCapacity)
            {
                this.recentAttacks.Remove(this.attackOrder.Dequeue());
            }

            OnNormalHit(target, targetWindow, now);
        }
        else if (isNormalAttack && target != this.focusTarget)
        {
            // 같은 공격이 다른 플레이어도 맞힌 경우 집중 유지 차단
            this.focusTarget = target;
            this.focusStacks = 0;
            this.focusUntil = 0;
        }

        // 파괴 보상은 명중 횟수와 독립적으로 같은 공격의 실제 파괴 결과 반영
        if (brokeShield && Has(GoldAugmentCatalog.Id.ShieldBreaker) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldBreaker))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldBreaker, now + GoldAugmentCatalog.ShieldBreakCooldown);
            this.shooting.RestoreAmmo(GoldAugmentCatalog.ShieldBreakAmmo);
        }

        if (killed)
        {
            if (Has(GoldAugmentCatalog.Id.HuntingMomentum))
            {
                this.momentumUntil = now + GoldAugmentCatalog.MomentumDuration;
            }
        }
    }


    // 일반 공격 한 번의 명중에 대한 집중과 둔화 및 스킬 강화 처리
    private void OnNormalHit(NetworkBehaviourId target, int targetWindow, double now)
    {
        // 다른 플레이어 명중 또는 시간 만료 시 집중 중첩 초기화
        if (Has(GoldAugmentCatalog.Id.FocusFire))
        {
            this.focusStacks = target == this.focusTarget && now < this.focusUntil ? this.focusStacks : 0;
            this.focusTarget = target;
            this.focusStacks = Mathf.Min(GoldAugmentCatalog.FocusMaxStacks, this.focusStacks + 1);
            this.focusUntil = now + GoldAugmentCatalog.FocusExpiry;
        }

        if (Has(GoldAugmentCatalog.Id.CrossAttack))
        {
            this.crossSkillUntil = now + GoldAugmentCatalog.CrossDuration;
        }

        if (!Has(GoldAugmentCatalog.Id.RelentlessPursuit))
        {
            return;
        }

        // 장시간 방에서 사라진 대상 식별자의 무제한 축적 방지
        if (this.pursuitTargets.Count >= RecentAttackCapacity && !this.pursuitTargets.ContainsKey(target))
        {
            this.pursuitTargets.Clear();
        }

        this.pursuitTargets.TryGetValue(target, out PursuitState state);

        if (now < state.ReadyAt)
        {
            return;
        }

        state.Hits++;

        if (state.Hits >= GoldAugmentCatalog.PursuitHits)
        {
            state.Hits = 0;
            state.ReadyAt = now + GoldAugmentCatalog.PursuitCooldown;
            this.shooting.RequestPursuitSlow(target, targetWindow);
        }

        this.pursuitTargets[target] = state;
    }


    // 보호막 전체가 피해로 소진된 뒤 다음 일반 공격 강화 예약
    internal void OnShieldBroken(double now)
    {
        // 자연 만료와 치명적 피해 이후 예약 제외
        if (this.health.CanUseAugments && Has(GoldAugmentCatalog.Id.ShieldRetaliation) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldRetaliation))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldRetaliation, now + GoldAugmentCatalog.RetaliationCooldown);
            this.retaliationUntil = now + GoldAugmentCatalog.RetaliationWindow;
        }
    }


    // 초과 회복량을 소수 손실 없이 보호막으로 전환
    internal void OnOverheal(int amount)
    {
        // 작은 틱 회복을 매번 올림하지 않도록 전환 잔여량 누적
        if (amount <= 0 || !Has(GoldAugmentCatalog.Id.Overhealing))
        {
            return;
        }

        this.overhealRemainder += amount * GoldAugmentCatalog.OverhealConversion * this.health.ShieldGenerationMultiplier;
        int shield = Mathf.FloorToInt(this.overhealRemainder);
        this.overhealRemainder -= shield;

        if (shield > 0)
        {
            this.health.AddOverhealShield(shield);
        }
    }


    // 처치 후 일시 이동속도 보너스 조회
    internal float GetMovementBonus(double now)
    {
        // 실버 이동 보너스와 호출부에서 합산
        return now < this.momentumUntil ? GoldAugmentCatalog.MomentumMoveBonus : 0f;
    }


    // 처치 후 일시 게이지 회복 속도 보너스 조회
    internal float GetReloadBonus(double now)
    {
        // 실버 회복 속도와 호출부에서 합산
        return now < this.momentumUntil ? GoldAugmentCatalog.MomentumReloadBonus : 0f;
    }


    // 스킬 구현에서 사용할 피해 계산 연동 지점
    internal int GetSkillDamage(int baseDamage, double now)
    {
        // 순수 조회와 강화 소비를 분리해 다단 스킬 전체에 동일한 배율 적용 가능
        float bonus = Has(GoldAugmentCatalog.Id.SkillAmplification) ? GoldAugmentCatalog.SkillDamageBonus : 0f;
        bonus += this.player.DiamondAugments.GetPactDamageBonus();

        if (now < this.crossSkillUntil)
        {
            bonus += GoldAugmentCatalog.CrossBonus;
        }

        return Mathf.Max(0, Mathf.RoundToInt(baseDamage * (1f + bonus)));
    }


    // 스킬 사용 시작 시 일회 스킬 강화 소비
    internal void OnSkillUsed()
    {
        // 미래 스킬 발사부에서 피해 배율 고정 후 한 번 호출할 소비 경계
        this.crossSkillUntil = 0;
        this.player.DiamondAugments.OnSkillUsed();
    }


    // 승인된 스킬 명중에 대한 보호막과 일반 공격 강화 및 장전 연동 지점
    internal void OnSkillHit(int skillId, double now)
    {
        // 다단 스킬과 다수 대상의 같은 스킬 사용 중복 발동 차단
        if (!this.health.CanUseAugments || !this.recentSkills.Add(skillId))
        {
            return;
        }

        this.skillOrder.Enqueue(skillId);

        if (this.skillOrder.Count > RecentAttackCapacity)
        {
            this.recentSkills.Remove(this.skillOrder.Dequeue());
        }

        if (Has(GoldAugmentCatalog.Id.SkillBarrier) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SkillBarrier))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SkillBarrier, now + GoldAugmentCatalog.SkillShieldCooldown);
            this.health.GrantShield(SilverAugmentCatalog.HealthAmount(this.health.MaxHealth,
                GoldAugmentCatalog.SkillShieldFraction), GoldAugmentCatalog.SkillShieldDuration,
                WaitRoomPlayerHealth.ShieldSource.Skill);
        }

        if (Has(GoldAugmentCatalog.Id.CrossAttack))
        {
            this.crossNormalUntil = now + GoldAugmentCatalog.CrossDuration;
        }

        if (Has(GoldAugmentCatalog.Id.CombatCycle) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.GoldCombatCycle))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.GoldCombatCycle, now + GoldAugmentCatalog.CycleCooldown);
            this.shooting.RestoreAmmo(GoldAugmentCatalog.CycleAmmo);
        }
    }


    // 사망과 부활 사이 일시 효과 정리
    internal void ResetLife(double now)
    {
        // 영구 중첩과 재사용 제한은 유지하고 이전 생명의 강화와 대상 카운터 제거
        this.retaliationUntil = 0;
        this.momentumUntil = 0;
        this.crossNormalUntil = 0;
        this.crossSkillUntil = 0;
        this.focusStacks = 0;
        this.focusUntil = 0;
        this.overhealRemainder = 0f;
        this.lastAttackAt = now;
        this.pursuitTargets.Clear();
    }


    // 네트워크 선택 원본에서 골드 보유 여부 조회
    private bool Has(GoldAugmentCatalog.Id id)
    {
        // 별도 보유 목록 없이 실버와 같은 저장 원본 사용
        return this.player.HasGoldAugment(id);
    }
}
