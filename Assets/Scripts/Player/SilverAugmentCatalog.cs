using UnityEngine;

/// <summary>
/// 실버 증강의 고정 식별자와 선택 카드 정보 및 공통 수치 보관
/// </summary>
internal static class SilverAugmentCatalog
{
    // 선택 저장과 전투 규칙에서 공유하는 증강 식별자
    internal enum Id
    {
        None,
        SturdyFoundation,
        FirstAid,
        Recuperation,
        LastRound,
        OpeningRound,
        SteadyAim,
        PursuingSteps,
        SurvivalInstinct,
        ShieldAfterglow,
        AbsorptionEmber,
        HuntingReward,
        FinalExplosion,
        ThornArmor,
        QuickReload,
        CyclicBarrier,
        SharpBullets,
        ClosePressure,
        DistanceAdvantage,
        FirstStrike,
        HealthyOffense,
        CorneredAssault,
        Riposte,
        SuppressiveFire,
        Sentry,
        EmberBullets,
        OpenWounds,
        SwitchFire,
        BarrierOffense,
        ExploitOpening,
        HuntingFervor
    }

    // 체력 보완과 회복 발동 기준
    internal const float MaxHealthBonus = 0.08f;
    internal const float LowHealthThreshold = 0.30f;
    internal const float FirstAidFraction = 0.08f;
    internal const float FirstAidDuration = 4f;
    internal const float FirstAidCooldown = 25f;
    internal const float NonCombatDelay = 5f;
    internal const float RecuperationPerSecond = 0.02f;
    internal const float HuntingRecovery = 0.10f;

    // 공격 시작 시 고정할 피해와 투사체 및 장전 배율
    internal const float LastRoundBonus = 0.15f;
    internal const float OpeningRoundBonus = 0.10f;
    internal const float ProjectileSpeedBonus = 0.15f;
    internal const float ReloadSpeedBonus = 0.20f;

    // 일시 이동 보너스와 보호막 반응 제한
    internal const float PursuitSpeedBonus = 0.05f;
    internal const float PursuitDuration = 2f;
    internal const float SurvivalSpeedBonus = 0.08f;
    internal const float AfterglowSpeedBonus = 0.08f;
    internal const float AfterglowDuration = 2f;
    internal const float AfterglowCooldown = 12f;
    internal const float AbsorptionRecovery = 0.03f;
    internal const float AbsorptionCooldown = 10f;

    // 주기 보호막과 반사 및 사망 폭발 기준
    internal const float BarrierInterval = 30f;
    internal const float BarrierFraction = 0.10f;
    internal const float BarrierDuration = 10f;
    internal const float ReflectionFraction = 0.10f;
    internal const float ExplosionFraction = 0.50f;
    internal const float ExplosionRadius = 2f;
    internal const float ExplosionDelay = 0.6f;

    // 공격형 실버의 조건별 피해와 거리 기준
    internal const float SharpBonus = 0.10f;
    internal const float CloseRange = 3f;
    internal const float CloseBonus = 0.18f;
    internal const float FarRange = 6f;
    internal const float FarBonus = 0.15f;
    internal const float FirstStrikeThreshold = 0.90f;
    internal const float FirstStrikeBonus = 0.20f;
    internal const float HealthyThreshold = 0.80f;
    internal const float HealthyBonus = 0.12f;
    internal const float CorneredBonus = 0.18f;
    internal const float SentryDelay = 0.8f;
    internal const float MovementTolerance = 0.01f;
    internal const float SentryBonus = 0.15f;
    internal const float BarrierOffenseBonus = 0.12f;
    internal const float OpeningBonus = 0.15f;

    // 반격과 처치 보상의 유지 및 재사용 제한
    internal const float RiposteBonus = 0.18f;
    internal const float RiposteDuration = 3f;
    internal const float RiposteCooldown = 5f;
    internal const float FervorBonus = 0.18f;
    internal const float FervorDuration = 5f;
    internal const float SwitchBonus = 0.12f;
    internal const float SwitchCooldown = 3f;

    // 피격 대상 권한에서 관리할 화상과 회복 및 장전 억제
    internal const float BurnFraction = 0.08f;
    internal const float BurnDuration = 2f;
    internal const float BurnInterval = 0.5f;
    internal const float BurnCooldown = 3f;
    internal const float WoundReduction = 0.20f;
    internal const float WoundDuration = 2f;
    internal const float SuppressionReduction = 0.15f;
    internal const float SuppressionDuration = 2f;
    internal const float SuppressionCooldown = 5f;

