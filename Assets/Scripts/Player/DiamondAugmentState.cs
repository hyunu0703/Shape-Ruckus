using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 다이아 증강의 공격 단위 강화와 승인 보상 및 생존 효과 관리
/// </summary>
internal sealed class DiamondAugmentState
{
    // 선택 원본과 전투 상태 소유자에 대한 명시적 의존
    private readonly PlayerRoomState player;
    private readonly WaitRoomPlayerHealth health;
    private readonly WaitRoomPlayerShooting shooting;

    // 공격 승인 중복 방지와 발사 시점 강화 기록
    private const int AttackCapacity = 256;
    private readonly Dictionary<int, AttackContext> attacks = new();
    private readonly Queue<int> attackOrder = new();
    private readonly HashSet<int> confirmedAttacks = new();
    private readonly Queue<int> confirmedOrder = new();

    // 일회 강화와 자원 회복 및 보호막 저장 수명
    private double linkedUntil;
    private double fullSince = double.NaN;
    private double lastCombatAt;
    private double finalAmmoAt = double.PositiveInfinity;
    private float storedDamage;
    private float healingRemainder;
    private int giantHits;

    // 결투 명중과 포위 조건 및 재사용 대기시간 연동
    private NetworkBehaviourId duelCandidate;
    private int duelHits;
    private double surroundedUntil;
    private readonly List<WaitRoomPlayerHealth> nearbyPlayers = new();
    private int cycleHits;
    internal event Action<float> SkillCooldownReductionRequested;

    /// <summary>
    /// 한 번의 공격 전체에 고정할 다이아 강화 정보
    /// </summary>
    internal readonly struct AttackModifiers
    {
        // 공격 배율과 분배할 저장 피해 및 자원 소비 여부
        internal readonly float DamageBonus;
        internal readonly int FlatDamage;
        internal readonly bool IsFree;


        // 공격 시작 상태를 불변 값으로 보관
        internal AttackModifiers(float damageBonus, int flatDamage, bool isFree)
        {
            // 후속 탄환과 승인 시점의 상태 변화로부터 같은 공격의 수치 보호
            DamageBonus = damageBonus;
            FlatDamage = flatDamage;
            IsFree = isFree;
        }
    }

    /// <summary>
    /// 승인 뒤 재발동과 마지막 탄약 소비를 판단할 공격 기록
    /// </summary>
    private readonly struct AttackContext
    {
        // 생명 구간과 강화 공격 및 마지막 게이지 소비 정보
        internal readonly int Window;
        internal readonly bool Linked;
        internal readonly bool SpentLast;
        internal readonly bool Area;


        // 승인에 필요한 발사 시점의 조건 보관
        internal AttackContext(int window, bool linked, bool spentLast, bool area)
        {
            // 늦은 승인에서 현재 탄약과 강화 상태를 다시 해석하지 않도록 고정
            Window = window;
            Linked = linked;
            SpentLast = spentLast;
            Area = area;
        }
    }


    // 플레이어와 체력 및 공격 게이지 소유자 연결
    internal DiamondAugmentState(PlayerRoomState player, WaitRoomPlayerHealth health, WaitRoomPlayerShooting shooting)
    {
        // 효과 처리에서 사용할 기존 상태 변경 API 참조 보관
        this.player = player;
        this.health = health;
        this.shooting = shooting;
    }


    // 선택 시 최대 게이지와 완충 준비 시각 적용
    internal void OnSelected(DiamondAugmentCatalog.Id id, double now)
    {
        // 단발 집중은 현재 탄약을 새 상한에 맞추고 과충전은 선택 후부터 준비
        if (id == DiamondAugmentCatalog.Id.SingleRound)
        {
            this.shooting.ClampAmmoCapacity();
        }

        if (id == DiamondAugmentCatalog.Id.OverchargedMagazine)
        {
            this.fullSince = this.shooting.AmmoCount == this.shooting.AmmoCapacity ? now : double.NaN;
        }
    }


    // 상태 권한의 생존 틱에서 지연 회복과 포위 및 완충 상태 갱신
    internal void Tick(double now)
    {
        // 사망 중 새 보상과 포위 효과 생성 차단
        if (!this.health.CanUseAugments)
        {
            return;
        }

        if (now >= this.finalAmmoAt)
        {
            this.finalAmmoAt = double.PositiveInfinity;
            this.shooting.RestoreAmmo(1f);
        }

        if (this.shooting.AmmoCount < this.shooting.AmmoCapacity)
        {
            this.fullSince = double.NaN;
        }
        else if (double.IsNaN(this.fullSince))
        {
            this.fullSince = now;
        }

        if (Has(DiamondAugmentCatalog.Id.BreakEncirclement))
        {
            UpdateEncirclement(now);
        }
    }


