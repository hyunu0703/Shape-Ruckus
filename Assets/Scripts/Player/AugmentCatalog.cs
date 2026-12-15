using UnityEngine;

/// <summary>
/// 도형별 증강의 식별자와 등장 규칙 및 카드 정보와 공통 수치 보관
/// </summary>
internal static class AugmentCatalog
{
    // 선택 저장과 전투 규칙에서 공유하는 증강 식별자
    internal enum Id
    {
        None,

        // 원 전용
        SpinPower,
        SturdyRim,
        Rolling,
        DashReady,
        RapidSpin,
        CloseStrike,
        Chase,
        BushCharge,
        EmergencyRecovery,
        BoxHunter,
        OpeningCombo,
        CorneredCounter,
        Hunter,
        FlexibleBody,
        WeakPrey,
        Bleeding,
        HuntFeast,
        MovingCharge,
        Vampirism,
        PerfectCombo,
        RestlessWheel,
        FourthBullet,
        UndyingSpin,
        BloodRush,

        // 삼각형 전용
        SharpTip,
        SolidSide,
        LightBody,
        QuickHands,
        HitAndRun,
        OpeningShot,
        SteadyStance,
        SwiftBullet,
        BushAmbush,
        Regroup,
        KeepDistance,
        SniperInstinct,
        HitReload,
        SlowBullet,
        FinishingShot,
        HuntInstinct,
        CrisisEscape,
        LongBreath,
        OneShot,
        LastRound,
        LongRange,
        WeakPointAim,
        PiercingBullet,
        ShockBullet,

        // 사각형 전용
        HeavyFist,
        ThickWall,
        PushForward,
        ThornWall,
        RageAdvance,
        HeavyBlow,
        Firmness,
        QuickRebuild,
        GiantBullet,
        Riposte,
        FastReload,
        Absorption,
        BodyWeight,
        CyclicBarrier,
        BreakEncirclement,
        WeakeningBlow,
        CombatDefense,
        Predation,
        Payback,
        IronFortress,
        LastWall,
        Shockwave,
        Gigantism,
        Indomitable
    }

    // 플레이어 상태의 도형 번호와 같은 순서의 증강 소유 도형
    internal enum Shape
    {
        Circle = 1,
        Triangle,
        Square
    }

    // 선택 레벨에 대응하는 증강 단계
    internal enum Stage
    {
        None,
        Basic,
        Support,
        Enhance,
        Core
    }

    // 카드 이미지 선택 기준이며 에셋에 저장되어 기존 번호 변경 금지
    internal enum CardTheme
    {
        // 피해
        SteelBlade = 1,
        Flame = 2,
        Blast = 3,
        Scope = 4,

        // 보조
        Battery = 5,
        Wings = 6,
        Gear = 7,
        Shield = 8,
        Frost = 9,

        // 회복
        Sprout = 10,
        HeartJelly = 11
    }

    // 한 공격의 피해 증가와 추가 피해 및 방어와 이동 보너스의 합산 상한
    internal const float TriangleDamageLimit = 1f;
    internal const float DefaultDamageLimit = 0.60f;
    internal const float DamageReductionLimit = 0.30f;
    internal const float MoveSpeedLimit = 0.30f;

    // 여러 증강이 공유하는 체력 구간과 처치 보상 및 정지 판정
    internal const float LowHealth = 0.30f;
    internal const float HalfHealth = 0.50f;
    internal const float KillAmmo = 1f;
    internal const float StationaryDelay = 0.8f;
    internal const float StationaryTolerance = 0.01f;

    // 기본 단계의 상시 능력치
    internal const float BasicDamage = 0.10f;
    internal const float BasicHealth = 0.10f;
    internal const float SquareHealth = 0.15f;
    internal const float BasicSpeed = 0.05f;
    internal const float CircleSpeed = 0.10f;

    // 원 보조 단계
    internal const float DashReadySpeed = 0.10f;
    internal const float RapidSpinReload = 0.85f;
    internal const float CloseStrikeRange = 2f;
    internal const float CloseStrikeDamage = 0.15f;
    internal const float PursuitSpeed = 0.10f;
    internal const float PursuitDuration = 2f;
    internal const float BushChargeSpeed = 0.15f;
    internal const float BushChargeDuration = 2f;
    internal const float EmergencyHeal = 0.10f;
    internal const float EmergencyDuration = 4f;
    internal const float EmergencyCooldown = 25f;
    internal const float BoxDamage = 0.20f;
    internal const float OpeningComboDamage = 0.10f;

