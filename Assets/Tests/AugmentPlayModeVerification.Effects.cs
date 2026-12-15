#if UNITY_EDITOR
using System;
using System.Collections;
using System.Threading.Tasks;
using Fusion;
using UnityEditor;
using UnityEngine;
using Id = AugmentCatalog.Id;

/// <summary>
/// 72개 증강의 전투 효과와 합산 상한 검증
/// </summary>
public static partial class AugmentPlayModeVerification
{
    // 처치 없이 피해량을 비교할 대상 체력과 기준 피해
    private const int TargetHealth = 100000;
    private const int TestDamage = 1000;


    // 피해 증가와 방어 및 이동속도의 합산 상한 검증
    private static async Task VerifyLimits()
    {
        // 큰 보너스를 직접 전달해 도형별 피해 상한 확인
        Check(HitWithBonus(2, 5f) == 2000, "삼각형 피해 증가 합계 100% 상한");
        Check(HitWithBonus(1, 5f) == 1600, "원 피해 증가 합계 60% 상한");
        Check(HitWithBonus(3, 5f) == 1600, "사각형 피해 증가 합계 60% 상한");

        PlayerRoomState square = SpawnPlayer(3);
        Own(square, Id.IronFortress, Id.BreakEncirclement, Id.Firmness, Id.CombatDefense);
        SetField(square.Augments, "combatDefenseUntil", runner.SimulationTime + 5);
        var first = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        var second = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        PositionPair(square, first, 3f);
        second.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.left * 3f);
        await Wait(1.1f);
        Check(Near(square.DamageReduction, 0.30f), "받는 피해 감소 합계 30% 상한");
        ClearPlayers();