    // 번호 순서와 일치하는 선택 카드 원본
    private static readonly Definition[] Definitions =
    {
        new Definition("튼튼한 기초", "최대 체력 8% 증가"),
        new Definition("응급 처치", "체력 30% 이하에서 최대 체력 8%를 4초간 회복\n재사용 25초"),
        new Definition("재정비", "플레이어와 5초간 피해 교환이 없으면\n최대 체력 2%를 매초 회복"),
        new Definition("마지막 한 발", "마지막 게이지를 소비한\n일반 공격 피해 15% 증가"),
        new Definition("첫 탄 장전", "게이지가 가득 찼을 때 시작한\n일반 공격 피해 10% 증가"),
        new Definition("안정된 조준", "일반 공격 투사체 속도 15% 증가"),
        new Definition("추격의 발걸음", "플레이어에게 일반 공격 명중 시\n2초간 이동속도 5% 증가"),
        new Definition("생존 본능", "체력 30% 이하에서\n이동속도 8% 증가"),
        new Definition("방패의 여운", "보호막이 피해로 파괴되면\n2초간 이동속도 8% 증가\n재사용 12초"),
        new Definition("흡수의 잔열", "보호막이 피해를 흡수하면\n최대 체력 3% 회복\n재사용 10초"),
        new Definition("사냥의 보상", "플레이어 처치 시\n최대 체력 10% 회복"),
        new Definition("최후의 폭발", "사망 0.6초 후 반경 2의 적에게\n최대 체력 50% 피해"),
        new Definition("가시 갑옷", "실제로 잃은 체력의 10%를\n공격자에게 반사"),
        new Definition("신속 장전", "공격 게이지 회복 속도 20% 증가"),
        new Definition("순환 방벽", "30초마다 최대 체력 10% 보호막\n10초 지속 · 중첩 없음"),
        new Definition("날카로운 탄환", "일반 공격 피해 10% 증가"),
        new Definition("근접 압박", "거리 3 이내인 적에게\n일반 공격 피해 18% 증가"),
        new Definition("거리의 이점", "거리 6 이상인 적에게\n일반 공격 피해 15% 증가"),
        new Definition("선제 타격", "체력 90% 이상인 적에게\n일반 공격 피해 20% 증가"),
        new Definition("여유로운 공세", "자신의 체력 80% 이상에서\n일반 공격 피해 12% 증가"),
        new Definition("궁지의 맹공", "자신의 체력 30% 이하에서\n일반 공격 피해 18% 증가"),
        new Definition("응수", "피격 후 3초 안의 다음 일반 공격 피해 +18%\n재사용 5초"),
        new Definition("견제 사격", "명중한 적의 게이지 회복 속도 15% 감소\n2초 지속 · 대상별 재사용 5초"),
        new Definition("고정 포대", "0.8초간 이동하지 않으면\n일반 공격 피해 15% 증가 · 이동 시 해제"),
        new Definition("불씨 탄환", "일반 공격 피해의 8%를 2초간 화상 피해\n대상별 재사용 3초"),
        new Definition("상처 벌리기", "일반 공격 명중 시 적의 회복량 20% 감소\n2초 지속 · 중첩 없음"),
        new Definition("전환 사격", "직전 공격과 다른 적 명중 시 12% 추가 피해\n재사용 3초 · 공격 단위 적용"),
        new Definition("방벽 공세", "자신에게 보호막이 있으면\n일반 공격 피해 12% 증가"),
        new Definition("빈틈 포착", "둔화 또는 기절한 적에게\n일반 공격 피해 15% 증가"),
        new Definition("사냥의 열기", "플레이어 처치 후 5초간 일반 공격 피해 +18%\n추가 처치 시 지속시간 갱신")
    };

    internal static int Count => Definitions.Length;

    /// <summary>
    /// 선택창에 표시할 실버 증강 이름과 효과 설명
    /// </summary>
    internal readonly struct Definition
    {
        // 표시 전용 불변 카드 정보
        internal readonly string Name;
        internal readonly string Description;


        // 고정 이름과 효과 문구 보관
        internal Definition(string name, string description)
        {
            // 선택 UI와 기획 수치의 표시 정보 전달
            Name = name;
            Description = description;
        }
    }


    // 저장된 번호의 유효 범위 확인
    internal static bool IsValid(int candidate)
    {
        // 시작 직업 번호와 별개인 실버 번호 범위 판정
        return candidate >= (int)Id.SturdyFoundation && candidate <= Count;
    }


    // 검증된 후보의 표시 정보 조회
    internal static Definition Get(int candidate)
    {
        // 잘못된 후보를 빈 카드로 감추지 않고 호출 오류 보고
        if (!IsValid(candidate))
        {
            throw new System.ArgumentOutOfRangeException(nameof(candidate));
        }

        return Definitions[candidate - 1];
    }


    // 정수 체력에 비율을 적용해 최소 한 단위의 효과 산출
    internal static int HealthAmount(int maxHealth, float fraction)
    {
        // 작은 체력에서도 회복과 보호막의 의미 유지
        return Mathf.Max(1, Mathf.RoundToInt(maxHealth * fraction));
    }
}