    // 원 강화 단계
    internal const float CorneredDamage = 0.20f;
    internal const float FlexibleReduction = 0.10f;
    internal const float WeakPreyRange = 5f;
    internal const float WeakPreySpeed = 0.15f;
    internal const float BleedFraction = 0.15f;
    internal const float BleedDuration = 2f;
    internal const float BleedInterval = 0.5f;
    internal const float HuntFeastHeal = 0.20f;
    internal const float MovingChargeReload = 0.85f;

    // 원 핵심 단계
    internal const float VampirismFraction = 0.20f;
    internal const int PerfectComboHits = 3;
    internal const float PerfectComboDamage = 0.30f;
    internal const float PerfectComboDuration = 3f;
    internal const float RestlessSpeed = 0.20f;
    internal const float RestlessDuration = 1f;
    internal const float FourthBulletScale = 0.60f;
    internal const float UndyingCooldown = 90f;
    internal const float BloodRushBonus = 0.20f;

    // 삼각형 보조 단계
    internal const float QuickReload = 0.90f;
    internal const float OpeningShotHealth = 0.90f;
    internal const float OpeningShotDamage = 0.15f;
    internal const float SteadyDamage = 0.15f;
    internal const float SwiftBulletSpeed = 0.20f;
    internal const float BushAmbushDamage = 0.15f;
    internal const float RegroupDelay = 5f;
    internal const float RegroupHealPerSecond = 0.02f;
    internal const float KeepDistanceRange = 3f;
    internal const float KeepDistanceSpeed = 0.10f;

    // 삼각형 강화 단계
    internal const float SniperDamage = 0.30f;
    internal const float HitReloadAmmo = 0.5f;
    internal const float SlowBulletFraction = 0.20f;
    internal const float SlowDuration = 1f;
    internal const float FinishingDamage = 0.25f;
    internal const float HuntSpeed = 0.10f;
    internal const float HuntDuration = 5f;
    internal const float EscapeSpeed = 0.20f;
    internal const float EscapeDuration = 3f;
    internal const float EscapeCooldown = 20f;
    internal const float LongBreathDelay = 3f;
    internal const float LongBreathDamage = 0.25f;

    // 삼각형 핵심 단계
    internal const float OneShotDamage = 0.60f;
    internal const float LastRoundDamage = 0.40f;
    internal const float LongRangeBonus = 1f;
    internal const float WeakPointDamage = 0.40f;
    internal const float WeakPointDuration = 3f;
    internal const float PiercingScale = 0.70f;
    internal const float StunDuration = 0.25f;
    internal const float StunCooldown = 3f;

    // 사각형 보조 단계
    internal const float ThornFraction = 0.10f;
    internal const float RageSpeed = 0.20f;
    internal const float RageDuration = 2f;
    internal const float HeavyBlowSlow = 0.15f;
    internal const float FirmReduction = 0.10f;
    internal const float RebuildMultiplier = 1.50f;
    internal const float GiantBulletScale = 1.20f;
    internal const float RiposteDamage = 0.15f;
    internal const float RiposteDuration = 3f;

    // 사각형 강화 단계
    internal const float AbsorptionFraction = 0.10f;
    internal const float BodyWeightFraction = 0.03f;
    internal const float BarrierInterval = 20f;
    internal const float BarrierFraction = 0.10f;
    internal const float BarrierDuration = 5f;
    internal const float EncirclementRange = 4f;
    internal const int EncirclementEnemies = 2;
    internal const float EncirclementReduction = 0.15f;
    internal const float WeakenFraction = 0.10f;
    internal const float WeakenDuration = 2f;
    internal const int CombatDefenseHits = 2;
    internal const float CombatDefenseReduction = 0.10f;
    internal const float CombatDefenseDuration = 2f;
    internal const float PredationHealth = 0.03f;
    internal const int PredationMaxStacks = 5;