        PlayerRoomState circle = SpawnPlayer(1);
        Own(circle, Id.Rolling, Id.DashReady, Id.BloodRush, Id.RestlessWheel);
        SetProperty(circle.GetComponent<WaitRoomPlayerHealth>(), "CurrentHealth", 1);
        SetField(circle.Augments, "restlessUntil", runner.SimulationTime + 5);
        Check(Near(Speed(circle), 0.30f), "이동속도 증가 합계 30% 상한");
        ClearPlayers();
    }


    // 3레벨 기본 능력치와 상시 배율 검증
    private static async Task VerifyBasicEffects()
    {
        foreach ((int shape, Id attack, Id health, float healthBonus, Id speed, float speedBonus) in new[]
        {
            (1, Id.SpinPower, Id.SturdyRim, 0.10f, Id.Rolling, 0.10f),
            (2, Id.SharpTip, Id.SolidSide, 0.10f, Id.LightBody, 0.05f),
            (3, Id.HeavyFist, Id.ThickWall, 0.15f, Id.PushForward, 0.05f)
        })
        {
            PlayerRoomState player = SpawnPlayer(shape);
            Own(player, attack);
            Check(Near(StartBonus(player, 2), 0.10f), AugmentCatalog.Get((int)attack).Name + " 공격력 10%");
            int before = player.GetComponent<WaitRoomPlayerHealth>().MaxHealth;
            Own(player, health);
            Check(player.GetComponent<WaitRoomPlayerHealth>().MaxHealth == Mathf.RoundToInt(before * (1f + healthBonus)),
                AugmentCatalog.Get((int)health).Name + $" 최대 체력 {healthBonus:P0}");
            Own(player, speed);
            Check(Near(Speed(player), speedBonus), AugmentCatalog.Get((int)speed).Name + $" 이동속도 {speedBonus:P0}");
            ClearPlayers();
        }

        foreach ((int shape, Id id, float multiplier) in new[]
            { (1, Id.RapidSpin, 0.85f), (2, Id.QuickHands, 0.90f), (3, Id.FastReload, 0.90f) })
        {
            // 실제 탄약 회복에 걸린 시간까지 비교
            PlayerRoomState player = SpawnPlayer(shape);
            Own(player, id);
            var shooting = player.GetComponent<WaitRoomPlayerShooting>();
            SetAmmo(shooting, 0);
            Invoke(shooting, "ReloadAmmo", Time.timeAsDouble);
            Check(Near((float)(double)GetField(shooting, "reloadDuration"), 2f * multiplier),
                AugmentCatalog.Get((int)id).Name + $" 회복 시간 2초 → {2f * multiplier:0.0}초");
            ClearPlayers();
        }

        await Wait(0.05f);
    }


    // 원 전용 조건부 증강 검증
    private static async Task VerifyCircleEffects()
    {
        PlayerRoomState player = SpawnPlayer(1);
        Own(player, Id.DashReady, Id.OpeningCombo);
        var shooting = player.GetComponent<WaitRoomPlayerShooting>();
        Check(Near(Speed(player), 0.10f) && Near(StartBonus(player, 3), 0.10f), "질주 준비와 선제 연타의 3칸 조건");
        SetAmmo(shooting, 2);
        Check(Near(Speed(player), 0f) && Near(StartBonus(player, 2), 0f), "질주 준비와 선제 연타의 2칸 미발동");
        ClearPlayers();

        // 거리와 명중 조건
        (PlayerRoomState source, WaitRoomPlayerHealth target) = SpawnPair(1, 1.5f, Id.CloseStrike, Id.Chase);
        Check(DamageDealt(source, target) == 1150 && Near(Speed(source), 0.10f), "밀착 공격 거리 2 이내 15%와 추격 이동속도");
        PositionPair(source, target, 3f);
        Check(DamageDealt(source, target) == 1000, "밀착 공격 거리 2 초과 미발동");
        await Wait(2.2f);
        Check(Near(Speed(source), 0f), "추격 2초 뒤 종료");
        ClearPlayers();

        await VerifyBushEffects();

        // 낮은 체력의 공격과 이동 및 회복
        player = SpawnPlayer(1);
        Own(player, Id.CorneredCounter, Id.BloodRush, Id.EmergencyRecovery);
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        Check(Near(StartBonus(player, 2), 0.30f) && Near(Speed(player), 0.10f), "궁지의 반격 20%와 피의 질주의 체력 비례 10%");
        SetProperty(health, "CurrentHealth", health.MaxHealth / 5);
        int before = health.CurrentHealth;
        await Wait(4.4f);
        int recovered = health.CurrentHealth - before;
        Check(Mathf.Abs(recovered - health.MaxHealth * 0.10f) <= 2f, "응급 회복 4초간 최대 체력 10%");
        await Wait(0.4f);
        Check(health.CurrentHealth == before + recovered, "응급 회복 재사용 대기 중 추가 회복 없음");
        ClearPlayers();

        await VerifyBoxHunter();

        // 이동 중 방어와 장전 및 약자 추격
        player = SpawnPlayer(1);
        Own(player, Id.FlexibleBody, Id.MovingCharge, Id.WeakPrey);
        await Wait(0.15f);
        Check(Near(player.DamageReduction, 0f) && Near(player.Augments.GetReloadTimeMultiplier(), 1f), "유연한 몸과 가속 충전의 정지 중 미발동");
        await MoveUntil(player, () => Near(player.DamageReduction, 0.10f) && Near(player.Augments.GetReloadTimeMultiplier(), 0.85f));
        Check(true, "유연한 몸 피해 10% 감소와 가속 충전 회복 시간 15% 감소");
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        PositionPair(player, target, 4.5f);
        await Wait(0.1f);
        Check(Near(Speed(player), 0f), "약자 추격의 건강한 적 미발동");
        SetProperty(target, "CurrentHealth", target.MaxHealth / 2);
        await Wait(0.1f);
        Check(Near(Speed(player), 0.15f), "약자 추격 거리 5 이내 이동속도 15%");
        PositionPair(player, target, 5.5f);
        await Wait(0.1f);
        Check(Near(Speed(player), 0f), "약자 추격 거리 5 초과 미발동");
        ClearPlayers();

        // 출혈과 흡혈 및 피해 상한
        (source, target) = SpawnPair(1, 3f, Id.Bleeding, Id.Vampirism);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", 1000);
        before = target.CurrentHealth;
        Hit(source, target, TestDamage, 0f);
        Check(before - target.CurrentHealth == 1000 && health.CurrentHealth == 1200, "흡혈 입힌 피해의 20% 회복");
        await Wait(2.4f);
        Check(before - target.CurrentHealth == 1150 && health.CurrentHealth == 1230, "출혈 2초간 15% 추가와 출혈 피해 흡혈");
        before = target.CurrentHealth;
        Hit(source, target, TestDamage, 0.55f);
        await Wait(2.4f);
        Check(before - target.CurrentHealth == 1600, "출혈을 포함한 원 피해 60% 상한");
        ClearPlayers();

        // 처치 보상
        (source, target) = SpawnPair(1, 3f, Id.Hunter, Id.HuntFeast);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        SetProperty(health, "CurrentHealth", 1000);
        SetAmmo(shooting, 1);
        Hit(source, target, target.CurrentHealth, 0f);
        Check(target.IsDead && shooting.AmmoCount == 2 && health.CurrentHealth == 1000 + Mathf.RoundToInt(health.MaxHealth * 0.20f),
            "사냥꾼 게이지 1칸과 사냥의 만찬 체력 20%");
        ClearPlayers();

        // 실제 점사 세 발과 다음 공격 강화
        (source, target) = SpawnPair(1, 2.5f, Id.PerfectCombo, Id.RestlessWheel);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        before = target.CurrentHealth;
        await FireAndDrive(shooting);
        Check(before - target.CurrentHealth == 870 && Near(Speed(source), 0.20f), "원 기본 세 발 피해와 멈추지 않는 바퀴");
        before = target.CurrentHealth;
        await FireAndDrive(shooting);
        Check(before - target.CurrentHealth == 377 * 3, "완벽한 연타 다음 공격 30%");
        await Wait(1.1f);
        Check(Near(Speed(source), 0f), "멈추지 않는 바퀴 1초 뒤 종료");
        ClearPlayers();
        (source, target) = SpawnPair(1, 3f, Id.PerfectCombo);
        HitSameAttack(source, target, 2);
        Check(Near(StartBonus(source, 2), 0f), "완벽한 연타 두 발 명중 미발동");
        ClearPlayers();

        // 추가 탄환까지 합친 공격 전체 상한
        (source, target) = SpawnPair(1, 2.5f, Id.FourthBullet);
        before = target.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        Check(before - target.CurrentHealth == 870 + 174, "네 번째 탄환 기본 피해 60%");
        Check(Near((1f + source.LimitDamageBonus(5f)) * 3.6f, 3f * 1.6f), "네 번째 탄환 포함 공격 전체 60% 상한");
        ClearPlayers();

        // 치명타 생존과 재사용 제한
        (source, target) = SpawnPair(2, 3f);
        Own(target.GetComponent<PlayerRoomState>(), Id.UndyingSpin);
        Hit(source, target, TargetHealth * 2, 0f);
        Check(!target.IsDead && target.CurrentHealth == 1, "불사 회전 체력 1 생존");
        Hit(source, target, 100, 0f);
        Check(target.IsDead, "불사 회전 90초 재사용 중 사망");
        ClearPlayers();
    }


    // 수풀 안의 공격과 밖으로 나온 뒤의 이동속도 검증
    private static async Task VerifyBushEffects()
    {
        // 실제 수풀 판정에 사용하는 스프라이트 범위 구성
        PlayerRoomState player = SpawnPlayer(1);
        var root = new GameObject("Verification Bush");
        root.SetActive(false);
        var bush = new GameObject("Bush").AddComponent<SpriteRenderer>();
        bush.transform.SetParent(root.transform, false);
        bush.sprite = player.GetComponent<SpriteRenderer>().sprite;
        bush.transform.localScale = Vector3.one * 5f;
        var area = root.AddComponent<PlayerBushArea>();
        root.SetActive(true);
        SetProperty(session, "CurrentBushArea", area);

        try
        {
            Own(player, Id.BushCharge, Id.BushAmbush);
            player.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
            await Wait(0.15f);
            Check(Near(StartBonus(player, 2), 0.15f) && Near(Speed(player), 0f), "수풀 매복 15%와 수풀 안의 돌격 미발동");
            player.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 50f);
            await Wait(0.15f);
            Check(Near(StartBonus(player, 2), 0f) && Near(Speed(player), 0.15f), "수풀 이탈 후 돌격 15%와 매복 해제");
            await Wait(2.1f);
            Check(Near(Speed(player), 0f), "수풀 돌격 2초 뒤 종료");
        }
        finally
        {
            SetProperty(session, "CurrentBushArea", null);
            UnityEngine.Object.Destroy(root);
            ClearPlayers();
        }
    }


    // 실제 경험치 상자에 대한 투사체 피해 검증
    private static async Task VerifyBoxHunter()
    {
        PlayerRoomState player = SpawnPlayer(1);
        Own(player, Id.BoxHunter);
        player.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        var boxPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>("Assets/Prefabs/GamePlayExperienceBox.prefab");
        NetworkObject instance = runner.Spawn(boxPrefab, Vector3.right * 2f);
        var box = instance.GetComponent<ExperienceBox>();
        await Wait(0.1f);
        var shooting = player.GetComponent<WaitRoomPlayerShooting>();
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        double deadline = EditorApplication.timeSinceStartup + 2;

        while ((int)GetProperty(box, "DamageTaken") == 0 && EditorApplication.timeSinceStartup < deadline)
        {
            await DriveShooting(shooting, 0.01f);
        }

        int taken = (int)GetProperty(box, "DamageTaken");
        Check(taken == 348 || taken == 696, $"상자 사냥꾼 탄환당 290 → 348 actual={taken}");
        runner.Despawn(instance);
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        PositionPair(player, target, 3f);
        target.SetMaxHealth(TargetHealth);
        Check(DamageDealt(player, target) == 1000, "상자 사냥꾼의 플레이어 피해 미적용");
        ClearPlayers();
    }


    // 삼각형 전용 조건부 증강 검증
    private static async Task VerifyTriangleEffects()
    {
        (PlayerRoomState source, WaitRoomPlayerHealth target) = SpawnPair(2, 3f, Id.HitAndRun, Id.OpeningShot, Id.KeepDistance);
        await Wait(0.1f);
        Check(Near(Speed(source), 0.10f), "거리 유지 거리 3 이내 이동속도 10%");
        Check(DamageDealt(source, target) == 1150 && Near(Speed(source), 0.20f), "선제 사격 15%와 치고 빠지기 합산");
        SetProperty(target, "CurrentHealth", Mathf.FloorToInt(target.MaxHealth * 0.89f));
        Check(DamageDealt(source, target) == 1000, "선제 사격 체력 90% 미만 미발동");
        PositionPair(source, target, 4f);
        await Wait(2.2f);
        Check(Near(Speed(source), 0f), "거리 유지와 치고 빠지기 종료");
        ClearPlayers();

        // 정지와 비공격 시간
        PlayerRoomState player = SpawnPlayer(2);
        Own(player, Id.SteadyStance, Id.LongBreath);
        player.Augments.BeginNormalAttack(3, 3, 1100, runner.SimulationTime);
        Check(Near(StartBonus(player, 2), 0f), "안정 자세와 긴 호흡의 준비 전 미발동");
        await Wait(1f);
        Check(Near(StartBonus(player, 2), 0.15f), "안정 자세 0.8초 정지 후 15%");
        await Wait(2.2f);
        Check(Near(StartBonus(player, 2), 0.40f), "긴 호흡 3초 후 25% 합산");
        player.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.one * 5f);
        Check(Near(StartBonus(player, 2), 0.25f), "이동 직후 안정 자세 해제");
        ClearPlayers();

        // 비전투 회복과 위기 이동
        player = SpawnPlayer(2);
        Own(player, Id.Regroup, Id.CrisisEscape);
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        player.Augments.OnDamaged(0, true, runner.SimulationTime);
        SetProperty(health, "CurrentHealth", 400);
        await Wait(0.15f);
        Check(Near(Speed(player), 0.20f), "위기 탈출 이동속도 20%");
        await Wait(4.3f);
        Check(health.CurrentHealth == 400 && Near(Speed(player), 0f), "재정비 5초 이전 회복 없음과 위기 탈출 종료");
        await Wait(1.7f);
        Check(health.CurrentHealth > 400 && health.CurrentHealth < 480, "재정비 5초 후 초당 2% 회복");
        ClearPlayers();

        // 대상 거리와 체력 및 약화
        (source, target) = SpawnPair(2, 7f, Id.SniperInstinct, Id.SlowBullet, Id.HitReload);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        SetAmmo(shooting, 1);
        Check(DamageDealt(source, target) == 1300 && Near(target.SlowMultiplier, 0.80f), "저격 본능 최대 30%와 둔화 탄환 20%");
        Check(shooting.AmmoCount == 1 && shooting.ReloadProgress >= 0.49f, "적중 장전 0.5칸");
        PositionPair(source, target, 3.5f);
        Check(DamageDealt(source, target) == 1150 && shooting.AmmoCount == 2, "저격 본능 절반 거리 15%와 적중 장전 누적");
        await Wait(1.2f);
        Check(Near(target.SlowMultiplier, 1f), "둔화 탄환 1초 뒤 종료");
        ClearPlayers();

        // 마무리와 처치 보상
        (source, target) = SpawnPair(2, 3f, Id.FinishingShot, Id.HuntInstinct);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        SetAmmo(shooting, 1);
        Check(DamageDealt(source, target) == 1000, "마무리 사격 체력 30% 초과 미발동");
        SetProperty(target, "CurrentHealth", target.MaxHealth * 3 / 10);
        Check(DamageDealt(source, target) == 1250, "마무리 사격 25%");
        Hit(source, target, TargetHealth, 0f);
        Check(target.IsDead && shooting.AmmoCount == 2 && Near(Speed(source), 0.10f), "사냥 본능 게이지 1칸과 이동속도 10%");
        ClearPlayers();

        // 게이지 조건과 실제 공격 피해
        (source, target) = SpawnPair(2, 3f, Id.OneShot);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        Check(shooting.AmmoCapacity == 1 && shooting.AmmoCount == 1, "일격필살 최대 게이지 1칸");
        int before = target.CurrentHealth;
        await FireAndDrive(shooting);
        Check(before - target.CurrentHealth == 1760 && shooting.AmmoCount == 0, "일격필살 실제 피해 60%와 게이지 소비");
        ClearPlayers();
        player = SpawnPlayer(2);
        Own(player, Id.LastRound);
        Check(Near(StartBonus(player, 1), 0.40f) && Near(StartBonus(player, 2), 0f), "마지막 한 발의 1칸 조건");
        ClearPlayers();

        // 실제 탄환의 사거리와 속도
        (source, target) = SpawnPair(2, 8.2f, Id.LongRange, Id.SwiftBullet);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        before = target.CurrentHealth;
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        object bullet = ((IList)GetField(shooting, "bullets"))[0];
        Check(Near((float)bullet.GetType().GetField("Speed").GetValue(bullet), 16f * 1.2f) &&
            Near((float)bullet.GetType().GetField("Range").GetValue(bullet), 8f), "초장거리 +1과 날렵한 탄환 20%");
        shooting.enabled = false;
        await DriveShooting(shooting, 0.6f);
        Check(before - target.CurrentHealth == 1100, "초장거리의 기존 사거리 밖 실제 명중");
        ClearPlayers();

        // 세 번의 연속 실제 공격에서 두 번째만 강화
        (source, target) = SpawnPair(2, 3f, Id.WeakPointAim);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();

        foreach (int expected in new[] { 1100, 1540, 1100 })
        {
            before = target.CurrentHealth;
            await FireAndDrive(shooting);
            Check(before - target.CurrentHealth == expected, $"약점 조준 연속 공격 피해 {expected}");
        }

        ClearPlayers();

        // 한 탄환이 두 적을 각각 한 번만 관통하는지 확인
        (source, target) = SpawnPair(2, 2.5f, Id.PiercingBullet);
        var behind = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        behind.SetMaxHealth(TargetHealth);
        behind.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 4.5f);
        await Wait(0.1f);
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        await FireAndDrive(shooting);
        Check(TargetHealth - target.CurrentHealth == 1100 && TargetHealth - behind.CurrentHealth == 770,
            "꿰뚫는 탄환 첫 적 100%와 두 번째 적 70%");
        Check(((IList)GetField(shooting, "bullets")).Count == 0, "관통 탄환의 사거리 종료 정리");
        ClearPlayers();

        // 기절과 대상 재사용 제한
        (source, target) = SpawnPair(2, 3f, Id.ShockBullet);
        Hit(source, target, 10, 0f);
        Check(target.IsStunned, "충격탄 기절");
        await Wait(0.4f);
        Hit(source, target, 10, 0f);
        Check(!target.IsStunned, "충격탄 0.25초 종료와 3초 재사용 제한");
        await Wait(2.9f);
        Hit(source, target, 10, 0f);
        Check(target.IsStunned, "충격탄 3초 뒤 재발동");
        ClearPlayers();
    }


    // 사각형 전용 조건부 증강 검증
    private static async Task VerifySquareEffects()
    {
        // 피격 반응과 반사 연쇄 차단
        (PlayerRoomState attacker, WaitRoomPlayerHealth health) = SpawnPair(3, 3f, Id.ThornWall);
        PlayerRoomState square = health.GetComponent<PlayerRoomState>();
        Own(square, Id.ThornWall, Id.RageAdvance, Id.Riposte);
        var attackerHealth = attacker.GetComponent<WaitRoomPlayerHealth>();
        int attackerBefore = attackerHealth.CurrentHealth;
        int before = health.CurrentHealth;
        Hit(attacker, health, TestDamage, 0f);
        Check(before - health.CurrentHealth == 1000 && attackerBefore - attackerHealth.CurrentHealth == 100, "가시 벽 10% 반사와 재반사 차단");
        Check(Near(Speed(square), 0.20f) && Near(StartBonus(square, 2), 0.15f), "분노의 전진 20%와 응수 15%");
        square.Augments.BeginNormalAttack(3, 3, 960, runner.SimulationTime);
        Check(Near(StartBonus(square, 2), 0f), "응수의 다음 공격 한 번 소비");
        await Wait(2.2f);
        Check(Near(Speed(square), 0f), "분노의 전진 2초 뒤 종료");
        ClearPlayers();

        // 명중 약화와 흡수
        (PlayerRoomState source, WaitRoomPlayerHealth target) = SpawnPair(3, 3f, Id.HeavyBlow, Id.WeakeningBlow, Id.Absorption);
        var sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(sourceHealth, "CurrentHealth", 1000);
        Hit(source, target, TestDamage, 0f);
        Check(Near(target.SlowMultiplier, 0.85f) && Near(target.AttackDamageMultiplier, 0.90f) && sourceHealth.CurrentHealth == 1100,
            "무거운 타격 15%와 약화 타격 10% 및 흡수 10%");
        before = sourceHealth.CurrentHealth;
        var targetShooting = target.GetComponent<WaitRoomPlayerShooting>();
        targetShooting.enabled = true;
        Invoke(targetShooting, "TryStartBurst", Time.timeAsDouble, Vector2.left);
        targetShooting.enabled = false;
        await DriveShooting(targetShooting, 0.5f);
        Check(before - sourceHealth.CurrentHealth == 990, "약화된 삼각형의 실제 공격 피해 1100 → 990");
        await Wait(1.8f);
        Check(Near(target.SlowMultiplier, 1f) && Near(target.AttackDamageMultiplier, 1f), "둔화와 약화 종료");
        ClearPlayers();

        // 정지와 포위 방어
        square = SpawnPlayer(3);
        Own(square, Id.Firmness);
        await Wait(1f);
        Check(Near(square.DamageReduction, 0.10f), "굳건함 0.8초 정지 후 10%");
        Own(square, Id.BreakEncirclement);
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        PositionPair(square, target, 3f);
        await Wait(0.2f);
        Check(Near(square.DamageReduction, 0f), "포위 돌파의 적 한 명 미발동");
        var second = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        second.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.left * 3f);
        await Wait(0.2f);
        Check(Near(square.DamageReduction, 0.15f), "포위 돌파의 적 두 명 15%");
        ClearPlayers();

        // 기본 자동 회복과 탄환 크기
        square = SpawnPlayer(3);
        Own(square, Id.QuickRebuild, Id.GiantBullet);
        health = square.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", 1000);
        SetField(health, "regeneratesHealth", true);
        SetProperty(health, "RecoveryTimer", TickTimer.CreateFromTicks(runner, 1));
        await Wait(0.25f);
        Check(health.CurrentHealth == 1000 + Mathf.CeilToInt(3100 * 0.05f * 1.5f), "빠른 재건 자동 회복 5% → 7.5%");
        var shooting = square.GetComponent<WaitRoomPlayerShooting>();
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        object bullet = ((IList)GetField(shooting, "bullets"))[0];
        Check(Near((float)bullet.GetType().GetField("Size").GetValue(bullet), 1.2f), "거대한 탄환 크기 20%");
        ClearPlayers();

        // 공격 전체 추가 피해와 두 발 명중 방어
        (source, target) = SpawnPair(3, 2.5f, Id.BodyWeight, Id.CombatDefense);
        before = target.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        Check(Mathf.Abs(before - target.CurrentHealth - (960 + 93)) <= 1, "체중 싣기 공격 전체 최대 체력 3%");
        Check(Near(source.DamageReduction, 0.10f), "전투 방어 두 발 명중 10%");
        await Wait(2.2f);
        Check(Near(source.DamageReduction, 0f), "전투 방어 2초 뒤 종료");
        ClearPlayers();

        // 실제 주기와 만료
        square = SpawnPlayer(3);
        Own(square, Id.CyclicBarrier);
        health = square.GetComponent<WaitRoomPlayerHealth>();
        await Wait(19f);
        Check(health.Shield == 0, "순환 방벽 20초 이전 미생성");
        await WaitUntil(() => health.Shield > 0, 3f);
        Check(health.Shield == 310, "순환 방벽 최대 체력 10%");
        await Wait(5.3f);
        Check(health.Shield == 0, "순환 방벽 5초 뒤 종료");
        ClearPlayers();

        // 포식 영구 중첩
        source = SpawnPlayer(3);
        Own(source, Id.Predation);
        sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();

        for (int kill = 1; kill <= 6; kill++)
        {
            var victim = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
            Hit(source, victim, victim.MaxHealth, 0f);
            Require(sourceHealth.MaxHealth == Mathf.RoundToInt(3100 * (1f + Mathf.Min(kill, 5) * 0.03f)), "포식 중첩 " + kill);
        }

        Check(source.PredationStacks == 5, "포식 처치당 3%와 최대 5번");
        ClearPlayers();

        // 저장 피해의 상한과 소비
        (attacker, health) = SpawnPair(2, 3f);
        square = health.GetComponent<PlayerRoomState>();
        Own(square, Id.Payback);
        health.SetMaxHealth(3000);
        Hit(attacker, health, 500, 0f);
        Check(Near(StartBonus(square, 2), 200f / 960f), "되갚기 받은 피해 40% 저장");
        Hit(attacker, health, 1000, 0f);
        Check(Near(StartBonus(square, 2), 300f / 960f), "되갚기 최대 체력 10% 상한");
        square.Augments.BeginNormalAttack(3, 3, 960, runner.SimulationTime);
        Check(Near(StartBonus(square, 2), 0f), "되갚기 다음 공격 소비");
        ClearPlayers();

        // 상시 방어와 위기 보호막
        (attacker, health) = SpawnPair(2, 3f);
        square = health.GetComponent<PlayerRoomState>();
        Own(square, Id.IronFortress);
        await Wait(0.1f);
        before = health.CurrentHealth;
        Hit(attacker, health, TestDamage, 0f);
        Check(before - health.CurrentHealth == 850, "철옹성 받는 피해 15% 감소");
        Own(square, Id.LastWall);
        health.SetMaxHealth(3100);
        SetProperty(health, "CurrentHealth", 900);
        await Wait(0.15f);
        Check(health.Shield == 620, "최후의 벽 최대 체력 20%");
        await Wait(4.2f);
        Check(health.Shield == 0, "최후의 벽 4초 종료와 재사용 제한");
        ClearPlayers();

        // 다섯 번째 피격의 범위 피해
        (attacker, health) = SpawnPair(2, 2f);
        square = health.GetComponent<PlayerRoomState>();
        Own(square, Id.Shockwave);
        health.SetMaxHealth(3000);
        var far = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        far.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 12f);
        await Wait(0.1f);
        attackerHealth = attacker.GetComponent<WaitRoomPlayerHealth>();
        attackerBefore = attackerHealth.CurrentHealth;

        for (int hit = 1; hit <= 5; hit++)
        {
            Require(attackerHealth.CurrentHealth == attackerBefore, "충격파 다섯 번 이전 미발동");
            Hit(attacker, health, 10, 0f);
        }

        Check(attackerBefore - attackerHealth.CurrentHealth == 150 && far.CurrentHealth == far.MaxHealth, "충격파 5번째 피격의 범위 안 5% 피해");
        ClearPlayers();

        // 체력과 실제 피격 범위 및 새 경기 초기화
        square = SpawnPlayer(3);
        await Wait(0.1f);
        Vector3 size = square.GetComponent<SpriteRenderer>().bounds.size;
        Own(square, Id.Gigantism);
        await Wait(0.15f);
        Check(square.GetComponent<WaitRoomPlayerHealth>().MaxHealth == 3720 &&
            Near(square.GetComponent<SpriteRenderer>().bounds.size.x, size.x * 1.1f), "거인화 최대 체력 20%와 피격 범위 10%");
        square.ResetProgress(false);
        await Wait(0.15f);
        Check(square.GetComponent<WaitRoomPlayerHealth>().MaxHealth == 3100 && !square.HasAugment(Id.Gigantism) &&
            Near(square.GetComponent<SpriteRenderer>().bounds.size.x, size.x), "새 경기의 증강과 체력 및 몸 크기 초기화");
        ClearPlayers();

        // 약화 시간 절반과 낮은 체력 이동
        (attacker, health) = SpawnPair(2, 3f, Id.ShockBullet, Id.SlowBullet);
        square = health.GetComponent<PlayerRoomState>();
        Own(square, Id.Indomitable);
        Hit(attacker, health, 10, 0f);
        float stun = ((TickTimer)GetProperty(health, "StunTimer")).RemainingTime(runner) ?? 0f;
        float slow = ((TickTimer)GetProperty(health, "SlowTimer")).RemainingTime(runner) ?? 0f;
        Check(stun > 0f && stun <= 0.15f && slow > 0.4f && slow <= 0.52f, $"불굴 기절·둔화 시간 절반 stun={stun}, slow={slow}");
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        Check(Near(Speed(square), 0.15f), "불굴 체력 50% 이하 이동속도 15%");
        ClearPlayers();
    }


    // 증강을 가진 발사자와 처치되지 않는 피격 대상 구성
    private static (PlayerRoomState, WaitRoomPlayerHealth) SpawnPair(int shape, float distance, params Id[] ids)
    {
        PlayerRoomState source = SpawnPlayer(shape);
        Own(source, ids);

        // 사각형 피격 증강 시험도 공격 피해 기준을 맞추도록 기본 대상은 삼각형 사용
        bool needsSquare = shape == 2 && ids.Length == 0;
        var target = SpawnPlayer(needsSquare ? 3 : 2).GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(TargetHealth);
        PositionPair(source, target, distance);
        return (source, target);
    }


    // 고유한 일반 공격 한 번의 명중 승인 요청
    private static void Hit(PlayerRoomState source, WaitRoomPlayerHealth target, int damage, float bonus)
    {
        int id = ++shotId;
        target.ApplyDamage(source.GetComponent<WaitRoomPlayerShooting>().Id, id, target.DamageWindow, damage,
            runner.LocalPlayer, Vector2.zero, Vector2.right, id, bonus);
    }


    // 같은 공격에 속한 여러 탄환의 명중 승인 요청
    private static void HitSameAttack(PlayerRoomState source, WaitRoomPlayerHealth target, int count)
    {
        int attack = ++shotId;

        for (int index = 0; index < count; index++)
        {
            target.ApplyDamage(source.GetComponent<WaitRoomPlayerShooting>().Id, ++shotId, target.DamageWindow, 10,
                runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        }

        shotId++;
    }


    // 기준 피해 명중으로 실제 줄어든 체력 조회
    private static int DamageDealt(PlayerRoomState source, WaitRoomPlayerHealth target)
    {
        int before = target.CurrentHealth;
        Hit(source, target, TestDamage, 0f);
        return before - target.CurrentHealth;
    }


    // 지정 도형의 보너스가 상한 적용 후 만드는 피해 조회
    private static int HitWithBonus(int shape, float bonus)
    {
        (PlayerRoomState source, WaitRoomPlayerHealth target) = SpawnPair(shape, 3f);
        int before = target.CurrentHealth;
        Hit(source, target, TestDamage, bonus);
        int damage = before - target.CurrentHealth;
        ClearPlayers();
        return damage;
    }


    // 현재 이동속도 보너스 조회
    private static float Speed(PlayerRoomState player)
    {
        return player.Augments.GetMovementBonus(runner.SimulationTime);
    }


    // 소비 없이 현재 공격 시작 보너스 조회
    private static float StartBonus(PlayerRoomState player, int ammo)
    {
        var shape = player.SelectedShape;
        return (float)typeof(AugmentState).GetMethod("GetAttackBonus", PrivateInstance).Invoke(player.Augments,
            new object[] { ammo, WaitRoomPlayerShooting.MaxAmmo, shape.Damage * shape.BulletCount, (double)runner.SimulationTime });
    }


    // 시험용 탄약과 새 충전 시작 시각 지정
    private static void SetAmmo(WaitRoomPlayerShooting shooting, int ammo)
    {
        SetProperty(shooting, "AmmoCount", ammo);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
    }


    // 조건이 성립할 때까지 네트워크 위치를 조금씩 이동
    private static async Task MoveUntil(PlayerRoomState player, Func<bool> condition)
    {
        var movement = player.GetComponent<WaitRoomPlayerMovement>();
        double deadline = EditorApplication.timeSinceStartup + 3;

        while (!condition())
        {
            Require(EditorApplication.timeSinceStartup < deadline, "이동 조건 대기 시간 초과");
            movement.TeleportForRespawn(movement.CombatPosition + Vector2.right * 0.1f);
            await Wait(0.005f);
        }
    }


    // 소수 배율의 계산 오차 허용 비교
    private static bool Near(float actual, float expected)
    {
        return Mathf.Abs(actual - expected) < 0.002f;
    }
}
#endif
