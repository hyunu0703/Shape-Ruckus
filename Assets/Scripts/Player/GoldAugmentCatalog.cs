/// <summary>
/// 골드 증강의 고정 식별자와 효과 수치 및 선택 가능 상태 보관
/// </summary>
internal static class GoldAugmentCatalog
{
    // 기존 실버 저장 번호와 겹치지 않는 골드 식별자
    internal const int FirstId = 101;
    internal enum Id
    {
        None,
        FeastGrowth = FirstId,
        HealthPower,
        EmergencyBarrier,
        LongRange,
        SkillBarrier,
        SkillAmplification,
        ShieldAmplification,
        AttackPreparation,
        FocusFire,
        CrossAttack,
        EmergencyReload,
        CombatCycle,
        ReserveMagazine,
        ShieldBreaker,
        Overhealing,
        ShieldRetaliation,
        HuntingMomentum,
        RelentlessPursuit,
        FinishingBlow
    }

    // 체력 성장과 저체력 생존 수치
    internal const float FeastHealthPerStack = 0.05f;
    internal const int FeastMaxStacks = 5;
    internal const float HealthDamageFraction = 0.05f;
    internal const float EmergencyShieldFraction = 0.40f;
    internal const float EmergencyShieldDuration = 4f;
    internal const float EmergencyShieldCooldown = 30f;
    internal const float EmergencyReloadCooldown = 20f;
    internal const float EmergencyAmmo = 1f;
    internal const float RangeBonus = 2f;

    // 공격 준비와 대상 집중 및 마무리 피해
    internal const float PreparationDelay = 3f;
    internal const float PreparationBonus = 0.35f;
    internal const float FocusBonusPerHit = 0.05f;
    internal const int FocusMaxStacks = 4;
    internal const float FocusExpiry = 3f;
    internal const float FinisherBonus = 0.20f;

    // 보호막 생성과 파괴 및 초과 회복 전환
    internal const float ShieldBonus = 0.50f;
    internal const float ShieldDamageBonus = 0.40f;
    internal const float ShieldBreakAmmo = 0.5f;
    internal const float ShieldBreakCooldown = 8f;
    internal const float OverhealConversion = 0.50f;
    internal const float OverhealCap = 0.10f;
    internal const float OverhealDuration = 4f;
    internal const float RetaliationFraction = 0.05f;
    internal const float RetaliationWindow = 4f;
    internal const float RetaliationCooldown = 10f;

    // 처치 이동 및 장전 보너스와 대상별 둔화 제한
    internal const float MomentumDuration = 5f;
    internal const float MomentumMoveBonus = 0.10f;
    internal const float MomentumReloadBonus = 0.30f;
    internal const int PursuitHits = 3;
    internal const float SlowFraction = 0.20f;
    internal const float SlowDuration = 1f;
    internal const float PursuitCooldown = 6f;

    // 스킬 구현 시 연결할 피해 및 명중 수치
    internal const float SkillDamageBonus = 0.50f;
    internal const float SkillShieldFraction = 0.20f;
    internal const float SkillShieldDuration = 4f;
    internal const float SkillShieldCooldown = 8f;
    internal const float CrossBonus = 0.20f;
    internal const float CrossDuration = 4f;
    internal const float CycleAmmo = 1f;
    internal const float CycleCooldown = 8f;

    // 기획서 순서와 일치하는 카드 표시 원본
    private static readonly SilverAugmentCatalog.Definition[] Definitions =
    {
        new SilverAugmentCatalog.Definition("포식 성장", "처치 시 기본 최대 체력 5% 영구 증가\n최대 5중첩"),
        new SilverAugmentCatalog.Definition("체력의 힘", "일반 공격 1회에 최대 체력 5% 추가 피해\n여러 투사체에 분배"),
        new SilverAugmentCatalog.Definition("위기 방벽", "체력 30% 이하에서 최대 체력 40% 보호막\n4초 지속 · 재사용 30초"),
        new SilverAugmentCatalog.Definition("장거리 사격", "일반 공격 사거리 +2"),
        new SilverAugmentCatalog.Definition("스킬 방벽", "스킬 명중 시 최대 체력 20% 보호막\n4초 지속 · 재사용 8초"),
        new SilverAugmentCatalog.Definition("스킬 증폭", "스킬 피해 50% 증가"),
        new SilverAugmentCatalog.Definition("보호막 증폭", "자신이 생성하는 보호막량 50% 증가"),
        new SilverAugmentCatalog.Definition("공격 준비", "일반 공격 3초 미사용 시\n다음 일반 공격 피해 35% 증가"),
        new SilverAugmentCatalog.Definition("집중 사격", "같은 대상 연속 명중 시 피해 +5%, 최대 +20%\n3초 미명중 또는 다른 대상 명중 시 초기화"),
        new SilverAugmentCatalog.Definition("교차 공격", "일반 공격 명중은 다음 스킬을,\n스킬 명중은 다음 일반 공격을 20% 강화\n4초간 보유"),
        new SilverAugmentCatalog.Definition("긴급 장전", "체력 30% 이하에서 공격 게이지 1칸 회복\n재사용 20초"),
        new SilverAugmentCatalog.Definition("전투 순환", "스킬 명중 시 공격 게이지 1칸 회복\n재사용 8초"),
        new SilverAugmentCatalog.Definition("예비 탄창", "공격 게이지 최대 보유량 +1칸\n회복 속도 동일"),
        new SilverAugmentCatalog.Definition("방패 파쇄자", "보호막에 주는 피해 40% 증가\n파괴 시 게이지 0.5칸 회복 · 재사용 8초"),
        new SilverAugmentCatalog.Definition("과잉 회복", "초과 회복의 50%를 보호막으로 전환\n최대 체력 10% 상한 · 4초 지속"),
        new SilverAugmentCatalog.Definition("방패 반격", "보호막 파괴 후 4초 안의 다음 일반 공격에\n최대 체력 5% 추가 피해 · 재사용 10초"),
        new SilverAugmentCatalog.Definition("사냥의 기세", "처치 후 5초간 이동속도 +10%\n게이지 회복 속도 +30%"),
        new SilverAugmentCatalog.Definition("끈질긴 추격", "같은 대상에게 일반 공격 3회 명중 시\n1초간 20% 둔화 · 대상별 재사용 6초"),
        new SilverAugmentCatalog.Definition("마무리 일격", "체력 30% 이하인 플레이어에게\n주는 피해 20% 증가")
    };

    internal static int Count => Definitions.Length;


    // 골드 저장 번호의 유효 범위 조회
    internal static bool IsValid(int candidate)
    {
        // 실버 번호와 별도 범위로 검증
        return candidate >= FirstId && candidate < FirstId + Count;
    }


    // 스킬 시스템 미구현 증강을 실제 선택에서 제외
    internal static bool IsSelectable(int candidate)
    {
        // 연동 함수만 준비한 네 증강의 무효 선택 방지
        var id = (Id)candidate;
        return IsValid(candidate) && id != Id.SkillBarrier && id != Id.SkillAmplification &&
            id != Id.CrossAttack && id != Id.CombatCycle;
    }


    // 골드 카드의 이름과 수치 설명 조회
    internal static SilverAugmentCatalog.Definition Get(int candidate)
    {
        // 잘못된 번호를 빈 카드로 감추지 않고 호출 오류 보고
        if (!IsValid(candidate))
        {
            throw new System.ArgumentOutOfRangeException(nameof(candidate));
        }

        return Definitions[candidate - FirstId];
    }
}