    // 사각형 핵심 단계
    internal const float PaybackFraction = 0.40f;
    internal const float PaybackLimit = 0.10f;
    internal const float FortressReduction = 0.15f;
    internal const float LastWallFraction = 0.20f;
    internal const float LastWallDuration = 4f;
    internal const float LastWallCooldown = 30f;
    internal const int ShockwaveHits = 5;
    internal const float ShockwaveFraction = 0.05f;
    internal const float ShockwaveRadius = 2.5f;
    internal const float GigantismHealth = 0.20f;
    internal const float GigantismScale = 1.10f;
    internal const float IndomitableDuration = 0.50f;
    internal const float IndomitableSpeed = 0.15f;

    // 식별자 순서와 일치하는 등장 조건과 카드 원본이며 b 태그는 핵심 효과 강조
    private static readonly Definition[] Definitions =
    {
        new(Shape.Circle, Stage.Basic, CardTheme.SteelBlade, "회전력", "<b>공격력 10% 증가</b>"),
        new(Shape.Circle, Stage.Basic, CardTheme.Shield, "탄탄한 둘레", "<b>최대 체력 10% 증가</b>"),
        new(Shape.Circle, Stage.Basic, CardTheme.Wings, "구르기", "<b>이동속도 10% 증가</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.Wings, "질주 준비", "게이지가 3칸일 때\n<b>이동속도 10% 증가</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.Battery, "연속 회전", "게이지 회복 시간\n<b>15% 감소</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.SteelBlade, "밀착 공격", "거리 2 이내의 적에게\n<b>피해 15% 증가</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.Wings, "추격", "명중 후 2초간\n<b>이동속도 10% 증가</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.Wings, "수풀 돌격", "수풀에서 나온 뒤 2초간\n<b>이동속도 15% 증가</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.Sprout, "응급 회복", "체력이 30% 이하가 되면\n<b>4초간 최대 체력 10% 회복</b>\n재사용 25초"),
        new(Shape.Circle, Stage.Support, CardTheme.Blast, "상자 사냥꾼", "경험치 상자에 주는\n<b>피해 20% 증가</b>"),
        new(Shape.Circle, Stage.Support, CardTheme.Blast, "선제 연타", "게이지 3칸일 때 시작한\n<b>공격 피해 10% 증가</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.Flame, "궁지의 반격", "체력이 50% 이하일 때\n<b>피해 20% 증가</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.Battery, "사냥꾼", "플레이어 처치 시\n<b>게이지 1칸 회복</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.Shield, "유연한 몸", "이동 중\n<b>받는 피해 10% 감소</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.Wings, "약자 추격", "거리 5 이내에\n체력 50% 이하인 적이 있으면\n<b>이동속도 15% 증가</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.SteelBlade, "출혈", "명중 후 2초 동안\n<b>준 피해의 15% 추가 피해</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.HeartJelly, "사냥의 만찬", "플레이어 처치 시\n<b>최대 체력 20% 회복</b>"),
        new(Shape.Circle, Stage.Enhance, CardTheme.Battery, "가속 충전", "이동 중 게이지 회복 시간\n<b>15% 감소</b>"),
        new(Shape.Circle, Stage.Core, CardTheme.HeartJelly, "흡혈", "입힌 피해의 20%만큼\n<b>체력 회복</b>"),
        new(Shape.Circle, Stage.Core, CardTheme.Blast, "완벽한 연타", "3발 모두 맞히면\n3초 안의 다음 공격\n<b>피해 30% 증가</b>"),
        new(Shape.Circle, Stage.Core, CardTheme.Wings, "멈추지 않는 바퀴", "공격 후 1초간\n<b>이동속도 20% 증가</b>"),
        new(Shape.Circle, Stage.Core, CardTheme.Blast, "네 번째 탄환", "공격할 때 피해 60%짜리\n<b>탄환 1발 추가</b>"),
        new(Shape.Circle, Stage.Core, CardTheme.Sprout, "불사 회전", "죽을 피해를 받아도\n<b>체력 1로 생존</b>\n재사용 90초"),
        new(Shape.Circle, Stage.Core, CardTheme.Flame, "피의 질주", "체력이 낮을수록\n<b>피해와 이동속도 증가</b>\n각각 최대 20%"),

        new(Shape.Triangle, Stage.Basic, CardTheme.SteelBlade, "날카로운 끝", "<b>공격력 10% 증가</b>"),
        new(Shape.Triangle, Stage.Basic, CardTheme.Shield, "단단한 변", "<b>최대 체력 10% 증가</b>"),
        new(Shape.Triangle, Stage.Basic, CardTheme.Wings, "가벼운 몸", "<b>이동속도 5% 증가</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Battery, "빠른 손", "게이지 회복 시간\n<b>10% 감소</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Wings, "치고 빠지기", "명중 후 2초간\n<b>이동속도 10% 증가</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Blast, "선제 사격", "체력 90% 이상인 적에게\n<b>피해 15% 증가</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Scope, "안정 자세", "0.8초간 정지하면\n<b>피해 15% 증가</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Gear, "날렵한 탄환", "투사체 속도\n<b>20% 증가</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Scope, "수풀 매복", "수풀 안에서 쏜\n<b>공격 피해 15% 증가</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Sprout, "재정비", "5초간 전투가 없으면\n<b>초당 최대 체력 2% 회복</b>"),
        new(Shape.Triangle, Stage.Support, CardTheme.Wings, "거리 유지", "거리 3 이내에 적이 있으면\n<b>이동속도 10% 증가</b>"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.Scope, "저격 본능", "멀리서 맞힐수록 피해 증가\n<b>최대 30%</b>"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.Battery, "적중 장전", "명중 시\n<b>게이지 0.5칸 회복</b>"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.Frost, "둔화 탄환", "명중 시 1초간\n<b>적 이동속도 20% 감소</b>"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.SteelBlade, "마무리 사격", "체력 30% 이하인 적에게\n<b>피해 25% 증가</b>"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.Battery, "사냥 본능", "플레이어 처치 시\n<b>게이지 1칸 회복</b>\n5초간 이동속도 10% 증가"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.Wings, "위기 탈출", "체력이 30% 이하가 되면\n<b>3초간 이동속도 20% 증가</b>\n재사용 20초"),
        new(Shape.Triangle, Stage.Enhance, CardTheme.Scope, "긴 호흡", "3초간 공격하지 않으면\n<b>다음 공격 피해 25% 증가</b>"),
        new(Shape.Triangle, Stage.Core, CardTheme.Blast, "일격필살", "최대 게이지가 1칸으로 감소\n<b>피해 60% 증가</b>"),
        new(Shape.Triangle, Stage.Core, CardTheme.Blast, "마지막 한 발", "마지막 게이지로 쏜\n<b>공격 피해 40% 증가</b>"),
        new(Shape.Triangle, Stage.Core, CardTheme.Gear, "초장거리", "공격 사거리\n<b>1 증가</b>"),
        new(Shape.Triangle, Stage.Core, CardTheme.Scope, "약점 조준", "같은 적을 3초 안에\n연속으로 맞히면 두 번째 공격\n<b>피해 40% 증가</b>"),
        new(Shape.Triangle, Stage.Core, CardTheme.SteelBlade, "꿰뚫는 탄환", "<b>탄환이 적을 관통</b>\n두 번째 적부터 피해 70%"),
        new(Shape.Triangle, Stage.Core, CardTheme.Frost, "충격탄", "명중 시\n<b>0.25초 기절</b>\n같은 적에게 3초마다 1번"),

        new(Shape.Square, Stage.Basic, CardTheme.SteelBlade, "묵직한 주먹", "<b>공격력 10% 증가</b>"),
        new(Shape.Square, Stage.Basic, CardTheme.Shield, "두꺼운 벽", "<b>최대 체력 15% 증가</b>"),
        new(Shape.Square, Stage.Basic, CardTheme.Wings, "밀고 나가기", "<b>이동속도 5% 증가</b>"),
        new(Shape.Square, Stage.Support, CardTheme.SteelBlade, "가시 벽", "받은 피해의 10%를\n<b>공격자에게 반사</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Wings, "분노의 전진", "피격 후 2초간\n<b>이동속도 20% 증가</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Frost, "무거운 타격", "명중 시 1초간\n<b>적 이동속도 15% 감소</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Shield, "굳건함", "0.8초간 정지하면\n<b>받는 피해 10% 감소</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Sprout, "빠른 재건", "기본 자동 회복량\n<b>50% 증가</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Gear, "거대한 탄환", "투사체 크기\n<b>20% 증가</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Flame, "응수", "피격 후 3초 안의\n<b>다음 공격 피해 15% 증가</b>"),
        new(Shape.Square, Stage.Support, CardTheme.Battery, "빠른 장전", "게이지 회복 시간\n<b>10% 감소</b>"),
        new(Shape.Square, Stage.Enhance, CardTheme.HeartJelly, "흡수", "입힌 피해의 10%만큼\n<b>체력 회복</b>"),
        new(Shape.Square, Stage.Enhance, CardTheme.Blast, "체중 싣기", "공격 1회당\n<b>최대 체력의 3% 추가 피해</b>"),
        new(Shape.Square, Stage.Enhance, CardTheme.Shield, "순환 방벽", "20초마다\n<b>최대 체력 10% 보호막</b>\n5초 유지"),
        new(Shape.Square, Stage.Enhance, CardTheme.Shield, "포위 돌파", "거리 4 이내에\n적이 2명 이상이면\n<b>받는 피해 15% 감소</b>"),
        new(Shape.Square, Stage.Enhance, CardTheme.Frost, "약화 타격", "명중 시 2초간\n<b>적 공격력 10% 감소</b>"),
        new(Shape.Square, Stage.Enhance, CardTheme.Shield, "전투 방어", "2발 모두 맞히면 2초간\n<b>받는 피해 10% 감소</b>"),
        new(Shape.Square, Stage.Enhance, CardTheme.HeartJelly, "포식", "플레이어 처치마다\n<b>최대 체력 3% 증가</b>\n최대 5번"),
        new(Shape.Square, Stage.Core, CardTheme.Flame, "되갚기", "받은 피해의 40%를 저장해\n<b>다음 공격에 추가</b>\n최대 체력의 10%까지"),
        new(Shape.Square, Stage.Core, CardTheme.Shield, "철옹성", "<b>받는 피해 15% 감소</b>"),
        new(Shape.Square, Stage.Core, CardTheme.Shield, "최후의 벽", "체력이 30% 이하가 되면\n<b>최대 체력 20% 보호막 4초</b>\n재사용 30초"),
        new(Shape.Square, Stage.Core, CardTheme.Blast, "충격파", "공격을 5번 맞을 때마다\n거리 2.5 이내의 적에게\n<b>최대 체력 5% 피해</b>"),
        new(Shape.Square, Stage.Core, CardTheme.Gear, "거인화", "<b>최대 체력 20% 증가</b>\n몸 크기 10% 증가"),
        new(Shape.Square, Stage.Core, CardTheme.Shield, "불굴", "둔화·기절 시간 절반\n체력 50% 이하일 때\n<b>이동속도 15% 증가</b>")
    };

    internal static int Count => Definitions.Length;

    /// <summary>
    /// 증강 한 개의 등장 조건과 선택 카드 표시 정보
    /// </summary>
    internal readonly struct Definition
    {
        // 등장 가능한 도형과 단계 및 카드 컨셉과 표시 문구
        internal readonly Shape Shape;
        internal readonly Stage Stage;
        internal readonly CardTheme Theme;
        internal readonly string Name;
        internal readonly string Description;


        // 고정 등장 조건과 표시 문구 보관
        internal Definition(Shape shape, Stage stage, CardTheme theme, string name, string description)
        {
            // 추첨 규칙과 선택 UI가 공유하는 원본 전달
            Shape = shape;
            Stage = stage;
            Theme = theme;
            Name = name;
            Description = description;
        }
    }


    // 선택 레벨의 증강 단계 조회
    private static Stage GetStage(int level)
    {
        // 정해진 여섯 선택 레벨 외의 요청은 후보 없음으로 처리
        return level switch
        {
            3 => Stage.Basic,
            6 or 9 => Stage.Support,
            12 or 15 => Stage.Enhance,
            18 => Stage.Core,
            _ => Stage.None
        };
    }


    // 최초 추첨과 리롤 및 선택 확정에 공통 적용할 도형과 레벨 조건 확인
    internal static bool IsAvailable(int candidate, int shapeNumber, int level)
    {
        // 잘못된 번호와 다른 도형 및 다른 단계의 증강 제외
        if (candidate <= (int)Id.None || candidate > Count)
        {
            return false;
        }

        Definition definition = Definitions[candidate - 1];
        return (int)definition.Shape == shapeNumber && definition.Stage == GetStage(level);
    }


    // 검증된 후보의 표시 정보 조회
    internal static Definition Get(int candidate)
    {
        // 잘못된 후보를 빈 카드로 감추지 않고 호출 오류 보고
        if (candidate <= (int)Id.None || candidate > Count)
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
