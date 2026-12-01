/// <summary>
/// 다이아 증강의 고정 식별자와 기획 수치 및 카드 정보 보관
/// </summary>
internal static class DiamondAugmentCatalog
{
    // 기존 실버 및 골드 저장 번호와 겹치지 않는 식별자
    internal const int FirstId = 201;
    internal enum Id
    {
        None,
        HitCharge = FirstId,
        Vampirism,
        CombatAdaptation,
        ShockBullet,
        SprintInstinct,
        BarrierGuard,
        TwinProjectiles,
        LinkedStrike,
        SingleRound,
        GiantStrike,
        ShieldCapacitor,
        OverchargedMagazine,
        FinalRound,
        CombatCycle,
        DuelDeclaration,
        BloodPact,
        SecondWind,
        HuntingChain,
        BreakEncirclement
    }

    // 명중 회복과 영구 공격 성장 및 기절 기준
    internal const float HitAmmo = 0.5f;
    internal const float VampirismFraction = 0.30f;
    internal const float AreaHealingScale = 0.50f;
    internal const float AdaptationPerStack = 0.01f;
    internal const int AdaptationMaxStacks = 30;
    internal const float StunDuration = 0.25f;
    internal const float StunCooldown = 3f;

    // 이동과 보호막 방어 및 투사체 강화 기준
    internal const float SprintBonus = 0.20f;
    internal const float NonCombatSprintBonus = 0.20f;
    internal const float BarrierReduction = 0.30f;
    internal const float AdditionalProjectileScale = 0.60f;
    internal const float LinkedDamageBonus = 1f;
    internal const float LinkedDuration = 4f;
    internal const float SingleDamageBonus = 1f;

    // 공격 단위 체력 피해와 흡수 피해 저장 기준
    internal const int GiantHitCount = 3;
    internal const float GiantHealthFraction = 0.08f;
    internal const float CapacitorFraction = 0.40f;
    internal const float CapacitorCap = 0.10f;
    internal const float CapacitorCooldown = 6f;
    internal const float OverchargeDelay = 2f;
    internal const float OverchargeDamageBonus = 0.40f;
    internal const float FinalAmmoDelay = 1f;
    internal const float FinalAmmoCooldown = 6f;

    // 결투와 치명타 생존 및 포위 조건
    internal const int DuelHits = 3;
    internal const float DuelDuration = 5f;
    internal const float DuelDamageBonus = 0.25f;
    internal const float DuelReduction = 0.15f;
    internal const float RevivalShield = 0.30f;
    internal const float RevivalShieldDuration = 3f;
    internal const float RevivalCooldown = 90f;
    internal const float EncirclementRadius = 4f;
    internal const int EncirclementEnemies = 2;
    internal const float EncirclementHold = 1f;
    internal const float EncirclementReloadBonus = 0.40f;
    internal const float EncirclementReduction = 0.15f;

    // 후보에서 제외한 스킬 관련 효과의 연동 수치
    internal const int CycleHits = 3;
    internal const float CycleReduction = 0.30f;
    internal const float CycleCooldown = 6f;
    internal const float PactDamageBonus = 0.35f;
    internal const float PactHealthCost = 0.04f;
    internal const float ChainReduction = 0.50f;
    internal const float ChainCooldown = 8f;

