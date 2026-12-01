using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 플레이어가 선택한 실버 증강의 일시 효과와 발동 제한 관리
/// </summary>
internal sealed class SilverAugmentState
{
    // 선택 원본과 체력 상태 소유자에 대한 명시적 참조
    private readonly PlayerRoomState player;
    private readonly WaitRoomPlayerHealth health;

    // 틱 기반 회복과 비전투 및 보호막 주기
    private double lastCombatAt;
    private double firstAidReadyAt;
    private double nextBarrierAt = double.PositiveInfinity;
    private float firstAidRemaining;
    private float recoveryRemainder;

    // 일시 이동 효과와 보호막 반응 재사용 제한
    private double pursuitUntil;
    private double afterglowUntil;
    private double afterglowReadyAt;
    private double absorptionReadyAt;

    // 다탄과 늦게 도착한 명중 승인에 대한 공격 단위 중복 방지
    private const int RecentAttackCapacity = 256;
    private readonly HashSet<int> recentAttacks = new();
    private readonly Queue<int> attackOrder = new();


    // 플레이어 선택 원본과 체력 변경 API 연결
    internal SilverAugmentState(PlayerRoomState player, WaitRoomPlayerHealth health)
    {
        // Unity 생성 순서에 의존하지 않는 명시적 소유 관계 보관
        this.player = player;
        this.health = health;
    }


    // 새 선택에 필요한 체력 보너스와 주기 시작 적용
    internal void OnSelected(SilverAugmentCatalog.Id id, double now)
    {
        // 경기 중 선택 즉시 반영하고 주기 보호막은 30초 후 첫 생성
        if (id == SilverAugmentCatalog.Id.SturdyFoundation)
        {
            this.health.IncreaseMaxHealth(SilverAugmentCatalog.HealthAmount(
                this.health.MaxHealth, SilverAugmentCatalog.MaxHealthBonus));
        }
        else if (id == SilverAugmentCatalog.Id.CyclicBarrier)
        {
            this.nextBarrierAt = now + SilverAugmentCatalog.BarrierInterval;
        }
    }


    // 상태 권한의 생존 틱에서 회복과 보호막 처리
    internal void Tick(double now, float deltaTime)
    {
        // 사망 및 부활 보호 중 신규 효과 발동 차단
        if (!this.health.CanUseAugments)
        {
            return;
        }

        // 낮은 체력의 응급 회복 재발동과 남은 회복 시간 계산
        if (Has(SilverAugmentCatalog.Id.FirstAid) && IsLowHealth() && now >= this.firstAidReadyAt)
        {
            this.firstAidReadyAt = now + SilverAugmentCatalog.FirstAidCooldown;
            this.firstAidRemaining = SilverAugmentCatalog.FirstAidDuration;
        }

        float recovery = 0f;

        if (this.firstAidRemaining > 0f)
        {
            float elapsed = Mathf.Min(deltaTime, this.firstAidRemaining);
            this.firstAidRemaining = Mathf.Max(0f, this.firstAidRemaining - elapsed);
            recovery += this.health.MaxHealth * SilverAugmentCatalog.FirstAidFraction *
                elapsed / SilverAugmentCatalog.FirstAidDuration;
        }

        if (Has(SilverAugmentCatalog.Id.Recuperation) && now - this.lastCombatAt >= SilverAugmentCatalog.NonCombatDelay)
        {
            recovery += this.health.MaxHealth * SilverAugmentCatalog.RecuperationPerSecond * deltaTime;
        }

        // 틱별 올림에 따른 과회복 방지를 위한 소수 회복량 누적
        this.recoveryRemainder += recovery;
        int wholeRecovery = Mathf.FloorToInt(this.recoveryRemainder);
        this.recoveryRemainder -= wholeRecovery;
        this.health.Heal(wholeRecovery);

        // 보호막 생성량은 발동 시점 최대 체력 기준으로 계산
        if (Has(SilverAugmentCatalog.Id.CyclicBarrier) && now >= this.nextBarrierAt)
        {
            this.nextBarrierAt = now + SilverAugmentCatalog.BarrierInterval;
            this.health.GrantShield(SilverAugmentCatalog.HealthAmount(
                this.health.MaxHealth, SilverAugmentCatalog.BarrierFraction), SilverAugmentCatalog.BarrierDuration);
        }
    }


    // 일반 공격 시작 시 탄약 조건의 피해 보너스 고정
    internal float GetAttackMultiplier(int ammo, int maxAmmo)
    {
        // 같은 공격의 모든 투사체에 동일한 합산 배율 적용
        float bonus = 0f;

        if (ammo == 1 && Has(SilverAugmentCatalog.Id.LastRound))
        {
            bonus += SilverAugmentCatalog.LastRoundBonus;
        }

        if (ammo == maxAmmo && Has(SilverAugmentCatalog.Id.OpeningRound))
        {
            bonus += SilverAugmentCatalog.OpeningRoundBonus;
        }

        return 1f + bonus;
    }


