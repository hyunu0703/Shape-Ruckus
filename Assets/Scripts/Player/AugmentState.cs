using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 플레이어가 선택한 증강의 일시 효과와 능력치 보너스 및 발동 조건 관리
/// </summary>
internal sealed class AugmentState
{
    // 선택 원본과 체력 및 탄약 상태 소유자에 대한 명시적 참조
    private readonly PlayerRoomState player;
    private readonly WaitRoomPlayerHealth health;
    private readonly WaitRoomPlayerShooting shooting;

    // 이동과 정지 및 수풀 이탈 판정
    private const float MovingToleranceSquared = 0.000001f;
    private Vector2 lastTickPosition;
    private Vector2 stationaryPosition;
    private double lastMovedAt;
    private bool isMoving;
    private bool wasInsideBush;

    // 주변 적 조건의 최근 틱 판정 결과
    private readonly List<WaitRoomPlayerHealth> nearbyTargets = new(SharedSession.MaxPlayers);
    private int encirclingEnemies;
    private bool hasCloseEnemy;
    private bool hasWeakEnemy;

    // 시간 제한이 있는 이동속도와 방어 효과
    private double pursuitUntil;
    private double bushChargeUntil;
    private double restlessUntil;
    private double huntUntil;
    private double escapeUntil;
    private double rageUntil;
    private double combatDefenseUntil;

    // 다음 공격에 소비할 강화와 저장 피해
    private double lastAttackAt;
    private double perfectComboUntil;
    private double riposteUntil;
    private float storedDamage;

    // 공격별 명중 횟수와 약점 조준 대상
    private int hitAttack;
    private int hitCount;
    private NetworkBehaviourId focusTarget;
    private double focusUntil;
    private int focusedAttack;

    // 회복과 비전투 및 충격파 누적 상태
    private double lastCombatAt;
    private float emergencyRemaining;
    private float recoveryRemainder;
    private int incomingHits;

    // 피격 대상 권한에서 진행 중인 출혈
    private readonly List<BleedEffect> bleeds = new();
    private int bleedEventId;

    /// <summary>
    /// 대상 권한에서 실행할 한 공격의 출혈 피해와 수명
    /// </summary>
    private struct BleedEffect
    {
        // 원래 발신자와 공격 구분 및 현재 생명 구간
        internal NetworkBehaviourId Shooter;
        internal int Attack;
        internal int Window;
        internal double StartedAt;
        internal double NextTickAt;
        internal float TotalDamage;
        internal int ReleasedDamage;
    }


    // 플레이어 선택 원본과 체력 및 탄약 변경 API 연결
    internal AugmentState(PlayerRoomState player, WaitRoomPlayerHealth health, WaitRoomPlayerShooting shooting)
    {
        // Unity 생성 순서에 의존하지 않는 명시적 소유 관계 보관
        this.player = player;
        this.health = health;
        this.shooting = shooting;
    }


