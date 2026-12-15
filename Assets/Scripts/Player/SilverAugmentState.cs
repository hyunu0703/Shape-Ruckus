using System.Collections.Generic;
using Fusion;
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


    private float firstAidRemaining;
    private float recoveryRemainder;

    // 일시 이동 효과와 보호막 반응 재사용 제한
    private double pursuitUntil;
    private double afterglowUntil;

    // 다탄과 늦게 도착한 명중 승인에 대한 공격 단위 중복 방지
    private const int RecentAttackCapacity = 256;
    private readonly HashSet<int> recentAttacks = new();
    private readonly Queue<int> attackOrder = new();

    // 공격 시작에 고정할 정지 상태와 반격 및 처치 강화
    private Vector2 stationaryPosition;
    private double lastMovedAt;
    private double riposteUntil;
    private double fervorUntil;

    // 승인된 공격별 대상 전환과 추가 피해의 소수 누적
    private NetworkBehaviourId previousTarget;
    private readonly Dictionary<int, SwitchHit> switchHits = new();
    private readonly Queue<int> switchOrder = new();

    // 대상별 화상 및 견제 재사용 제한과 진행 중 화상
    private readonly Dictionary<NetworkBehaviourId, (int Attack, double ReadyAt)> burnGates = new();
    private readonly Dictionary<NetworkBehaviourId, double> suppressionGates = new();
    private readonly List<BurnEffect> burns = new();
    private readonly List<NetworkBehaviourId> expiredGateSources = new();
    private int burnEventId;

    /// <summary>
    /// 한 공격에서 추가 피해를 받을 대상과 누적 반올림 상태
    /// </summary>
    private struct SwitchHit
    {
        // 승인 대상과 전체 피해 기준의 소수 손실 방지
        internal NetworkBehaviourId Target;
        internal float TotalDamage;
        internal int ReleasedDamage;
    }

    /// <summary>
    /// 대상 권한에서 실행할 한 공격의 화상 피해와 수명
    /// </summary>
    private struct BurnEffect
    {
        // 원래 발신자와 공격 구분 및 현재 생명 구간
        internal NetworkBehaviourId Shooter;
        internal int Attack;
        internal int Window;
        internal bool Area;
        internal double StartedAt;
        internal double NextTickAt;
        internal float TotalDamage;
        internal int ReleasedDamage;
    }


    // 플레이어 선택 원본과 체력 변경 API 연결
    internal SilverAugmentState(PlayerRoomState player, WaitRoomPlayerHealth health)
    {
        // Unity 생성 순서에 의존하지 않는 명시적 소유 관계 보관
        this.player = player;
        this.health = health;
        this.stationaryPosition = health.transform.position;
    }


    // 새 선택에 필요한 체력 보너스와 주기 시작 적용
    internal void OnSelected(SilverAugmentCatalog.Id id, double now)
    {
        // 경기 중 선택 즉시 반영하고 주기 보호막은 30초 후 첫 생성
        if (id == SilverAugmentCatalog.Id.SturdyFoundation)
        {
            this.player.RefreshMaxHealth();
        }
        else if (id == SilverAugmentCatalog.Id.CyclicBarrier)
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.CyclicBarrier, now + SilverAugmentCatalog.BarrierInterval);
        }
        else if (id == SilverAugmentCatalog.Id.Sentry)
        {
            // 선택 직후 정지 대기를 생략하지 않도록 위치와 시각 초기화
            this.stationaryPosition = this.health.CombatPosition;
            this.lastMovedAt = now;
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

        // 화상에 의한 사망 이후 회복과 주기 효과 생성 차단
        TickBurns(now);

        if (!this.health.CanUseAugments)
        {
            return;
        }

        // 미세한 위치 오차는 허용하되 누적 이동은 정지 기준점에서 판정
        RefreshStationary(now);

        // 낮은 체력의 응급 회복 재발동과 남은 회복 시간 계산
        if (Has(SilverAugmentCatalog.Id.FirstAid) && IsLowHealth() && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.FirstAid))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.FirstAid, now + SilverAugmentCatalog.FirstAidCooldown);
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
        if (Has(SilverAugmentCatalog.Id.CyclicBarrier) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.CyclicBarrier))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.CyclicBarrier, now + SilverAugmentCatalog.BarrierInterval);
            this.health.GrantShield(SilverAugmentCatalog.HealthAmount(
                this.health.MaxHealth, SilverAugmentCatalog.BarrierFraction), SilverAugmentCatalog.BarrierDuration);
        }
    }


    // 일반 공격 시작 시 탄약 조건의 피해 보너스 고정
    internal float GetAttackMultiplier(int ammo, int maxAmmo, bool consumesAmmo = true)
    {
        // 같은 공격의 모든 투사체에 동일한 합산 배율 적용
        float bonus = 0f;

        if (ammo == 1 && consumesAmmo && Has(SilverAugmentCatalog.Id.LastRound))
        {
            bonus += SilverAugmentCatalog.LastRoundBonus;
        }

        if (ammo == maxAmmo && Has(SilverAugmentCatalog.Id.OpeningRound))
        {
            bonus += SilverAugmentCatalog.OpeningRoundBonus;
        }

        // 일반 공격 자체를 강화하는 조건은 발사 시작 시점에 합산
        double now = this.health.Runner.SimulationTime;
        bonus += Has(SilverAugmentCatalog.Id.SharpBullets) ? SilverAugmentCatalog.SharpBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.HealthyOffense) &&
            this.health.CurrentHealth >= this.health.MaxHealth * SilverAugmentCatalog.HealthyThreshold
            ? SilverAugmentCatalog.HealthyBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.CorneredAssault) && IsLowHealth() ? SilverAugmentCatalog.CorneredBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.Sentry) && now - this.lastMovedAt >= SilverAugmentCatalog.SentryDelay &&
            (this.health.CombatPosition - this.stationaryPosition).sqrMagnitude <=
            SilverAugmentCatalog.MovementTolerance * SilverAugmentCatalog.MovementTolerance ? SilverAugmentCatalog.SentryBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.BarrierOffense) && this.health.Shield > 0 ? SilverAugmentCatalog.BarrierOffenseBonus : 0f;
        bonus += now < this.riposteUntil ? SilverAugmentCatalog.RiposteBonus : 0f;
        bonus += now < this.fervorUntil ? SilverAugmentCatalog.FervorBonus : 0f;

        return 1f + bonus;
    }


    // 일반 공격 강화 조회 후 한 번만 사용할 응수 소비
    internal float BeginNormalAttack(int ammo, int maxAmmo, bool consumesAmmo)
    {
        // 공격 시작 전에 현재 위치를 반영하고 점사 전체의 강화 배율 고정
        RefreshStationary(this.health.Runner.SimulationTime);
        float multiplier = GetAttackMultiplier(ammo, maxAmmo, consumesAmmo);
        this.riposteUntil = 0;
        return multiplier;
    }


    // 이동 누적에 따른 고정 포대 정지 대기 갱신
    private void RefreshStationary(double now)
    {
        // 기준점에서 허용 거리 이상 이동한 경우에만 대기 재시작
        Vector2 position = this.health.CombatPosition;

        if ((position - this.stationaryPosition).sqrMagnitude >
            SilverAugmentCatalog.MovementTolerance * SilverAugmentCatalog.MovementTolerance)
        {
            this.stationaryPosition = position;
            this.lastMovedAt = now;
        }
    }


    // 피격 대상의 최신 체력과 상태를 사용하는 일반 공격 전용 배율 조회
    internal float GetTargetBonus(WaitRoomPlayerHealth target, int targetHealth)
    {
        // 거리 조건은 명중 승인 시 두 캐릭터의 중심 거리 기준
        float distance = Vector2.Distance(this.health.CombatPosition, target.CombatPosition);
        float bonus = Has(SilverAugmentCatalog.Id.ClosePressure) && distance <= SilverAugmentCatalog.CloseRange
            ? SilverAugmentCatalog.CloseBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.DistanceAdvantage) && distance >= SilverAugmentCatalog.FarRange
            ? SilverAugmentCatalog.FarBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.FirstStrike) &&
            targetHealth >= target.MaxHealth * SilverAugmentCatalog.FirstStrikeThreshold ? SilverAugmentCatalog.FirstStrikeBonus : 0f;
        bonus += Has(SilverAugmentCatalog.Id.ExploitOpening) && (target.IsStunned || target.SlowMultiplier < 1f)
            ? SilverAugmentCatalog.OpeningBonus : 0f;
        return bonus;
    }


    // 적 플레이어의 실제 피해에 대한 응수 준비
    internal void OnDamaged(double now)
    {
        // 재사용 중 피격은 강화 유지시간을 갱신하지 않는 제한
        if (this.health.CanUseAugments && Has(SilverAugmentCatalog.Id.Riposte) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.Riposte))
        {
            this.riposteUntil = now + SilverAugmentCatalog.RiposteDuration;
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.Riposte, now + SilverAugmentCatalog.RiposteCooldown);
        }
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

        if (killed && Has(SilverAugmentCatalog.Id.HuntingFervor))
        {
            this.fervorUntil = now + SilverAugmentCatalog.FervorDuration;
        }
    }


    // 승인된 일반 공격의 대상 전환 추가 피해 처리
    internal void OnConfirmedNormalHit(NetworkBehaviourId target, int window, int attackId, int rawDamage, double now, bool isArea)
    {
        // 사망 후 도착한 승인과 중복 RPC는 기존 피해 승인 경계에서 차단
        if (!this.health.CanUseAugments || rawDamage <= 0)
        {
            return;
        }

        if (!this.switchHits.TryGetValue(attackId, out SwitchHit hit))
        {
            // 첫 명중은 비교 대상만 기록하고 새로운 공격의 첫 승인 대상으로 전환 판정
            bool canSwitch = Has(SilverAugmentCatalog.Id.SwitchFire) && this.previousTarget != default &&
                this.previousTarget != target && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SwitchFire);
            hit.Target = canSwitch ? target : default;
            this.previousTarget = target;

            if (canSwitch)
            {
                this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SwitchFire, now + SilverAugmentCatalog.SwitchCooldown);
            }

            this.switchOrder.Enqueue(attackId);

            if (this.switchOrder.Count > RecentAttackCapacity)
            {
                this.switchHits.Remove(this.switchOrder.Dequeue());
            }
        }

        // 같은 공격의 여러 탄환은 보너스 대상을 유지하고 전체 원본 피해 기준으로 반올림
        if (hit.Target == target)
        {
            hit.TotalDamage += rawDamage * SilverAugmentCatalog.SwitchBonus;
            int total = Mathf.RoundToInt(hit.TotalDamage);
            int additional = total - hit.ReleasedDamage;
            hit.ReleasedDamage = total;
            this.switchHits[attackId] = hit;
            // 원래 공격의 광역 구분을 유지해 흡혈 효율의 재분류 방지
            this.health.RequestAugmentDamage(target, window, additional, isArea);
        }
        else
        {
            this.switchHits[attackId] = hit;
        }
    }


    // 대상 권한에서 승인된 일반 공격의 화상과 약화 처리
    internal void OnIncomingNormalHit(WaitRoomPlayerHealth source, PlayerRoomState attacker,
        NetworkBehaviourId shooter, int attackId, int rawDamage, double now, bool isArea)
    {
        // 죽은 대상에 상태 효과를 남기지 않는 생존 경계
        if (!this.health.CanUseAugments)
        {
            return;
        }

        if (attacker.HasSilverAugment(SilverAugmentCatalog.Id.OpenWounds))
        {
            this.health.ApplySilverWounds();
        }

        // 공격자별 대상 재사용 제한을 유지하고 반복 명중으로 지속시간 연장 차단
        if (attacker.HasSilverAugment(SilverAugmentCatalog.Id.SuppressiveFire) &&
            (!this.suppressionGates.TryGetValue(source.Id, out double readyAt) || now >= readyAt))
        {
            TrimGate(this.suppressionGates, source.Id);
            this.suppressionGates[source.Id] = now + SilverAugmentCatalog.SuppressionCooldown;
            this.health.ApplySilverSuppression();
        }

        if (!attacker.HasSilverAugment(SilverAugmentCatalog.Id.EmberBullets))
        {
            return;
        }

        // 한 공격의 모든 명중 피해를 같은 화상에 합산하고 다른 공격은 3초 제한
        bool hasGate = this.burnGates.TryGetValue(shooter, out var gate);

        if (hasGate && gate.Attack != attackId && now < gate.ReadyAt)
        {
            return;
        }

        for (int index = 0; index < this.burns.Count; index++)
        {
            BurnEffect effect = this.burns[index];

            if (effect.Shooter == shooter && effect.Attack == attackId)
            {
                effect.TotalDamage += rawDamage * SilverAugmentCatalog.BurnFraction;
                this.burns[index] = effect;
                return;
            }
        }

        // 이미 끝난 같은 공격의 늦은 탄환으로 화상 재생성 차단
        if (hasGate && gate.Attack == attackId)
        {
            return;
        }

        TrimGate(this.burnGates, shooter);
        this.burnGates[shooter] = (attackId, now + SilverAugmentCatalog.BurnCooldown);
        this.burns.Add(new BurnEffect
        {
            Shooter = shooter,
            Attack = attackId,
            Window = this.health.DamageWindow,
            Area = isArea,
            StartedAt = now,
            NextTickAt = now + SilverAugmentCatalog.BurnInterval,
            TotalDamage = rawDamage * SilverAugmentCatalog.BurnFraction
        });
    }


    // 방에서 사라진 공격자의 재사용 기록 무제한 축적 방지
    private void TrimGate<T>(Dictionary<NetworkBehaviourId, T> gates, NetworkBehaviourId source)
    {
        // 만료 기록만 제거해 진행 중 재사용 제한 유지
        if (gates.Count < RecentAttackCapacity || gates.ContainsKey(source))
        {
            return;
        }

        // 방을 떠나 사라진 객체만 수집해 유효 대상의 재사용 제한 보존
        this.expiredGateSources.Clear();

        foreach (NetworkBehaviourId id in gates.Keys)
        {
            if (!this.health.Runner.TryFindBehaviour(id, out NetworkBehaviour behaviour) || behaviour == null)
            {
                this.expiredGateSources.Add(id);
            }
        }

        foreach (NetworkBehaviourId id in this.expiredGateSources)
        {
            gates.Remove(id);
        }
    }


    // 화상 피해를 원래 공격자와 현재 생명 구간으로 전달
    private void TickBurns(double now)
    {
        // 별도 명중 효과를 만들지 않는 0.5초 간격의 이차 피해
        for (int index = this.burns.Count - 1; index >= 0; index--)
        {
            BurnEffect effect = this.burns[index];

            if (now < effect.NextTickAt)
            {
                continue;
            }

            // 이탈한 공격자의 화상 제거와 원래 상태 권한으로 피해 표시 귀속
            if (!this.health.Runner.TryFindBehaviour(effect.Shooter, out NetworkBehaviour source) || source == null)
            {
                this.burns.RemoveAt(index);
                continue;
            }

            float progress = Mathf.Clamp01((float)((now - effect.StartedAt) / SilverAugmentCatalog.BurnDuration));
            int total = Mathf.RoundToInt(effect.TotalDamage * progress);
            int damage = total - effect.ReleasedDamage;
            effect.ReleasedDamage = total;
            effect.NextTickAt = now + SilverAugmentCatalog.BurnInterval;

            if (progress >= 1f)
            {
                this.burns.RemoveAt(index);
            }
            else
            {
                this.burns[index] = effect;
            }

            this.health.ApplyDamage(effect.Shooter, --this.burnEventId, effect.Window, damage,
                source.Object.StateAuthority, Vector2.zero, Vector2.zero, isSecondary: true, isArea: effect.Area);

            // 화상 사망으로 ResetLife가 목록을 비운 경우 순회 즉시 종료
            if (!this.health.CanUseAugments)
            {
                return;
            }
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

        if (Has(SilverAugmentCatalog.Id.AbsorptionEmber) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.AbsorptionEmber))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.AbsorptionEmber, now + SilverAugmentCatalog.AbsorptionCooldown);
            this.health.Heal(SilverAugmentCatalog.HealthAmount(this.health.MaxHealth, SilverAugmentCatalog.AbsorptionRecovery));
        }

        if (broken && Has(SilverAugmentCatalog.Id.ShieldAfterglow) && now >= this.player.GetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldAfterglow))
        {
            this.player.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.ShieldAfterglow, now + SilverAugmentCatalog.AfterglowCooldown);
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
        this.riposteUntil = 0;
        this.fervorUntil = 0;
        this.previousTarget = default;
        this.switchHits.Clear();
        this.switchOrder.Clear();
        this.burns.Clear();
        this.stationaryPosition = this.health.CombatPosition;
        this.lastMovedAt = now;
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
