#if UNITY_EDITOR
using System.Threading.Tasks;
using Fusion;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 공격형 실버 15종의 실제 피해 승인과 전투 및 수명 경계 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 기존 세 등급 회귀에 새 실버 시나리오를 추가할 실행 상태
    private const string OffenseKey = "SilverAugmentVerification.Offense";


    // 공격형 실버와 기존 세 등급의 배치 플레이 검증 시작
    public static void RunOffense()
    {
        // 기존 프리팹 및 실제 Fusion 틱 기반 검증 환경 재사용
        SessionState.SetBool(OffenseKey, true);
        RunDiamond();
    }


    // 발사 강화와 대상 조건 및 약화와 추가 피해 순차 검증
    private static async Task VerifyOffensiveSilver()
    {
        // 기존 저장 번호와 신규 카드 개수의 호환성 확인
        Check(SilverAugmentCatalog.Count == 30 && (int)SilverAugmentCatalog.Id.CyclicBarrier == 15 &&
            (int)SilverAugmentCatalog.Id.HuntingFervor == 30, "기존 실버 번호 유지와 신규 15종 등록");
        await VerifyOffensiveStarts();
        await VerifyOffensiveTargets();
        await VerifyOffensiveDebuffs();
        await VerifyOffensiveSwitchAndFervor();
    }


    // 정지 및 체력과 보호막 및 응수의 발사 시점 고정 검증
    private static async Task VerifyOffensiveStarts()
    {
        // 한 공격에 여러 실버 배율을 합산한 실제 투사체 피해 확인
        PlayerRoomState source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.SharpBullets);
        Choose(source, SilverAugmentCatalog.Id.HealthyOffense);
        Choose(source, SilverAugmentCatalog.Id.BarrierOffense);
        Choose(source, SilverAugmentCatalog.Id.Sentry);
        Choose(source, SilverAugmentCatalog.Id.Riposte);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        PositionPair(source, target);
        health.GrantShield(1000, 10f);
        await Wait(1f);
        int before = target.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        int expected = Mathf.RoundToInt(source.GetAttackDamage(source.SelectedStartingAugment.Damage) * 1.49f);
        Check(before - target.CurrentHealth == expected, "날카로운 탄환·여유로운 공세·방벽 공세·고정 포대의 실제 발사 합산");

        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.left);
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.34f), "고정 포대 이동 직후 강화 해제");
        Damage(health, target, 100);
        Check(Mathf.Approximately(source.SilverAugments.BeginNormalAttack(3, 3, true), 1.52f) &&
            Mathf.Approximately(source.SilverAugments.BeginNormalAttack(3, 3, true), 1.34f), "응수는 다음 공격 한 번만 강화");
        Damage(health, target, 100);
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.34f), "응수 재사용 중 재피격의 갱신 차단");
        ClearPlayers();

        // 저체력 발사 조건과 회복에 따른 해제 확인
        source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.CorneredAssault);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", Mathf.FloorToInt(health.MaxHealth * 0.3f));
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.18f), "궁지의 맹공 체력 30% 경계 발동");
        health.Heal(health.MaxHealth);
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1f), "궁지의 맹공 회복 후 해제");
        ClearPlayers();
    }


    // 거리와 적 체력 및 상태 조건의 실제 피해 검증
    private static async Task VerifyOffensiveTargets()
    {
        // 가까운 거리와 먼 거리의 배율이 동시에 적용되지 않는 경계 확인
        PlayerRoomState source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.ClosePressure);
        Choose(source, SilverAugmentCatalog.Id.DistanceAdvantage);
        Choose(source, SilverAugmentCatalog.Id.FirstStrike);
        Choose(source, SilverAugmentCatalog.Id.ExploitOpening);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(10000);
        PositionPair(source, target, 3f);
        int before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(before - target.CurrentHealth == 138, "근접 압박 거리 3과 선제 타격 합산");
        PositionPair(source, target, 6f);
        before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(before - target.CurrentHealth == 135, "거리의 이점 거리 6과 선제 타격 합산");
        PositionPair(source, target, 4f);
        SetProperty(target, "CurrentHealth", 8900);
        target.ApplyPursuitSlow(target.DamageWindow);
        before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(before - target.CurrentHealth == 115, "빈틈 포착 둔화 적용과 선제 타격 체력 조건 해제");
        before = target.CurrentHealth;
        target.ApplyDamage(health.Id, -++shotId, target.DamageWindow, 100, runner.LocalPlayer,
            Vector2.zero, Vector2.zero, isSecondary: true);
        Check(before - target.CurrentHealth == 100, "이차 피해에 일반 공격 전용 대상 배율 미적용");
        ClearPlayers();

        // 짧은 사거리 직업의 무효 후보와 상위 사거리 증강 조합 확인
        source = SpawnPlayer(true, 2);
        Check(!source.IsSelectableAugment((int)SilverAugmentCatalog.Id.DistanceAdvantage), "사거리 4 직업의 거리의 이점 후보 제외");
        ChooseGold(source, GoldAugmentCatalog.Id.LongRange);
        Check(source.IsSelectableAugment((int)SilverAugmentCatalog.Id.DistanceAdvantage), "장거리 사격으로 사거리 6 확보 시 후보 허용");
        ClearPlayers();
        await Wait(0.05f);
    }


    // 화상의 다탄 합산과 장전 및 회복 억제 수명 검증
    private static async Task VerifyOffensiveDebuffs()
    {
        // 다탄과 같은 탄환 재승인에서도 총 화상 피해 8% 유지
        PlayerRoomState source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.EmberBullets);
        Choose(source, SilverAugmentCatalog.Id.OpenWounds);
        Choose(source, SilverAugmentCatalog.Id.SuppressiveFire);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(10000);
        var shooting = target.GetComponent<WaitRoomPlayerShooting>();
        int attack = ++shotId;
        int before = target.CurrentHealth;

        for (int index = 0; index < 5; index++)
        {
            target.ApplyDamage(source.GetComponent<WaitRoomPlayerShooting>().Id, ++shotId, target.DamageWindow,
                100, runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        }

        target.ApplyDamage(source.GetComponent<WaitRoomPlayerShooting>().Id, shotId, target.DamageWindow,
            100, runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        Check(before - target.CurrentHealth == 500, "같은 공격 5발 승인과 동일 탄환 재승인 차단");
        int woundedBefore = target.CurrentHealth;
        target.Heal(100);
        Check(target.CurrentHealth - woundedBefore == 80, "상처 벌리기 실제 회복 20% 감소");
        SetProperty(shooting, "AmmoCount", 0);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        Invoke(shooting, "ReloadAmmo", Time.timeAsDouble);
        Check(Mathf.Abs((float)(double)GetField(shooting, "reloadDuration") - 2f / 0.85f) < 0.001f,
            "견제 사격 실제 게이지 회복 시간과 15% 감속");
        before = target.CurrentHealth;
        await Wait(2.3f);
        Check(before - target.CurrentHealth == 40, "불씨 탄환 공격 전체 피해 500의 8%만 적용과 이차 피해 재발동 차단");
        before = target.CurrentHealth;
        target.Heal(100);
        Check(target.CurrentHealth - before == 100 && Mathf.Approximately(target.SilverReloadMultiplier, 1f),
            "회복 감소와 견제 사격의 실제 2초 만료");
        Damage(target, health, 100);
        Check(Mathf.Approximately(target.SilverReloadMultiplier, 1f), "견제 사격 대상별 5초 재사용 중 재발동 차단");
        before = target.CurrentHealth;
        await Wait(0.6f);
        Check(before == target.CurrentHealth, "불씨 탄환 대상별 3초 재사용 중 재발동 차단");
        await Wait(2.3f);
        Damage(target, health, 100);
        Check(Mathf.Approximately(target.SilverReloadMultiplier, 0.85f), "견제 사격 재사용 후 재발동");

        // 생명 구간 변경 후 화상과 두 약화가 남지 않는지 확인
        Damage(target, health, target.MaxHealth);
        Check(target.IsDead && Mathf.Approximately(target.SilverReloadMultiplier, 1f), "사망 시 진행 화상과 장전 약화 제거");
        await Wait(0.6f);
        Check(target.CurrentHealth == 0, "사망 후 남은 화상의 추가 피해 차단");
        ClearPlayers();
    }


    // 승인 대상 전환과 처치 강화의 갱신 및 해제 검증
    private static async Task VerifyOffensiveSwitchAndFervor()
    {
        PlayerRoomState source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.SwitchFire);
        Choose(source, SilverAugmentCatalog.Id.HuntingFervor);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        // 빈 시험 씬의 부활 위치를 기존 플레이어 Transform으로 제공
        SetField(health, "respawnPoint", source.transform);
        var first = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        var second = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        first.SetMaxHealth(10000);
        second.SetMaxHealth(10000);
        int before = first.CurrentHealth;
        Damage(first, health, 100);
        Check(before - first.CurrentHealth == 100, "전환 사격 최초 명중은 비교 대상만 기록");
        before = second.CurrentHealth;
        int attack = ++shotId;

        for (int index = 0; index < 5; index++)
        {
            second.ApplyDamage(source.GetComponent<WaitRoomPlayerShooting>().Id, ++shotId, second.DamageWindow,
                100, runner.LocalPlayer, Vector2.zero, Vector2.right, attack);
        }

        Check(before - second.CurrentHealth == 560, "전환 사격 같은 공격의 다탄 전체에 12% 추가 피해");
        before = first.CurrentHealth;
        Damage(first, health, 100);
        Check(before - first.CurrentHealth == 100, "전환 사격 재사용 중 다른 대상 전환 보너스 차단");
        await Wait(3.2f);
        before = second.CurrentHealth;
        Damage(second, health, 100);
        Check(before - second.CurrentHealth == 112, "전환 사격 3초 재사용 후 재발동");
        int previousWindow = second.DamageWindow;
        Damage(second, health, second.MaxHealth);
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.18f), "사냥의 열기 실제 처치 후 발동");
        await Wait(3f);
        Damage(first, health, first.MaxHealth);
        await Wait(2.2f);
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.18f), "사냥의 열기 추가 처치 시 시간 갱신과 중첩 없음");
        await Wait(3f);
        Check(Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1f), "사냥의 열기 마지막 처치 5초 후 해제");

        // 부활 뒤 늦게 도착한 이전 생명의 명중 승인으로 추가 피해 생성 차단
        Check(second.CanUseAugments && second.DamageWindow != previousWindow, "전환 사격 지연 승인 검증의 실제 부활 완료");
        source.SetAugmentReadyAt(PlayerRoomState.AugmentCooldown.SwitchFire, 0d);
        SetField(source.SilverAugments, "previousTarget", first.Id);
        before = second.CurrentHealth;
        Invoke(second, "RPC_PlayerHit", source.GetComponent<WaitRoomPlayerShooting>().Id, ++shotId,
            false, true, false, false, 100, false, false, 100, previousWindow, runner.LocalPlayer);
        Check(second.CurrentHealth == before, "이전 생명 명중 승인의 전환 추가 피해를 부활 대상에 적용하지 않는 경계");
        ClearPlayers();
    }
}
#endif