    // 일반 공격 발사 시 일회 강화와 마지막 탄약 조건 고정
    internal AttackModifiers BeginNormalAttack(int attackId, int ammo, int capacity, bool area, double now)
    {
        // 미소모 공격과 강화 공격을 현재 발사 단위에만 적용
        bool linked = Has(DiamondAugmentCatalog.Id.LinkedStrike) && now < this.linkedUntil;
        bool free = Has(DiamondAugmentCatalog.Id.OverchargedMagazine) && ammo == capacity &&
            !double.IsNaN(this.fullSince) && now - this.fullSince >= DiamondAugmentCatalog.OverchargeDelay;
        float bonus = linked ? DiamondAugmentCatalog.LinkedDamageBonus : 0f;
        bonus += free ? DiamondAugmentCatalog.OverchargeDamageBonus : 0f;
        bonus += Has(DiamondAugmentCatalog.Id.SingleRound) ? DiamondAugmentCatalog.SingleDamageBonus : 0f;
        bonus += GetPactDamageBonus();
        int flatDamage = 0;

        if (Has(DiamondAugmentCatalog.Id.ShieldCapacitor) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldCapacitor) && this.storedDamage >= 1f)
        {
            flatDamage = Mathf.FloorToInt(this.storedDamage);
            this.storedDamage = 0f;
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldCapacitor, now + DiamondAugmentCatalog.CapacitorCooldown);
        }

        if (Has(DiamondAugmentCatalog.Id.BloodPact))
        {
            this.health.PayHealthCost(DiamondAugmentCatalog.PactHealthCost);
        }

        this.linkedUntil = 0;
        this.fullSince = free ? now : double.NaN;
        this.attacks[attackId] = new AttackContext(this.health.DamageWindow, linked, ammo == 1 && !free, area);
        this.attackOrder.Enqueue(attackId);

        if (this.attackOrder.Count > AttackCapacity)
        {
            this.attacks.Remove(this.attackOrder.Dequeue());
        }

        return new AttackModifiers(bonus, flatDamage, free);
    }


    // 실제 승인된 피해와 처치 및 공격 단위 명중 보상 처리
    internal void OnConfirmedHit(NetworkBehaviourId target, int targetWindow, int attackId, int damage,
        bool normal, bool skill, bool killed, bool reflected, bool area, double now)
    {
        // 가해와 피격의 공통 비전투 대기 기준 갱신
        RecordCombat(now);

        if (!this.health.CanUseAugments)
        {
            return;
        }

        if (!reflected && Has(DiamondAugmentCatalog.Id.Vampirism))
        {
            this.healingRemainder += damage * DiamondAugmentCatalog.VampirismFraction *
                (area ? DiamondAugmentCatalog.AreaHealingScale : 1f);
            int recovered = Mathf.FloorToInt(this.healingRemainder);
            this.healingRemainder -= recovered;
            this.health.Heal(recovered);
        }

        if ((normal || skill) && !this.player.IsDuelAgainst(target))
        {
            this.player.ClearDuel();
        }

        if ((normal || skill) && target != this.duelCandidate)
        {
            // 같은 다탄 공격의 다른 대상 명중도 결투 준비 횟수 초기화
            this.duelCandidate = target;
            this.duelHits = 0;
        }

        if (killed && Has(DiamondAugmentCatalog.Id.HuntingChain) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.HuntingChain))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.HuntingChain, now + DiamondAugmentCatalog.ChainCooldown);
            this.shooting.RestoreAmmo(this.shooting.AmmoCapacity);
            SkillCooldownReductionRequested?.Invoke(DiamondAugmentCatalog.ChainReduction);
        }

        // 공격 발사 기록과 생명 구간이 일치하는 승인에만 공격 단위 효과 적용
        if (!normal || !this.attacks.TryGetValue(attackId, out AttackContext context) ||
            context.Window != this.health.DamageWindow || !this.confirmedAttacks.Add(attackId))
        {
            return;
        }

        this.confirmedOrder.Enqueue(attackId);

        if (this.confirmedOrder.Count > AttackCapacity)
        {
            this.confirmedAttacks.Remove(this.confirmedOrder.Dequeue());
        }

        OnNormalHit(target, targetWindow, context, killed, now);
    }


    // 일반 공격 한 번의 명중에 대한 자원과 성장 및 추가 피해 처리
    private void OnNormalHit(NetworkBehaviourId target, int targetWindow, AttackContext context, bool killed, double now)
    {
        // 명중 충전과 영구 공격력 성장은 투사체 수와 무관하게 한 번 적용
        if (Has(DiamondAugmentCatalog.Id.HitCharge))
        {
            this.shooting.RestoreAmmo(DiamondAugmentCatalog.HitAmmo);
        }

        this.player.AddAdaptationStack();

        if (Has(DiamondAugmentCatalog.Id.LinkedStrike) && !context.Linked)
        {
            this.linkedUntil = now + DiamondAugmentCatalog.LinkedDuration;
        }

        if (Has(DiamondAugmentCatalog.Id.FinalRound) && context.SpentLast && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.FinalRound))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.FinalRound, now + DiamondAugmentCatalog.FinalAmmoCooldown);
            this.finalAmmoAt = now + DiamondAugmentCatalog.FinalAmmoDelay;
        }

        if (Has(DiamondAugmentCatalog.Id.GiantStrike))
        {
            this.giantHits++;

            if (this.giantHits % DiamondAugmentCatalog.GiantHitCount == 0 && !killed)
            {
                // 실제 세 번째 승인 뒤 추가 피해 요청으로 미승인 명중의 성장 방지
                this.health.RequestAugmentDamage(target, targetWindow, SilverAugmentCatalog.HealthAmount(
                    this.health.MaxHealth, DiamondAugmentCatalog.GiantHealthFraction), context.Area);
            }
        }

        UpdateDuel(target);
        RequestCycleReduction(now);
    }


    // 같은 대상의 세 번째 명중에 네트워크 결투 상태 생성
    private void UpdateDuel(NetworkBehaviourId target)
    {
        // 다른 대상 명중 시 진행 중인 결투 준비 횟수 초기화
        if (!Has(DiamondAugmentCatalog.Id.DuelDeclaration))
        {
            return;
        }

        this.duelHits = target == this.duelCandidate ? this.duelHits + 1 : 1;
        this.duelCandidate = target;

        if (this.duelHits >= DiamondAugmentCatalog.DuelHits)
        {
            this.duelHits = 0;
            this.player.StartDuel(target);
        }
    }


    // 스킬 재사용 대기시간 시스템에 남은 시간 감소 요청 전달
    private void RequestCycleReduction(double now)
    {
        // 후보에서 제외한 효과의 미래 스킬 연동 경계
        if (!Has(DiamondAugmentCatalog.Id.CombatCycle) || now < this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.DiamondCombatCycle))
        {
            return;
        }

        this.cycleHits++;

        if (this.cycleHits >= DiamondAugmentCatalog.CycleHits)
        {
            this.cycleHits = 0;
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.DiamondCombatCycle, now + DiamondAugmentCatalog.CycleCooldown);
            SkillCooldownReductionRequested?.Invoke(DiamondAugmentCatalog.CycleReduction);
        }
    }


    // 실제 보호막 흡수량의 일부를 다음 공격용 피해로 저장
    internal void OnShieldAbsorbed(int amount)
    {
        // 사망 후 저장과 최대 체력 비례 상한 초과 방지
        if (this.health.CanUseAugments && Has(DiamondAugmentCatalog.Id.ShieldCapacitor))
        {
            this.storedDamage = Mathf.Min(this.health.MaxHealth * DiamondAugmentCatalog.CapacitorCap,
                this.storedDamage + amount * DiamondAugmentCatalog.CapacitorFraction);
        }
    }


    // 치명적인 피해를 한 번 막고 재사용 제한 설정
    internal bool TrySecondWind(double now)
    {
        // 기존 보호막 소모 이후 새 보호막으로 후속 공격만 방어
        if (!Has(DiamondAugmentCatalog.Id.SecondWind) || now < this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SecondWind))
        {
            return false;
        }

        this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SecondWind, now + DiamondAugmentCatalog.RevivalCooldown);
        this.health.GrantShield(SilverAugmentCatalog.HealthAmount(this.health.MaxHealth,
            DiamondAugmentCatalog.RevivalShield), DiamondAugmentCatalog.RevivalShieldDuration,
            WaitRoomPlayerHealth.ShieldSource.Revival);
        return true;
    }


    // 비전투와 포위 유지에 사용할 최근 플레이어 피해 시각 기록
    internal void RecordCombat(double now)
    {
        // 가해와 피격 모두 비전투 이동 준비 재시작
        this.lastCombatAt = now;
    }


    // 상시 이동과 비전투 추가 이동 배율 조회
    internal float GetMovementBonus(double now)
    {
        // 실버와 골드 이동 보너스에 더할 증가분만 반환
        if (!Has(DiamondAugmentCatalog.Id.SprintInstinct))
        {
            return 0f;
        }

        return DiamondAugmentCatalog.SprintBonus + (now - this.lastCombatAt >= SilverAugmentCatalog.NonCombatDelay
            ? DiamondAugmentCatalog.NonCombatSprintBonus : 0f);
    }


    // 포위 상태의 장전 속도 증가분 조회
    internal float GetReloadBonus()
    {
        // 복제된 포위 상태와 같은 조건을 자원 및 피해 계산에 공유
        return this.player.IsSurrounded ? DiamondAugmentCatalog.EncirclementReloadBonus : 0f;
    }


    // 스킬 피해 계산에 합산할 피의 계약 증가분 조회
    internal float GetPactDamageBonus()
    {
        // 스킬 시스템 없이도 연동 검증 가능한 순수 조회
        return Has(DiamondAugmentCatalog.Id.BloodPact) ? DiamondAugmentCatalog.PactDamageBonus : 0f;
    }


    // 미래 스킬 사용 시 피의 계약 체력 소모 연결
    internal void OnSkillUsed()
    {
        // 소모를 피해와 구분해 반사 및 피격 효과 재발동 방지
        if (Has(DiamondAugmentCatalog.Id.BloodPact))
        {
            this.health.PayHealthCost(DiamondAugmentCatalog.PactHealthCost);
        }
    }


    // 주변 적 수에 따른 포위 상태와 해제 유예 갱신
    private void UpdateEncirclement(double now)
    {
        // 재사용 버퍼로 같은 Runner의 살아 있는 적 플레이어만 수집
        this.nearbyPlayers.Clear();
        this.player.Runner.GetAllBehaviours(this.nearbyPlayers);
        int enemies = 0;
        Vector2 origin = this.health.transform.position;
        float rangeSquared = DiamondAugmentCatalog.EncirclementRadius * DiamondAugmentCatalog.EncirclementRadius;

        foreach (WaitRoomPlayerHealth candidate in this.nearbyPlayers)
        {
            if (candidate == this.health || !candidate.IsPlayer || candidate.IsDead || candidate.IsFrozen ||
                ((Vector2)candidate.transform.position - origin).sqrMagnitude > rangeSquared)
            {
                continue;
            }

            enemies++;

            if (enemies >= DiamondAugmentCatalog.EncirclementEnemies)
            {
                this.surroundedUntil = now + DiamondAugmentCatalog.EncirclementHold;
                break;
            }
        }

        this.player.SetSurrounded(now < this.surroundedUntil);
    }


    // 사망과 부활 사이 일시 강화 및 공격 승인 기록 정리
    internal void ResetLife(double now)
    {
        // 영구 성장과 생존 및 자원 효과의 재사용 제한은 유지
        this.linkedUntil = 0;
        this.fullSince = double.NaN;
        this.lastCombatAt = now;
        this.finalAmmoAt = double.PositiveInfinity;
        this.storedDamage = 0f;
        this.healingRemainder = 0f;
        this.giantHits = 0;
        this.duelHits = 0;
        this.surroundedUntil = 0;
        this.cycleHits = 0;
        this.attacks.Clear();
        this.attackOrder.Clear();
        this.confirmedAttacks.Clear();
        this.confirmedOrder.Clear();
        this.player.ClearDuel();
        this.player.SetSurrounded(false);
    }


    // 공통 선택 원본에서 다이아 보유 여부 조회
    private bool Has(DiamondAugmentCatalog.Id id)
    {
        // 다른 등급과 같은 네트워크 보유 원본 사용
        return this.player.HasDiamondAugment(id);
    }
}
