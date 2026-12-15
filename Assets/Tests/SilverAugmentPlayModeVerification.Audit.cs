#if UNITY_EDITOR
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 증강 조합의 경계 수치와 중복 승인 및 전체 후보 제외 회귀 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 기존 세 등급 검증에 추가할 정밀 검증 실행 상태
    private const string AuditKey = "SilverAugmentVerification.Audit";


    // 정밀 검증과 세 등급 회귀의 배치 실행 진입점
    public static void RunAudit()
    {
        // 실제 프리팹과 Fusion 틱을 사용하는 기존 실행 환경 재사용
        SessionState.SetBool(AuditKey, true);
        RunDiamond();
    }


    // 복합 방어와 승인 중복 및 활성 후보 전체 검증
    private static async Task VerifyAugmentAudit()
    {
        // 기존 단일 효과 검증에서 놓치기 쉬운 조합 경계부터 실행
        await VerifySmallShieldDamage();
        await VerifyApprovalAndGiantRewards();
        await VerifyAllOwnedCandidates();
    }


    // 방어율 세 개가 겹친 보호막에 작은 피해가 체력으로 새지 않는지 검증
    private static async Task VerifySmallShieldDamage()
    {
        PlayerRoomState defender = SpawnPlayer();
        ChooseDiamond(defender, DiamondAugmentCatalog.Id.BarrierGuard);
        ChooseDiamond(defender, DiamondAugmentCatalog.Id.DuelDeclaration);
        ChooseDiamond(defender, DiamondAugmentCatalog.Id.BreakEncirclement);
        var health = defender.GetComponent<WaitRoomPlayerHealth>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        var nearby = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        PositionPair(defender, attacker, 1f);
        nearby.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 2f);
        await Wait(0.15f);

        for (int hit = 0; hit < 3; hit++)
        {
            DiamondHit(attacker, defender, 1);
        }

        Check(defender.IsSurrounded && defender.IsDuelAgainst(attacker.Id), "정밀 검증의 실제 포위와 결투 조건 성립");
        health.GrantShield(10000, 10f);
        int originalHealth = health.CurrentHealth;
        var leakedDamage = new List<int>();

        // 매번 독립된 실제 피해 승인으로 반올림 경계 전체 확인
        for (int damage = 1; damage <= 49; damage++)
        {
            int before = health.CurrentHealth;
            Damage(health, attacker, damage);

            if (health.CurrentHealth != before)
            {
                leakedDamage.Add(damage);
            }
        }

        Check(leakedDamage.Count == 0 && health.CurrentHealth == originalHealth,
            "보호막 유지 중 체력 피해 없음: 누출 입력=" + string.Join(",", leakedDamage));
        ClearPlayers();
    }


    // 동일 탄환 재승인과 다탄 및 추가 피해 처치의 보상 횟수 검증
    private static async Task VerifyApprovalAndGiantRewards()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.HitCharge);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.CombatAdaptation);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        SetProperty(shooting, "AmmoCount", 0);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        int attack = ++shotId;
        source.DiamondAugments.BeginNormalAttack(attack, 1, 3, false, runner.SimulationTime);
        int targetBefore = target.CurrentHealth;
        int before = health.CurrentHealth;
        int window = target.DamageWindow;
        target.ApplyDamage(shooting.Id, attack, window, 100, runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        target.ApplyDamage(shooting.Id, attack, window, 100, runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        Check(target.CurrentHealth == targetBefore - 100 && health.CurrentHealth == before + 30 &&
            source.AdaptationStacks == 1 && shooting.AmmoCount == 0 && shooting.ReloadProgress >= 0.49f && shooting.ReloadProgress < 0.51f,
            "같은 탄환 재승인에서 피해·흡혈·영구 성장·게이지 보상 중복 차단");

        // 다른 탄환의 실제 피해와 흡혈은 적용하되 같은 공격의 명중 보상은 유지
        target.ApplyDamage(shooting.Id, ++shotId, window, 100, runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        Check(target.CurrentHealth == targetBefore - 200 && health.CurrentHealth == before + 60 &&
            source.AdaptationStacks == 1 && shooting.AmmoCount == 0 && shooting.ReloadProgress < 0.51f,
            "같은 공격의 다른 탄환은 실제 피해만 추가하고 공격 단위 보상은 한 번 유지");
        SetProperty(target, "DamageWindow", window + 1);
        targetBefore = target.CurrentHealth;
        target.ApplyDamage(shooting.Id, ++shotId, window, 100, runner.LocalPlayer, Vector2.zero, Vector2.right, ++shotId);
        Check(target.CurrentHealth == targetBefore && source.AdaptationStacks == 1 && health.CurrentHealth == before + 60,
            "이전 생명 구간의 지연 피해에서 체력과 증강 보상 차단");
        ClearPlayers();

        source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.GiantStrike);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
        ChooseGold(source, GoldAugmentCatalog.Id.FeastGrowth);
        ChooseGold(source, GoldAugmentCatalog.Id.HuntingMomentum);
        Choose(source, SilverAugmentCatalog.Id.HuntingReward);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        DiamondHit(target, source, 100);
        DiamondHit(target, source, 100);
        int extra = Mathf.RoundToInt(health.MaxHealth * 0.08f);
        SetProperty(target, "CurrentHealth", 100 + extra - 1);
        int maxBefore = health.MaxHealth;
        before = health.CurrentHealth;
        DiamondHit(target, source, 100);
        int newMax = Mathf.RoundToInt(source.GetBaseMaxHealth() * 1.05f);
        int expectedHealth = before + 30 + newMax - maxBefore + Mathf.FloorToInt((extra - 1) * 0.3f) + Mathf.RoundToInt(newMax * 0.1f);
        Check(target.IsDead && source.FeastStacks == 1 && health.MaxHealth == newMax && health.CurrentHealth == expectedHealth,
            "거인의 일격 추가 피해 처치에서 포식 성장·실버 처치 회복·흡혈 각 한 번 계산");
        Check(Mathf.Approximately(source.GoldAugments.GetMovementBonus(runner.SimulationTime), 0.1f),
            "추가 피해 처치에도 사냥의 기세 적용");
        ClearPlayers();
        await Wait(0.05f);
    }


    // 활성 증강 각각을 실제 선택한 뒤 모든 후보와 리롤에서 제외 검증
    private static async Task VerifyAllOwnedCandidates()
    {
        int checkedAugments = 0;
        int checkedCards = 0;

        // 직업이 유효한 원거리 캐릭터로 활성 61개를 개별 획득
        for (int index = 0; index < SilverAugmentCatalog.Count + GoldAugmentCatalog.Count + DiamondAugmentCatalog.Count; index++)
        {
            int candidate = index < SilverAugmentCatalog.Count ? index + 1 :
                index < SilverAugmentCatalog.Count + GoldAugmentCatalog.Count
                    ? GoldAugmentCatalog.FirstId + index - SilverAugmentCatalog.Count
                    : DiamondAugmentCatalog.FirstId + index - SilverAugmentCatalog.Count - GoldAugmentCatalog.Count;
            PlayerRoomState player = SpawnPlayer();

            if (!player.IsSelectableAugment(candidate))
            {
                ClearPlayers();
                continue;
            }

            SetProperty(player, "ConfirmedLevelIndex", 2);
            SetDead(player, true);
            player.GetAugmentOption(3, 1);
            ((int[])GetField(player, "rerollOptions"))[0] = candidate;
            SetField(player, "lastAugmentSelectionFrame", -1);
            Check(player.TrySelectAugment(3, 1) && player.HasAugment(candidate), "정밀 검증 실제 증강 획득: " + candidate);
            SetField(player, "lastAugmentSelectionFrame", -1);
            SetProperty(player, "ConfirmedLevelIndex", 5);
            bool valid = true;

            for (int sample = 0; sample < 80; sample++)
            {
                SetField(player, "rerollLevel", -1);
                int first = player.GetAugmentOption(6, 1);
                int second = player.GetAugmentOption(6, 2);
                int third = player.GetAugmentOption(6, 3);
                valid &= first != candidate && second != candidate && third != candidate && first != second && first != third && second != third;

                for (int option = 1; option <= 3; option++)
                {
                    int previous = player.GetAugmentOption(6, option);
                    bool rerolled = player.TryRerollAugment(6, option, out int replacement);
                    valid &= rerolled && replacement != previous && replacement != candidate && player.IsSelectableAugment(replacement);
                    valid &= !player.TryRerollAugment(6, option, out int unusedCandidate);
                    checkedCards++;
                }

                first = player.GetAugmentOption(6, 1);
                second = player.GetAugmentOption(6, 2);
                third = player.GetAugmentOption(6, 3);
                valid &= first != second && first != third && second != third;
            }

            ((int[])GetField(player, "rerollOptions"))[0] = candidate;
            valid &= !player.TrySelectAugment(6, 1);
            Check(valid, "보유 증강의 초기 후보·리롤·중복 확정 차단: " + candidate);
            checkedAugments++;
            ClearPlayers();

            if (checkedAugments % 8 == 0)
            {
                await Wait(0.05f);
            }
        }

        Check(checkedAugments == 61, "활성 증강 61개 전체의 보유 제외 확인, 리롤 카드 " + checkedCards + "개 검사");
    }
}
#endif