    // 기획서 순서의 카드 이름과 효과 설명
    private static readonly SilverAugmentCatalog.Definition[] Definitions =
    {
        new SilverAugmentCatalog.Definition("적중 충전", "플레이어에게 일반 공격 명중 시\n게이지 0.5칸 회복 · 공격당 한 번"),
        new SilverAugmentCatalog.Definition("흡혈", "실제로 입힌 피해의 30% 회복\n광역 피해는 회복 효율 절반"),
        new SilverAugmentCatalog.Definition("전투 적응", "일반 공격 명중 시 기본 공격력 1% 영구 증가\n공격당 한 번 · 최대 30중첩"),
        new SilverAugmentCatalog.Definition("충격탄", "일반 공격에 0.25초 기절\n같은 대상에게 3초당 한 번"),
        new SilverAugmentCatalog.Definition("질주 본능", "이동속도 20% 증가\n플레이어와 5초간 피해 교환이 없으면 추가 20%"),
        new SilverAugmentCatalog.Definition("방벽 수호", "보호막 구간에서 받는 피해 30% 감소\n초과 체력 피해에는 미적용"),
        new SilverAugmentCatalog.Definition("쌍발 사격", "일반 공격 투사체 수 2배\n추가 투사체 피해 60% · 명중 효과 횟수 동일"),
        new SilverAugmentCatalog.Definition("연계 타격", "명중 후 4초 안의 다음 일반 공격 피해 +100%\n강화 공격으로 재발동 불가"),
        new SilverAugmentCatalog.Definition("단발 집중", "최대 공격 게이지 1칸\n일반 공격 피해 100% 증가"),
        new SilverAugmentCatalog.Definition("거인의 일격", "일반 공격 3회 명중마다\n자신의 최대 체력 8% 추가 피해"),
        new SilverAugmentCatalog.Definition("방패 축전기", "보호막 흡수 피해 40% 저장, 최대 체력 10% 상한\n다음 일반 공격으로 방출 · 재사용 6초"),
        new SilverAugmentCatalog.Definition("과충전 탄창", "게이지 완충 상태 2초 유지 시\n다음 공격 게이지 미소모 · 피해 40% 증가"),
        new SilverAugmentCatalog.Definition("최후의 탄환", "마지막 게이지를 소비한 공격 명중 시\n1초 뒤 1칸 회복 · 재사용 6초"),
        new SilverAugmentCatalog.Definition("전투의 순환", "일반 공격 3회 명중 시\n스킬 남은 재사용 시간 30% 감소 · 재사용 6초"),
        new SilverAugmentCatalog.Definition("결투 선언", "같은 대상 3회 명중 시 5초간\n해당 대상에게 피해 +25%, 받는 피해 -15%"),
        new SilverAugmentCatalog.Definition("피의 계약", "일반 공격과 스킬 피해 +35%\n사용마다 현재 체력 4% 소모 · 소모로 사망 불가"),
        new SilverAugmentCatalog.Definition("재기의 심장", "치명적 피해를 체력 1로 생존\n최대 체력 30% 보호막 3초 · 재사용 90초"),
        new SilverAugmentCatalog.Definition("사냥의 연쇄", "처치 시 공격 게이지 전부 회복\n스킬 남은 시간 50% 감소 · 재사용 8초"),
        new SilverAugmentCatalog.Definition("포위 돌파", "반경 4에 적 2명 이상이면\n게이지 회복 속도 +40%, 받는 피해 -15%\n조건 해제 후 1초 유지")
    };

    internal static int Count => Definitions.Length;


    // 다이아 저장 번호의 유효 범위 조회
    internal static bool IsValid(int candidate)
    {
        // 기존 두 등급과 독립된 번호 범위 확인
        return candidate >= FirstId && candidate < FirstId + Count;
    }


    // 스킬이 포함된 세 증강을 실제 선택에서 제외
    internal static bool IsSelectable(int candidate)
    {
        // 연동 준비만 한 효과의 불완전한 카드 제시 차단
        var id = (Id)candidate;
        return IsValid(candidate) && id != Id.CombatCycle && id != Id.BloodPact && id != Id.HuntingChain;
    }


    // 다이아 카드의 이름과 효과 조회
    internal static SilverAugmentCatalog.Definition Get(int candidate)
    {
        // 잘못된 번호의 표시 오류를 호출 경계에서 보고
        if (!IsValid(candidate))
        {
            throw new System.ArgumentOutOfRangeException(nameof(candidate));
        }

        return Definitions[candidate - FirstId];
    }
}
