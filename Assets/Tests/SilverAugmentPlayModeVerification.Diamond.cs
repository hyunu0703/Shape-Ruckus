#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using Fusion;
using TMPro;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 다이아 증강과 기존 두 등급의 조합에 대한 플레이 모드 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 기존 두 등급의 회귀를 포함한 다이아 검증 진입점
    public static void RunDiamond()
    {
        // 동일한 실제 프리팹과 오프라인 Fusion 환경 재사용
        SessionState.SetBool(DiamondKey, true);
        RunGold();
    }


    // 세 등급 후보와 상호 배제 및 스킬 제외 검증
    private static async System.Threading.Tasks.Task VerifyDiamondSelection()
    {
        PlayerRoomState player = SpawnPlayer();
        Choose(player, SilverAugmentCatalog.Id.SturdyFoundation);
        ChooseGold(player, GoldAugmentCatalog.Id.ReserveMagazine);
        Check(!player.IsSelectableAugment((int)DiamondAugmentCatalog.Id.SingleRound), "예비 탄창 보유 시 단발 집중 제외");
        ClearPlayers();
        player = SpawnPlayer();
        ChooseDiamond(player, DiamondAugmentCatalog.Id.SingleRound);
        Check(!player.IsSelectableAugment((int)GoldAugmentCatalog.Id.ReserveMagazine), "단발 집중 보유 시 예비 탄창 제외");
        SetProperty(player, "ConfirmedLevelIndex", 5);
        bool allValid = true;
        bool sawDiamond = false;

        // 실제 후보 생성에서 기보유와 스킬 미구현 및 충돌 조건 확인
        for (int iteration = 0; iteration < 40; iteration++)
        {
            SetField(player, "rerollLevel", -1);

            for (int option = 1; option <= 3; option++)
            {
                int candidate = player.GetAugmentOption(6, option);
                allValid &= !player.HasAugment(candidate) && player.IsSelectableAugment(candidate);
                sawDiamond |= DiamondAugmentCatalog.IsValid(candidate);
            }
        }

        Check(allValid && sawDiamond, "세 등급 통합 후보에 미보유 다이아 등장");

        foreach (DiamondAugmentCatalog.Id id in new[] { DiamondAugmentCatalog.Id.CombatCycle,
            DiamondAugmentCatalog.Id.BloodPact, DiamondAugmentCatalog.Id.HuntingChain })
        {
            ((int[])GetField(player, "rerollOptions"))[0] = (int)id;
            SetField(player, "lastAugmentSelectionFrame", -1);
            Check(!player.IsSelectableAugment((int)id) && !player.TrySelectAugment(6, 1), "스킬 관련 다이아 후보와 선택 제외: " + id);
        }

        ((int[])GetField(player, "rerollOptions"))[0] = (int)DiamondAugmentCatalog.Id.SingleRound;
        Check(!player.TrySelectAugment(6, 1), "기보유 다이아의 강제 중복 선택 거절");
        ((int[])GetField(player, "rerollOptions"))[0] = (int)DiamondAugmentCatalog.Id.SprintInstinct;
        var canvas = new GameObject("Diamond Verification Canvas", typeof(Canvas));
        canvas.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var font = (TMP_FontAsset)GetField(player.GetComponent<WaitRoomPlayerHud>(), "nicknameFont");
        var view = new AugmentSelectionView(canvas.transform, session, font);
        view.Bind(player);
        await Wait(0.35f);
        bool labelFound = false;

        foreach (TextMeshProUGUI label in canvas.GetComponentsInChildren<TextMeshProUGUI>())
        {
            labelFound |= label.text.Contains("다이아") && label.text.Contains("질주 본능");
        }

        Check(labelFound, "다이아 카드 등급과 실제 효과 표시");
        FindButton(canvas, "증강 1").onClick.Invoke();
        await Wait(0.3f);
        Check(player.HasDiamondAugment(DiamondAugmentCatalog.Id.SprintInstinct), "실제 UI에서 다이아 선택 반영");
        view.Bind(null);
        UnityEngine.Object.Destroy(canvas);
        ClearPlayers();
        player = SpawnPlayer(true, 1);
        Check(!player.IsSelectableAugment((int)DiamondAugmentCatalog.Id.TwinProjectiles), "즉발 직업의 무효 쌍발 사격 후보 제외");
        ClearPlayers();
    }


    // 실제 투사체와 명중 승인으로 중복 발동 및 고정 피해 분배 검증
    private static async System.Threading.Tasks.Task VerifyDiamondProjectiles()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.TwinProjectiles);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.HitCharge);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.CombatAdaptation);
        ChooseGold(source, GoldAugmentCatalog.Id.HealthPower);
        Choose(source, SilverAugmentCatalog.Id.OpeningRound);
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        PositionPair(source, target);
        await Wait(0.15f);
        int baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);
        int flat = Mathf.RoundToInt(source.GetComponent<WaitRoomPlayerHealth>().MaxHealth * 0.05f);
        int before = target.CurrentHealth;
        await FireAndDrive(shooting);
        int expected = Mathf.RoundToInt(baseDamage * 1.1f) + Mathf.RoundToInt(baseDamage * 1.1f * 0.6f) + flat;
        Check(before - target.CurrentHealth == expected, $"쌍발 100%+60% 피해와 체력 추가 피해 총량 보존 actual={before - target.CurrentHealth}, expected={expected}");
        Check(source.AdaptationStacks == 1 && shooting.AmmoCount == 2 && shooting.ReloadProgress >= 0.5f,
            "쌍발 명중에서 전투 적응과 적중 충전 각 한 번 발동");
        Check(source.GetAttackDamage(source.SelectedStartingAugment.Damage) == Mathf.RoundToInt(baseDamage * 1.01f),
            "전투 적응의 기본 공격력 기준 성장");
        ClearPlayers();

        source = SpawnPlayer(true, 2);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.TwinProjectiles);
        ChooseGold(source, GoldAugmentCatalog.Id.HealthPower);
        Choose(source, SilverAugmentCatalog.Id.OpeningRound);
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        PositionPair(source, target, 1.5f);
        await Wait(0.15f);
        baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);
        flat = Mathf.RoundToInt(source.GetComponent<WaitRoomPlayerHealth>().MaxHealth * 0.05f);
        before = target.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        expected = (Mathf.RoundToInt(baseDamage * 1.1f) + Mathf.RoundToInt(baseDamage * 1.1f * 0.6f)) * 3 + flat;
        Check(before - target.CurrentHealth == expected, "산탄 3쌍의 기존 각도 유지와 고정 피해 총량 보존");
        ClearPlayers();
    }


    // 단발과 마지막 탄 및 연계 공격과 미소모 공격 조합 검증
    private static async System.Threading.Tasks.Task VerifyDiamondAmmoAndLinks()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.SingleRound);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.LinkedStrike);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.FinalRound);
        Choose(source, SilverAugmentCatalog.Id.LastRound);
        Choose(source, SilverAugmentCatalog.Id.OpeningRound);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        PositionPair(source, target);
        await Wait(0.15f);
        int baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);
        int before = target.CurrentHealth;
        await FireAndDrive(shooting);
        Check(shooting.AmmoCapacity == 1 && before - target.CurrentHealth == Mathf.RoundToInt(baseDamage * 2.25f),
            "단발 집중과 실버 첫 탄 및 마지막 탄 합산");
        await DriveShooting(shooting, 0.8f);
        Check(shooting.AmmoCount == 1, "최후의 탄환 명중 1초 뒤 회복");
        before = target.CurrentHealth;
        await FireAndDrive(shooting);
        Check(before - target.CurrentHealth == Mathf.RoundToInt(baseDamage * 3.25f), "연계 타격의 다음 실제 공격 100% 추가 강화");
        var modifiers = source.DiamondAugments.BeginNormalAttack(++shotId, 1, 1, false, runner.SimulationTime);
        Check(Mathf.Approximately(modifiers.DamageBonus, 1f), "강화 연계 공격으로 연계 타격 재충전 차단");
        ClearPlayers();

        source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.SingleRound);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.OverchargedMagazine);
        Choose(source, SilverAugmentCatalog.Id.LastRound);
        Choose(source, SilverAugmentCatalog.Id.OpeningRound);
        ChooseGold(source, GoldAugmentCatalog.Id.AttackPreparation);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        PositionPair(source, target);
        await Wait(3.2f);
        baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);
        before = target.CurrentHealth;
        await FireAndDrive(shooting);
        Check(shooting.AmmoCount == 1 && before - target.CurrentHealth == Mathf.RoundToInt(baseDamage * 2.85f),
            "과충전 미소모와 공격 준비 합산 및 소비하지 않은 마지막 탄 보너스 제외");
        ClearPlayers();
    }


    // 흡혈과 과잉 회복 및 보호막 저장 피해 검증
    private static async System.Threading.Tasks.Task VerifyDiamondHealingAndBank()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
        ChooseGold(source, GoldAugmentCatalog.Id.Overhealing);
        ChooseGold(source, GoldAugmentCatalog.Id.ShieldAmplification);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        DiamondHit(target, source, 100);
        Check(health.Shield == 22, "흡혈 30%와 과잉 회복 50% 및 보호막 증폭 조합");
        ClearPlayers();
        source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
        Choose(source, SilverAugmentCatalog.Id.ThornArmor);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        int before = health.CurrentHealth;
        Damage(health, target, 100);
        Check(health.CurrentHealth == before - 100, "반사 피해에서 흡혈 재발동 제외");
        before = health.CurrentHealth;
        DiamondHit(target, source, 100, true);
        Check(health.CurrentHealth == before + 15, "광역 피해 흡혈 효율 절반");
        ClearPlayers();

        source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.ShieldCapacitor);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.BarrierGuard);
        ChooseGold(source, GoldAugmentCatalog.Id.ShieldAmplification);
        Choose(source, SilverAugmentCatalog.Id.ShieldAfterglow);
        ChooseGold(source, GoldAugmentCatalog.Id.ShieldRetaliation);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        health.GrantShield(100, 10f);
        Damage(health, target, 100);
        Check(health.Shield == 80, "보호막 증폭과 방벽 수호의 보호막 구간 감소");
        PositionPair(source, target);
        await Wait(0.15f);
        before = target.CurrentHealth;
        int baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        Check(before - target.CurrentHealth == baseDamage + 28, "방패 축전기 실제 흡수량 40%의 다음 공격 방출");
        before = health.CurrentHealth;
        Damage(health, target, 200);
        Check(health.Shield == 0 && health.CurrentHealth == before - 85, "방벽 수호가 보호막 초과 체력 구간에 적용되지 않는 처리");
        Check(Mathf.Approximately(source.SilverAugments.GetMovementMultiplier(runner.SimulationTime), 1.08f) &&
            source.GoldAugments.BeginNormalAttack(runner.SimulationTime).FlatDamage > 0,
            "다이아 방어와 실버 파괴 이동 및 골드 반격 조합");
        ClearPlayers();
    }


    // 치명타 생존의 부활 이후 제한과 기절 재사용 및 공격 차단 검증
    private static async System.Threading.Tasks.Task VerifyDiamondSurvival()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.SecondWind);
        ChooseGold(source, GoldAugmentCatalog.Id.ShieldAmplification);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        var anchor = new GameObject("Diamond Respawn Anchor");
        SetField(attacker, "respawnPoint", anchor.transform);
        Damage(health, attacker, health.MaxHealth * 10);
        int expectedShield = Mathf.RoundToInt(Mathf.RoundToInt(health.MaxHealth * 0.3f) * 1.5f);
        Check(!health.IsDead && health.CurrentHealth == 1 && health.Shield == expectedShield, "재기의 심장 체력 1 생존 및 골드 증폭 보호막");
        Damage(health, attacker, health.MaxHealth * 10);
        Check(health.IsDead, "재기의 심장 쿨타임 중 후속 치명타 사망");
        await Wait(7.3f);
        Check(!health.IsDead, "기존 부활과 보호 종료 경로 유지");
        Damage(health, attacker, health.MaxHealth * 10);
        Check(health.IsDead, "부활 후에도 재기의 심장 90초 재사용 제한 유지");
        ClearPlayers();
        UnityEngine.Object.Destroy(anchor);

        source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.ShockBullet);
        ChooseGold(source, GoldAugmentCatalog.Id.RelentlessPursuit);
        Choose(source, SilverAugmentCatalog.Id.PursuingSteps);
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        DiamondHit(target, source, 10);
        var targetShooting = target.GetComponent<WaitRoomPlayerShooting>();
        int ammo = targetShooting.AmmoCount;
        Invoke(targetShooting, "TryStartBurst", Time.timeAsDouble, Vector2.left);
        Check(target.IsStunned && targetShooting.AmmoCount == ammo, "충격탄 기절과 실제 공격 시작 차단");
        await Wait(0.35f);
        DiamondHit(target, source, 10);
        Check(!target.IsStunned, "충격탄 0.25초 만료 및 3초 재사용 제한");
        DiamondHit(target, source, 10);
        Check(Mathf.Approximately(target.SlowMultiplier, 0.8f), "충격탄과 별개의 골드 추격 둔화 조합");
        await Wait(2.8f);
        DiamondHit(target, source, 10);
        Check(target.IsStunned, "충격탄 3초 이후 재발동");
        ClearPlayers();
    }


    // 결투 상대별 피해와 포위 유예 및 비전투 이동 검증
    private static async System.Threading.Tasks.Task VerifyDiamondDuelAndSurround()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.DuelDeclaration);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.BreakEncirclement);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.SprintInstinct);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var first = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        var second = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        first.SetMaxHealth(100000);
        second.SetMaxHealth(100000);
        PositionPair(source, first, 1f);
        second.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 2f);
        await Wait(0.15f);
        Check(source.IsSurrounded && Mathf.Approximately(source.DiamondAugments.GetReloadBonus(), 0.4f), "적 2명 포위 조건과 게이지 회복 증가");

        for (int hit = 0; hit < 3; hit++)
        {
            DiamondHit(first, source, 10);
        }

        Check(source.IsDuelAgainst(first.Id), "세 번째 승인 명중의 결투 대상 생성");
        int before = first.CurrentHealth;
        DiamondHit(first, source, 100);
        Check(before - first.CurrentHealth == 125, "결투 대상에게 실제 피해 25% 증가");
        before = health.CurrentHealth;
        Damage(health, first, 100);
        Check(before - health.CurrentHealth == 70, "결투 상대와 포위 피해 감소 합산");
        before = health.CurrentHealth;
        Damage(health, second, 100);
        Check(before - health.CurrentHealth == 85, "다른 상대에게 결투 방어 미적용");
        DiamondHit(second, source, 10);
        Check(!source.IsDuelAgainst(first.Id), "다른 플레이어 명중 시 결투 종료");
        first.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 10f);
        second.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 12f);
        await Wait(0.15f);
        Check(source.IsSurrounded, "포위 조건 해제 직후 유예 유지");
        await Wait(1.15f);
        Check(!source.IsSurrounded && Mathf.Approximately(source.DiamondAugments.GetMovementBonus(runner.SimulationTime), 0.2f),
            "포위 1초 후 해제와 전투 이동 증가");
        await Wait(4f);
        Check(Mathf.Approximately(source.DiamondAugments.GetMovementBonus(runner.SimulationTime), 0.4f), "질주 본능 비전투 5초 후 추가 이동 증가");
        ClearPlayers();
    }


    // 세 번째 승인 추가 피해와 영구 공격 상한 및 스킬 연동 검증
    private static async System.Threading.Tasks.Task VerifyDiamondGrowthAndSkills()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseDiamond(source, DiamondAugmentCatalog.Id.GiantStrike);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.CombatAdaptation);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
        Choose(source, SilverAugmentCatalog.Id.SturdyFoundation);
        ChooseGold(source, GoldAugmentCatalog.Id.FeastGrowth);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        int before = target.CurrentHealth;
        int healthBefore = health.CurrentHealth;
        int baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);

        for (int hit = 0; hit < 3; hit++)
        {
            DiamondHit(target, source, 100);
        }

        int giantDamage = Mathf.RoundToInt(health.MaxHealth * 0.08f);
        Check(before - target.CurrentHealth == 300 + giantDamage && source.AdaptationStacks == 3,
            "거인의 일격 세 번째 승인 추가 피해와 추가 피해의 명중 재발동 차단");
        Check(health.CurrentHealth - healthBefore == 90 + Mathf.FloorToInt(giantDamage * 0.3f), "거인의 일격 추가 피해의 실제 흡혈 조합");

        for (int hit = 0; hit < 35; hit++)
        {
            DiamondHit(target, source, 1);
        }

        Check(source.AdaptationStacks == 30 && source.GetAttackDamage(source.SelectedStartingAugment.Damage) == Mathf.RoundToInt(baseDamage * 1.3f),
            "전투 적응 30중첩 상한과 복리 없는 공격력 증가");
        ClearPlayers();

        source = SpawnPlayer();
        var selected = (NetworkArray<int>)GetProperty(source, "SelectedAugments");
        selected.Set(1, (int)DiamondAugmentCatalog.Id.CombatCycle);
        selected.Set(2, (int)DiamondAugmentCatalog.Id.BloodPact);
        selected.Set(3, (int)DiamondAugmentCatalog.Id.HuntingChain);
        selected.Set(4, (int)GoldAugmentCatalog.Id.SkillAmplification);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        var reductions = new List<float>();
        Action<float> recordReduction = reductions.Add;
        source.DiamondAugments.SkillCooldownReductionRequested += recordReduction;
        Check(source.GoldAugments.GetSkillDamage(100, runner.SimulationTime) == 185, "피의 계약과 골드 스킬 피해 합산 연동");
        healthBefore = health.CurrentHealth;
        source.GoldAugments.OnSkillUsed();
        Check(health.CurrentHealth == healthBefore - Mathf.RoundToInt(healthBefore * 0.04f), "피의 계약 스킬 사용 체력 소모 연동");

        for (int hit = 0; hit < 3; hit++)
        {
            DiamondHit(target, source, 1);
        }

        Check(reductions.Count == 1 && Mathf.Approximately(reductions[0], 0.3f), "전투의 순환 남은 스킬 시간 30% 감소 요청");
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        SetProperty(shooting, "AmmoCount", 0);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        DiamondHit(target, source, target.CurrentHealth);
        Check(shooting.AmmoCount == shooting.AmmoCapacity && reductions.Count == 2 && Mathf.Approximately(reductions[1], 0.5f),
            "사냥의 연쇄 게이지 완충과 스킬 시간 50% 감소 요청");
        SetProperty(health, "CurrentHealth", 1);
        source.GoldAugments.OnSkillUsed();
        Check(health.CurrentHealth == 1 && !health.IsDead, "피의 계약 체력 소모로 사망하지 않는 처리");
        source.DiamondAugments.SkillCooldownReductionRequested -= recordReduction;
        await Wait(0.05f);
        ClearPlayers();
    }


    // 실제 선택 검증 경로로 지정한 다이아 시험 후보 선택
    private static void ChooseDiamond(PlayerRoomState player, DiamondAugmentCatalog.Id id)
    {
        // 장시간 성장 대신 레벨만 준비하고 실제 보유 변경은 기존 선택 API 사용
        int level = player.GetPendingAugmentLevel();

        while (level == 0)
        {
            SetProperty(player, "ConfirmedLevelIndex", (int)GetProperty(player, "ConfirmedLevelIndex") + 1);
            level = player.GetPendingAugmentLevel();
        }

        player.GetAugmentOption(level, 1);
        ((int[])GetField(player, "rerollOptions"))[0] = (int)id;
        SetField(player, "lastAugmentSelectionFrame", -1);
        Check(player.TrySelectAugment(level, 1), "시험 다이아 선택: " + DiamondAugmentCatalog.Get((int)id).Name);
        player.RefreshMaxHealth();
        SetField(player, "lastAugmentSelectionFrame", -1);
    }


    // 발사 기록을 가진 일반 공격 승인으로 조건부 효과 검증
    private static void DiamondHit(WaitRoomPlayerHealth target, PlayerRoomState source, int damage, bool area = false)
    {
        // 스킬 및 추가 피해와 구분되는 공격 단위 식별자 고정
        int id = ++shotId;
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        source.DiamondAugments.BeginNormalAttack(id, shooting.AmmoCount, shooting.AmmoCapacity, area, runner.SimulationTime);
        target.ApplyDamage(shooting.Id, id, target.DamageWindow, damage, runner.LocalPlayer,
            Vector2.zero, Vector2.right, id, isArea: area);
    }


    // 오프라인 시험의 실제 공격을 발사하고 탄환 처리 진행
    private static async System.Threading.Tasks.Task FireAndDrive(WaitRoomPlayerShooting shooting)
    {
        // Shared 전용 로컬 입력 분기를 시험 어댑터로 보완
        shooting.enabled = true;
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        shooting.enabled = false;
        await DriveShooting(shooting, 0.6f);
    }


    // 실제 네트워크 위치와 피격 범위로 사격 시험 거리 준비
    private static void PositionPair(PlayerRoomState source, WaitRoomPlayerHealth target, float distance = 3f)
    {
        // 원점의 발사자와 오른쪽 피격 대상 배치
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        target.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * distance);
    }
}
#endif