    // 새 선택에 필요한 즉시 변경과 주기 시작 적용
    internal void OnSelected(AugmentCatalog.Id id, double now)
    {
        // 상시 조회되는 능력치 외에 저장값 변경이 필요한 증강만 처리
        switch (id)
        {
            case AugmentCatalog.Id.SturdyRim:
            case AugmentCatalog.Id.SolidSide:
            case AugmentCatalog.Id.ThickWall:
            case AugmentCatalog.Id.Gigantism:
                this.player.RefreshMaxHealth();
                break;

            case AugmentCatalog.Id.CyclicBarrier:
                this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.CyclicBarrier, now + AugmentCatalog.BarrierInterval);
                break;

            case AugmentCatalog.Id.OneShot:
                this.shooting.ClampAmmoCapacity();
                break;
        }
    }


    // 상태 권한의 틱에서 조건 판정과 회복 및 보호막 처리
    internal void Tick(double now, float deltaTime)
    {
        // 부활 보호 중에도 이동속도와 방어에 사용할 위치 조건 유지
        TrackPosition(now);
        ScanNearbyEnemies();
        this.player.SetDamageReduction(GetDamageReduction(now));

        // 사망 및 부활 보호 중 신규 효과 발동 차단
        if (!this.health.CanUseAugments)
        {
            return;
        }

        // 출혈에 의한 사망 이후 회복과 주기 효과 생성 차단
        TickBleeds(now);

        if (!this.health.CanUseAugments)
        {
            return;
        }

        TriggerLowHealthEffects(now);
        TickRecovery(now, deltaTime);

        // 보호막 생성량은 발동 시점 최대 체력 기준으로 계산
        if (Has(AugmentCatalog.Id.CyclicBarrier) &&
            TryUseCooldown(PlayerRoomState.AugmentCooldown.CyclicBarrier, now, AugmentCatalog.BarrierInterval))
        {
            this.health.GrantShield(AugmentCatalog.HealthAmount(this.health.MaxHealth, AugmentCatalog.BarrierFraction),
                AugmentCatalog.BarrierDuration, WaitRoomPlayerHealth.ShieldSource.Cyclic);
        }
    }


    // 이번 틱의 이동 여부와 정지 시간 및 수풀 이탈 갱신
    private void TrackPosition(double now)
    {
        // 게이지와 피해 감소에 사용할 실제 위치 변화 확인
        Vector2 position = this.health.CombatPosition;
        this.isMoving = (position - this.lastTickPosition).sqrMagnitude > MovingToleranceSquared;
        this.lastTickPosition = position;

        // 미세한 위치 오차는 허용하되 누적 이동은 정지 기준점에서 판정
        if ((position - this.stationaryPosition).sqrMagnitude >
            AugmentCatalog.StationaryTolerance * AugmentCatalog.StationaryTolerance)
        {
            this.stationaryPosition = position;
            this.lastMovedAt = now;
        }

        // 수풀 안에서 밖으로 나온 첫 틱에만 돌격 시간 부여
        bool isInsideBush = this.health.IsInsideBush;

        if (this.wasInsideBush && !isInsideBush && Has(AugmentCatalog.Id.BushCharge))
        {
            this.bushChargeUntil = now + AugmentCatalog.BushChargeDuration;
        }

        this.wasInsideBush = isInsideBush;
    }


    // 거리 조건이 있는 증강을 보유한 경우에만 주변 적 집계
    private void ScanNearbyEnemies()
    {
        // 이전 틱의 조건 초기화
        this.encirclingEnemies = 0;
        this.hasCloseEnemy = false;
        this.hasWeakEnemy = false;

        if (!Has(AugmentCatalog.Id.KeepDistance) && !Has(AugmentCatalog.Id.WeakPrey) && !Has(AugmentCatalog.Id.BreakEncirclement))
        {
            return;
        }

        this.nearbyTargets.Clear();
        this.health.Runner.GetAllBehaviours(this.nearbyTargets);
        Vector2 position = this.health.CombatPosition;

        foreach (WaitRoomPlayerHealth target in this.nearbyTargets)
        {
            // 자신과 연습 대상 및 사망한 플레이어 제외
            if (target == this.health || !target.IsPlayer || !target.IsInWaitRoom || target.IsDead)
            {
                continue;
            }

            float distance = Vector2.Distance(position, target.CombatPosition);
            this.encirclingEnemies += distance <= AugmentCatalog.EncirclementRange ? 1 : 0;
            this.hasCloseEnemy |= distance <= AugmentCatalog.KeepDistanceRange;
            this.hasWeakEnemy |= distance <= AugmentCatalog.WeakPreyRange &&
                target.CurrentHealth <= target.MaxHealth * AugmentCatalog.HalfHealth;
        }
    }


    // 낮은 체력에서 발동하는 회복과 이동속도 및 보호막 시작
    private void TriggerLowHealthEffects(double now)
    {
        // 재사용 대기시간이 끝나도 저체력 상태라면 다시 발동
        if (!IsHealthAtMost(AugmentCatalog.LowHealth))
        {
            return;
        }

        if (Has(AugmentCatalog.Id.EmergencyRecovery) &&
            TryUseCooldown(PlayerRoomState.AugmentCooldown.EmergencyRecovery, now, AugmentCatalog.EmergencyCooldown))
        {
            this.emergencyRemaining = AugmentCatalog.EmergencyDuration;
        }

        if (Has(AugmentCatalog.Id.CrisisEscape) &&
            TryUseCooldown(PlayerRoomState.AugmentCooldown.CrisisEscape, now, AugmentCatalog.EscapeCooldown))
        {
            this.escapeUntil = now + AugmentCatalog.EscapeDuration;
        }

        if (Has(AugmentCatalog.Id.LastWall) &&
            TryUseCooldown(PlayerRoomState.AugmentCooldown.LastWall, now, AugmentCatalog.LastWallCooldown))
        {
            this.health.GrantShield(AugmentCatalog.HealthAmount(this.health.MaxHealth, AugmentCatalog.LastWallFraction),
                AugmentCatalog.LastWallDuration, WaitRoomPlayerHealth.ShieldSource.LastWall);
        }
    }


    // 응급 회복과 비전투 회복을 소수까지 누적해 적용
    private void TickRecovery(double now, float deltaTime)
    {
        // 남은 응급 회복 시간만큼 최대 체력 비율 분배
        float recovery = 0f;

        if (this.emergencyRemaining > 0f)
        {
            float elapsed = Mathf.Min(deltaTime, this.emergencyRemaining);
            this.emergencyRemaining -= elapsed;
            recovery += this.health.MaxHealth * AugmentCatalog.EmergencyHeal * elapsed / AugmentCatalog.EmergencyDuration;
        }

        if (Has(AugmentCatalog.Id.Regroup) && now - this.lastCombatAt >= AugmentCatalog.RegroupDelay)
        {
            recovery += this.health.MaxHealth * AugmentCatalog.RegroupHealPerSecond * deltaTime;
        }

        RecoverFraction(recovery);
    }


    // 작은 회복량의 반복 반올림 손실을 막는 소수 누적 회복
    private void RecoverFraction(float amount)
    {
        // 정수로 채워진 회복량만 체력 변경 API에 전달
        this.recoveryRemainder += amount;
        int wholeRecovery = Mathf.FloorToInt(this.recoveryRemainder);
        this.recoveryRemainder -= wholeRecovery;
        this.health.Heal(wholeRecovery);
    }


    // 공격 시작 시점의 피해 보너스를 고정하고 일회 강화 소비
    internal float BeginNormalAttack(int ammo, int capacity, int attackDamage, double now)
    {
        // 점사 전체에 같은 보너스를 적용하도록 소비 전에 합산
        float bonus = GetAttackBonus(ammo, capacity, attackDamage, now);
        this.perfectComboUntil = 0;
        this.riposteUntil = 0;
        this.storedDamage = 0f;
        this.lastAttackAt = now;
        this.restlessUntil = Has(AugmentCatalog.Id.RestlessWheel) ? now + AugmentCatalog.RestlessDuration : 0;
        return bonus;
    }


    // 공격자 자신의 조건에 따른 피해 보너스 합산
    private float GetAttackBonus(int ammo, int capacity, int attackDamage, double now)
    {
        // 상시 공격력과 게이지 조건
        float bonus = Has(AugmentCatalog.Id.SpinPower) || Has(AugmentCatalog.Id.SharpTip) || Has(AugmentCatalog.Id.HeavyFist)
            ? AugmentCatalog.BasicDamage : 0f;
        bonus += Has(AugmentCatalog.Id.OpeningCombo) && ammo == capacity ? AugmentCatalog.OpeningComboDamage : 0f;
        bonus += Has(AugmentCatalog.Id.OneShot) ? AugmentCatalog.OneShotDamage : 0f;
        bonus += Has(AugmentCatalog.Id.LastRound) && ammo == 1 ? AugmentCatalog.LastRoundDamage : 0f;

        // 자신의 체력과 위치 및 공격 간격 조건
        bonus += Has(AugmentCatalog.Id.CorneredCounter) && IsHealthAtMost(AugmentCatalog.HalfHealth)
            ? AugmentCatalog.CorneredDamage : 0f;
        bonus += Has(AugmentCatalog.Id.BloodRush) ? AugmentCatalog.BloodRushBonus * GetMissingHealth() : 0f;
        bonus += Has(AugmentCatalog.Id.SteadyStance) && IsStationary(now) ? AugmentCatalog.SteadyDamage : 0f;
        bonus += Has(AugmentCatalog.Id.BushAmbush) && this.health.IsInsideBush ? AugmentCatalog.BushAmbushDamage : 0f;
        bonus += Has(AugmentCatalog.Id.LongBreath) && now - this.lastAttackAt >= AugmentCatalog.LongBreathDelay
            ? AugmentCatalog.LongBreathDamage : 0f;

        // 이전 명중과 피격으로 준비한 일회 강화
        bonus += now < this.perfectComboUntil ? AugmentCatalog.PerfectComboDamage : 0f;
        bonus += now < this.riposteUntil ? AugmentCatalog.RiposteDamage : 0f;

        // 공격 전체의 고정 추가 피해를 같은 상한에 포함할 비율로 변환
        float flatDamage = this.storedDamage;
        flatDamage += Has(AugmentCatalog.Id.BodyWeight) ? this.health.MaxHealth * AugmentCatalog.BodyWeightFraction : 0f;
        return bonus + flatDamage / Mathf.Max(1, attackDamage);
    }


    // 피격 대상의 체력과 거리에 따른 피해 보너스 합산
    internal float GetTargetBonus(WaitRoomPlayerHealth target, int targetHealth)
    {
        // 명중 승인 시 두 캐릭터의 중심 거리 사용
        float distance = Vector2.Distance(this.health.CombatPosition, target.CombatPosition);
        float bonus = Has(AugmentCatalog.Id.CloseStrike) && distance <= AugmentCatalog.CloseStrikeRange
            ? AugmentCatalog.CloseStrikeDamage : 0f;
        bonus += Has(AugmentCatalog.Id.SniperInstinct)
            ? AugmentCatalog.SniperDamage * Mathf.Clamp01(distance / this.player.SelectedShape.Range) : 0f;
        bonus += Has(AugmentCatalog.Id.OpeningShot) && targetHealth >= target.MaxHealth * AugmentCatalog.OpeningShotHealth
            ? AugmentCatalog.OpeningShotDamage : 0f;
        bonus += Has(AugmentCatalog.Id.FinishingShot) && targetHealth <= target.MaxHealth * AugmentCatalog.LowHealth
            ? AugmentCatalog.FinishingDamage : 0f;
        return bonus;
    }


    // 준비된 약점 대상에 명중한 공격의 보너스 한 번 소비
    internal float ConsumeFocusBonus(NetworkBehaviourId target, int attackId, double now)
    {
        // 다른 대상과 시간이 지난 준비는 일반 명중으로 처리
        if (this.focusTarget == default || target != this.focusTarget || now >= this.focusUntil)
        {
            return 0f;
        }

        this.focusTarget = default;
        this.focusedAttack = attackId;
        return AugmentCatalog.WeakPointDamage;
    }


    // 경험치 상자에만 적용할 피해 보너스 조회
    internal float GetBoxBonus()
    {
        // 플레이어 피해와 분리된 상자 조건
        return Has(AugmentCatalog.Id.BoxHunter) ? AugmentCatalog.BoxDamage : 0f;
    }


    // 조건별 게이지 회복 시간 배율 조회
    internal float GetReloadTimeMultiplier()
    {
        // 회복 속도가 아닌 한 칸의 회복 시간을 곱해 감소
        float multiplier = Has(AugmentCatalog.Id.RapidSpin) ? AugmentCatalog.RapidSpinReload : 1f;
        multiplier *= Has(AugmentCatalog.Id.QuickHands) || Has(AugmentCatalog.Id.FastReload) ? AugmentCatalog.QuickReload : 1f;
        multiplier *= Has(AugmentCatalog.Id.MovingCharge) && this.isMoving ? AugmentCatalog.MovingChargeReload : 1f;
        return multiplier;
    }


    // 상시와 조건부 이동속도 보너스를 상한 안에서 합산
    internal float GetMovementBonus(double now)
    {
        // 상시 이동속도와 현재 상태 조건
        float bonus = Has(AugmentCatalog.Id.Rolling) ? AugmentCatalog.CircleSpeed : 0f;
        bonus += Has(AugmentCatalog.Id.LightBody) || Has(AugmentCatalog.Id.PushForward) ? AugmentCatalog.BasicSpeed : 0f;
        bonus += Has(AugmentCatalog.Id.DashReady) && this.shooting.AmmoCount == this.shooting.AmmoCapacity
            ? AugmentCatalog.DashReadySpeed : 0f;
        bonus += Has(AugmentCatalog.Id.BloodRush) ? AugmentCatalog.BloodRushBonus * GetMissingHealth() : 0f;
        bonus += Has(AugmentCatalog.Id.Indomitable) && IsHealthAtMost(AugmentCatalog.HalfHealth)
            ? AugmentCatalog.IndomitableSpeed : 0f;

        // 보유한 증강에 해당하는 주변 적 조건만 적용
        bonus += Has(AugmentCatalog.Id.KeepDistance) && this.hasCloseEnemy ? AugmentCatalog.KeepDistanceSpeed : 0f;
        bonus += Has(AugmentCatalog.Id.WeakPrey) && this.hasWeakEnemy ? AugmentCatalog.WeakPreySpeed : 0f;

        // 같은 효과의 재발동은 시간만 갱신하고 서로 다른 효과만 합산
        bonus += now < this.pursuitUntil ? AugmentCatalog.PursuitSpeed : 0f;
        bonus += now < this.bushChargeUntil ? AugmentCatalog.BushChargeSpeed : 0f;
        bonus += now < this.restlessUntil ? AugmentCatalog.RestlessSpeed : 0f;
        bonus += now < this.huntUntil ? AugmentCatalog.HuntSpeed : 0f;
        bonus += now < this.escapeUntil ? AugmentCatalog.EscapeSpeed : 0f;
        bonus += now < this.rageUntil ? AugmentCatalog.RageSpeed : 0f;
        return Mathf.Min(AugmentCatalog.MoveSpeedLimit, bonus);
    }


    // 받는 피해 감소를 상한 안에서 합산
    private float GetDamageReduction(double now)
    {
        // 상시 방어와 이동 및 정지와 포위 조건 합산
        float reduction = Has(AugmentCatalog.Id.IronFortress) ? AugmentCatalog.FortressReduction : 0f;
        reduction += Has(AugmentCatalog.Id.FlexibleBody) && this.isMoving ? AugmentCatalog.FlexibleReduction : 0f;
        reduction += Has(AugmentCatalog.Id.Firmness) && IsStationary(now) ? AugmentCatalog.FirmReduction : 0f;
        reduction += Has(AugmentCatalog.Id.BreakEncirclement) && this.encirclingEnemies >= AugmentCatalog.EncirclementEnemies
            ? AugmentCatalog.EncirclementReduction : 0f;
        reduction += now < this.combatDefenseUntil ? AugmentCatalog.CombatDefenseReduction : 0f;
        return Mathf.Min(AugmentCatalog.DamageReductionLimit, reduction);
    }


    // 대상 상태 권한이 승인한 명중과 처치 보상 처리
    internal void OnPlayerHit(NetworkBehaviourId target, int attackId, bool killed, bool isNormalAttack,
        int actualDamage, bool isReflected, double now)
    {
        // 영구 체력 성장은 사망 중 확정된 처치에도 적용
        this.lastCombatAt = now;

        if (killed)
        {
            this.player.AddPredationStack();
        }

        // 사망 후 도착한 승인으로 회복과 일시 효과 재생성 차단
        if (!this.health.CanUseAugments)
        {
            return;
        }

        if (!isReflected)
        {
            float lifeSteal = Has(AugmentCatalog.Id.Vampirism) ? AugmentCatalog.VampirismFraction :
                Has(AugmentCatalog.Id.Absorption) ? AugmentCatalog.AbsorptionFraction : 0f;
            RecoverFraction(actualDamage * lifeSteal);
        }

        if (isNormalAttack)
        {
            OnNormalHit(target, attackId, now);
        }

        if (killed)
        {
            OnPlayerKilled(now);
        }
    }


    // 일반 공격 한 번의 명중 보상과 모든 탄환 명중 판정
    private void OnNormalHit(NetworkBehaviourId target, int attackId, double now)
    {
        // 다음 공격 명중 이후 늦게 도착한 이전 공격의 중복 보상 차단
        if (attackId < this.hitAttack)
        {
            return;
        }

        if (attackId > this.hitAttack)
        {
            // 다탄과 관통에서도 공격당 첫 명중에만 보상 지급
            this.hitAttack = attackId;
            this.hitCount = 0;

            if (Has(AugmentCatalog.Id.Chase) || Has(AugmentCatalog.Id.HitAndRun))
            {
                this.pursuitUntil = now + AugmentCatalog.PursuitDuration;
            }

            if (Has(AugmentCatalog.Id.HitReload))
            {
                this.shooting.RestoreAmmo(AugmentCatalog.HitReloadAmmo);
            }

            // 강화된 두 번째 공격은 다음 강화를 다시 준비하지 않음
            if (Has(AugmentCatalog.Id.WeakPointAim) && attackId != this.focusedAttack)
            {
                this.focusTarget = target;
                this.focusUntil = now + AugmentCatalog.WeakPointDuration;
            }
        }

        this.hitCount++;

        if (this.hitCount == AugmentCatalog.PerfectComboHits && Has(AugmentCatalog.Id.PerfectCombo))
        {
            this.perfectComboUntil = now + AugmentCatalog.PerfectComboDuration;
        }

        if (this.hitCount == AugmentCatalog.CombatDefenseHits && Has(AugmentCatalog.Id.CombatDefense))
        {
            this.combatDefenseUntil = now + AugmentCatalog.CombatDefenseDuration;
        }
    }


    // 플레이어 처치에 따른 게이지와 체력 및 이동속도 보상
    private void OnPlayerKilled(double now)
    {
        // 도형별로 보유한 처치 보상만 적용
        if (Has(AugmentCatalog.Id.Hunter) || Has(AugmentCatalog.Id.HuntInstinct))
        {
            this.shooting.RestoreAmmo(AugmentCatalog.KillAmmo);
        }

        if (Has(AugmentCatalog.Id.HuntInstinct))
        {
            this.huntUntil = now + AugmentCatalog.HuntDuration;
        }

        if (Has(AugmentCatalog.Id.HuntFeast))
        {
            this.health.Heal(AugmentCatalog.HealthAmount(this.health.MaxHealth, AugmentCatalog.HuntFeastHeal));
        }
    }


    // 적 플레이어에게 받은 실제 피해의 전투 시각과 반응 처리
    internal void OnDamaged(int actualDamage, bool isNormalAttack, double now)
    {
        // 사망한 피격에는 전투 시각만 기록
        this.lastCombatAt = now;

        if (!this.health.CanUseAugments || actualDamage <= 0)
        {
            return;
        }

        if (Has(AugmentCatalog.Id.Payback))
        {
            this.storedDamage = Mathf.Min(this.health.MaxHealth * AugmentCatalog.PaybackLimit,
                this.storedDamage + actualDamage * AugmentCatalog.PaybackFraction);
        }

        // 반사와 출혈 및 충격파가 피격 반응을 반복 발동하는 상황 차단
        if (!isNormalAttack)
        {
            return;
        }

        if (Has(AugmentCatalog.Id.RageAdvance))
        {
            this.rageUntil = now + AugmentCatalog.RageDuration;
        }

        if (Has(AugmentCatalog.Id.Riposte))
        {
            this.riposteUntil = now + AugmentCatalog.RiposteDuration;
        }

        if (Has(AugmentCatalog.Id.Shockwave) && ++this.incomingHits >= AugmentCatalog.ShockwaveHits)
        {
            this.incomingHits = 0;
            this.health.TriggerShockwave(AugmentCatalog.HealthAmount(this.health.MaxHealth, AugmentCatalog.ShockwaveFraction));
        }
    }


    // 치명적인 피해에서 한 번 생존할 수 있는지 확인하고 재사용 시작
    internal bool TrySurviveLethal(double now)
    {
        // 보유 여부와 부활 후에도 유지되는 재사용 제한 확인
        return Has(AugmentCatalog.Id.UndyingSpin) &&
            TryUseCooldown(PlayerRoomState.AugmentCooldown.UndyingSpin, now, AugmentCatalog.UndyingCooldown);
    }


    // 승인된 명중의 출혈 피해를 공격 단위로 예약
    internal void AddBleed(NetworkBehaviourId shooter, int attackId, float damage, double now)
    {
        // 피해 상한에 이미 도달한 공격과 사망한 대상 제외
        if (damage <= 0f || !this.health.CanUseAugments)
        {
            return;
        }

        for (int index = 0; index < this.bleeds.Count; index++)
        {
            BleedEffect effect = this.bleeds[index];

            if (effect.Shooter == shooter && effect.Attack == attackId)
            {
                // 같은 공격의 다른 탄환은 기존 출혈에 피해만 합산
                effect.TotalDamage += damage;
                this.bleeds[index] = effect;
                return;
            }
        }

        this.bleeds.Add(new BleedEffect
        {
            Shooter = shooter,
            Attack = attackId,
            Window = this.health.DamageWindow,
            StartedAt = now,
            NextTickAt = now + AugmentCatalog.BleedInterval,
            TotalDamage = damage
        });
    }


    // 출혈 피해를 원래 공격자와 현재 생명 구간으로 전달
    private void TickBleeds(double now)
    {
        // 별도 명중 효과를 만들지 않는 일정 간격의 이차 피해
        for (int index = this.bleeds.Count - 1; index >= 0; index--)
        {
            BleedEffect effect = this.bleeds[index];

            if (now < effect.NextTickAt)
            {
                continue;
            }

            // 방을 떠난 공격자의 출혈 제거
            if (!this.health.Runner.TryFindBehaviour(effect.Shooter, out NetworkBehaviour source) || source == null)
            {
                this.bleeds.RemoveAt(index);
                continue;
            }

            // 전체 진행률 기준의 반올림으로 총 피해량 보존
            float progress = Mathf.Clamp01((float)((now - effect.StartedAt) / AugmentCatalog.BleedDuration));
            int total = Mathf.RoundToInt(effect.TotalDamage * progress);
            int damage = total - effect.ReleasedDamage;
            effect.ReleasedDamage = total;
            effect.NextTickAt += AugmentCatalog.BleedInterval;

            if (progress >= 1f)
            {
                this.bleeds.RemoveAt(index);
            }
            else
            {
                this.bleeds[index] = effect;
            }

            this.health.ApplyDamage(effect.Shooter, --this.bleedEventId, effect.Window, damage,
                source.Object.StateAuthority, Vector2.zero, Vector2.zero, isSecondary: true);

            // 출혈 사망으로 목록이 비워진 경우 순회 즉시 종료
            if (!this.health.CanUseAugments)
            {
                return;
            }
        }
    }


    // 사망과 부활 사이 일시 효과와 누적 상태 정리
    internal void ResetLife(double now)
    {
        // 재사용 대기시간은 유지하고 이전 생명의 이동과 방어 효과 제거
        this.pursuitUntil = 0;
        this.bushChargeUntil = 0;
        this.restlessUntil = 0;
        this.huntUntil = 0;
        this.escapeUntil = 0;
        this.rageUntil = 0;
        this.combatDefenseUntil = 0;

        // 다음 공격 강화와 피격 누적 및 출혈 제거
        this.perfectComboUntil = 0;
        this.riposteUntil = 0;
        this.storedDamage = 0f;
        this.focusTarget = default;
        this.incomingHits = 0;
        this.bleeds.Clear();

        // 새 생명의 회복과 정지 및 수풀 판정 기준 설정
        this.emergencyRemaining = 0f;
        this.recoveryRemainder = 0f;
        this.lastCombatAt = now;
        this.lastMovedAt = now;
        this.isMoving = false;
        this.lastTickPosition = this.health.CombatPosition;
        this.stationaryPosition = this.lastTickPosition;
        this.wasInsideBush = this.health.IsInsideBush;
    }


    // 대기시간이 끝난 증강의 다음 발동 시각 예약
    private bool TryUseCooldown(PlayerRoomState.AugmentCooldown augment, double now, float cooldown)
    {
        // 상태 권한 승계 후에도 이어지는 동기화 시각 사용
        if (now < this.player.GetAugmentReadyAt(augment))
        {
            return false;
        }

        this.player.SetAugmentReadyAt(augment, now + cooldown);
        return true;
    }


    // 기준 시간 이상 같은 자리에 머문 상태 확인
    private bool IsStationary(double now)
    {
        // 발사 직전의 이동도 다음 틱을 기다리지 않고 반영
        return now - this.lastMovedAt >= AugmentCatalog.StationaryDelay &&
            (this.health.CombatPosition - this.stationaryPosition).sqrMagnitude <=
            AugmentCatalog.StationaryTolerance * AugmentCatalog.StationaryTolerance;
    }


    // 현재 체력이 최대 체력의 지정 비율 이하인지 확인
    private bool IsHealthAtMost(float fraction)
    {
        // 생존 중인 체력만 조건 판정
        return this.health.CurrentHealth > 0 && this.health.CurrentHealth <= this.health.MaxHealth * fraction;
    }


    // 최대 체력 대비 잃은 체력 비율 조회
    private float GetMissingHealth()
    {
        // 초기화 전 최대 체력 0에서 잘못된 나눗셈 방지
        return 1f - Mathf.Clamp01(this.health.CurrentHealth / (float)Mathf.Max(1, this.health.MaxHealth));
    }


    // 선택 상태의 단일 원본에서 증강 보유 여부 조회
    private bool Has(AugmentCatalog.Id id)
    {
        // 네트워크 선택 배열을 별도 보유 목록으로 복제하지 않고 참조
        return this.player.HasAugment(id);
    }
}