    // 선택된 투사체 보너스 조회
    internal float GetProjectileSpeedMultiplier()
    {
        // 즉발 삼각형 공격은 호출부에서 속도 증가 적용 제외
        return Has(SilverAugmentCatalog.Id.SteadyAim) ? 1f + SilverAugmentCatalog.ProjectileSpeedBonus : 1f;
    }


    // 선택된 게이지 회복 속도 배율 조회
    internal float GetReloadSpeedMultiplier()
    {
        // 회복 시간 대신 회복 속도에 증강 수치 적용
        return Has(SilverAugmentCatalog.Id.QuickReload) ? 1f + SilverAugmentCatalog.ReloadSpeedBonus : 1f;
    }


    // 생존 및 일시 이동 보너스 합산 조회
    internal float GetMovementMultiplier(double now)
    {
        // 각 증강은 한 번만 더하고 같은 효과의 재명중은 시간만 갱신
        float bonus = 0f;

        if (Has(SilverAugmentCatalog.Id.SurvivalInstinct) && IsLowHealth())
        {
            bonus += SilverAugmentCatalog.SurvivalSpeedBonus;
        }

        if (now < this.pursuitUntil)
        {
            bonus += SilverAugmentCatalog.PursuitSpeedBonus;
        }

        if (now < this.afterglowUntil)
        {
            bonus += SilverAugmentCatalog.AfterglowSpeedBonus;
        }

        return 1f + bonus;
    }


    // 승인된 플레이어 간 피해의 전투 시각 기록
    internal void RecordCombat(double now)
    {
        // 가해와 피격 모두 비전투 회복 대기 재시작
        this.lastCombatAt = now;
    }


    // 대상 상태 권한이 승인한 명중과 처치 보상 처리
    internal void OnPlayerHit(int attackId, bool killed, bool isNormalAttack, double now)
    {
        // 사망 후 도착한 승인으로 이동 효과와 회복 재생성 차단
        RecordCombat(now);

        if (!this.health.CanUseAugments)
        {
            return;
        }

        // 한 공격의 여러 탄환과 여러 대상에서도 이동 보너스는 한 번만 발동
        if (isNormalAttack && this.recentAttacks.Add(attackId))
        {
            this.attackOrder.Enqueue(attackId);

            if (this.attackOrder.Count > RecentAttackCapacity)
            {
                this.recentAttacks.Remove(this.attackOrder.Dequeue());
            }

            if (Has(SilverAugmentCatalog.Id.PursuingSteps))
            {
                this.pursuitUntil = now + SilverAugmentCatalog.PursuitDuration;
            }
        }

        if (killed && Has(SilverAugmentCatalog.Id.HuntingReward))
        {
            this.health.Heal(SilverAugmentCatalog.HealthAmount(this.health.MaxHealth, SilverAugmentCatalog.HuntingRecovery));
        }
    }


    // 실제 보호막 흡수와 피해 파괴에 대한 보상 처리
    internal void OnShieldDamaged(bool broken, double now)
    {
        // 치명적 피해로 사망한 뒤 회복과 이동 효과 생성 방지
        if (!this.health.CanUseAugments)
        {
            return;
        }

        if (Has(SilverAugmentCatalog.Id.AbsorptionEmber) && now >= this.absorptionReadyAt)
        {
            this.absorptionReadyAt = now + SilverAugmentCatalog.AbsorptionCooldown;
            this.health.Heal(SilverAugmentCatalog.HealthAmount(this.health.MaxHealth, SilverAugmentCatalog.AbsorptionRecovery));
        }

        if (broken && Has(SilverAugmentCatalog.Id.ShieldAfterglow) && now >= this.afterglowReadyAt)
        {
            this.afterglowReadyAt = now + SilverAugmentCatalog.AfterglowCooldown;
            this.afterglowUntil = now + SilverAugmentCatalog.AfterglowDuration;
        }
    }


    // 사망과 부활 사이 일시 효과와 부분 회복량 정리
    internal void ResetLife(double now)
    {
        // 재사용 대기시간은 유지하고 비전투 회복은 새 생명에서 다시 대기
        this.firstAidRemaining = 0f;
        this.recoveryRemainder = 0f;
        this.pursuitUntil = 0;
        this.afterglowUntil = 0;
        RecordCombat(now);
    }


    // 선택 상태의 단일 원본에서 증강 보유 여부 조회
    private bool Has(SilverAugmentCatalog.Id id)
    {
        // 네트워크 선택 배열을 별도 보유 목록으로 복제하지 않고 참조
        return this.player.HasSilverAugment(id);
    }


    // 현재 체력의 저체력 발동 조건 조회
    private bool IsLowHealth()
    {
        // 생존 중 임계값 이하의 체력 판정
        return this.health.CurrentHealth > 0 &&
            this.health.CurrentHealth <= this.health.MaxHealth * SilverAugmentCatalog.LowHealthThreshold;
    }
}
