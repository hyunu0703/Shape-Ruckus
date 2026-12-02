#if UNITY_EDITOR
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEditor;
using UnityEngine;

/// <summary>
/// 신규 실버의 직업별 실제 발사와 상위 등급 개별 조합 및 피해 보상 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 직업 조합 검증의 실행 상태와 일정한 시험 피해 기준
    private const string ClassMatrixKey = "SilverAugmentVerification.ClassMatrix";
    private const int MatrixTargetHealth = 1000000;
    private const int MatrixStoredDamage = 37;


    // 신규 직업 조합과 기존 공격형 및 세 등급 회귀 검증 시작
    public static void RunClassMatrix()
    {
        // 사용자 씬을 유지하는 기존 배치 실행과 결과 기록 경로 재사용
        SessionState.SetBool(ClassMatrixKey, true);
        RunOffense();
    }


    // 모든 직업과 신규 실버 및 선택 가능한 상위 등급의 개별 조합 검증
    private static async Task VerifyClassMatrix()
    {
        // 대량의 성공 로그에 반복 스택을 붙이지 않는 시험 출력 설정
        StackTraceLogType previousTrace = Application.GetStackTraceLogType(LogType.Log);
        Application.SetStackTraceLogType(LogType.Log, StackTraceLogType.None);
        int cases = 0;

        try
        {
            // 즉발 직업의 무효 조합은 공격 검증 대신 실제 선택 제한 확인
            PlayerRoomState triangle = SpawnPlayer(true, 1);
            Check(!triangle.IsSelectableAugment((int)SilverAugmentCatalog.Id.DistanceAdvantage) &&
                !triangle.IsSelectableAugment((int)DiamondAugmentCatalog.Id.TwinProjectiles),
                "즉발 직업의 거리의 이점·쌍발 사격 후보 제외");
            ChooseGold(triangle, GoldAugmentCatalog.Id.LongRange);
            Check(!triangle.IsSelectableAugment((int)SilverAugmentCatalog.Id.DistanceAdvantage),
                "즉발 사거리 3에 장거리 사격을 더해도 거리 6 카드 제외");
            ClearPlayers();
            var partners = new List<int> { 0 };

            for (int id = GoldAugmentCatalog.FirstId; id < GoldAugmentCatalog.FirstId + GoldAugmentCatalog.Count; id++)
            {
                if (GoldAugmentCatalog.IsSelectable(id))
                {
                    partners.Add(id);
                }
            }

            for (int id = DiamondAugmentCatalog.FirstId; id < DiamondAugmentCatalog.FirstId + DiamondAugmentCatalog.Count; id++)
            {
                if (DiamondAugmentCatalog.IsSelectable(id))
                {
                    partners.Add(id);
                }
            }

            for (int job = 1; job <= 4; job++)
            {
                for (int id = 16; id <= 30; id++)
                {
                    var silver = (SilverAugmentCatalog.Id)id;

                    foreach (int partner in partners)
                    {
                        // 즉발의 무효 사거리와 쌍발 조합은 실제 후보 제외로 확인
                        if (job == 1 && (silver == SilverAugmentCatalog.Id.DistanceAdvantage ||
                            partner == (int)DiamondAugmentCatalog.Id.TwinProjectiles))
                        {
                            continue;
                        }

                        await VerifyClassPair(job, silver, partner, partner == 0);
                        cases++;

                        if (cases % 40 == 0)
                        {
                            await Wait(0.02f);
                        }
                    }
                }

                Check(true, "직업 " + job + "의 신규 실버 및 상위 등급 개별 조합 완료, 누적 " + cases);
            }

            Check(cases == 1874, "4개 직업의 실버 단독·골드 15종·다이아 16종 유효 조합 1874개 검증");

            // 고정 추가 피해와 투사체 증가 또는 단발 배율을 동시에 갖춘 삼중 조합 확인
            int tripleCases = 0;

            for (int job = 1; job <= 4; job++)
            {
                for (int id = 16; id <= 30; id++)
                {
                    if (job == 1 && id == (int)SilverAugmentCatalog.Id.DistanceAdvantage)
                    {
                        continue;
                    }

                    int diamond = job == 1 ? (int)DiamondAugmentCatalog.Id.SingleRound : (int)DiamondAugmentCatalog.Id.TwinProjectiles;
                    await VerifyClassPair(job, (SilverAugmentCatalog.Id)id, (int)GoldAugmentCatalog.Id.HealthPower, false, diamond);
                    tripleCases++;
                }
            }

            Check(tripleCases == 59, "신규 실버·체력의 힘·쌍발 사격 또는 단발 집중 삼중 조합 59개 검증");
            await VerifyMatrixDefensiveInteractions();
        }
        finally
        {
            // 검증 종료와 실패 시 원래 출력 설정 복구
            Application.SetStackTraceLogType(LogType.Log, previousTrace);
            ClearPlayers();
        }
    }


    // 실제 선택과 발사 및 피해 승인으로 한 개의 직업별 조합 검증
    private static async Task VerifyClassPair(int job, SilverAugmentCatalog.Id silver, int partner, bool useRealTime, int secondPartner = 0)
    {
        PlayerRoomState source = SpawnPlayer(true, job);

        // 짧은 사거리 직업은 사거리 증강을 먼저 얻어 유효 조합만 선택
        if (silver == SilverAugmentCatalog.Id.DistanceAdvantage && job == 2 && partner != (int)GoldAugmentCatalog.Id.LongRange)
        {
            Check(!source.IsSelectableAugment((int)silver), "산탄 직업의 거리 카드 기본 제외");
            ChooseGold(source, GoldAugmentCatalog.Id.LongRange);
        }

        if (GoldAugmentCatalog.IsValid(partner))
        {
            ChooseGold(source, (GoldAugmentCatalog.Id)partner);
        }
        else if (DiamondAugmentCatalog.IsValid(partner))
        {
            ChooseDiamond(source, (DiamondAugmentCatalog.Id)partner);
        }

        if (DiamondAugmentCatalog.IsValid(secondPartner))
        {
            ChooseDiamond(source, (DiamondAugmentCatalog.Id)secondPartner);
        }

        Choose(source, silver);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        var target = SpawnPlayer(true, 1).GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(MatrixTargetHealth);
        float distance = silver == SilverAugmentCatalog.Id.DistanceAdvantage ? 6f : 2f;
        PositionPair(source, target, distance);
        source.transform.position = Vector3.zero;
        target.transform.position = Vector3.right * distance;
        target.transform.localScale = Vector3.one * 4f;
        double now = runner.SimulationTime;
        PrepareMatrixConditions(source, target, silver, partner, now);

        // 기대값은 카드 기획 수치로 계산하고 실제 발사 결과와 독립 비교
        // 실버 배율을 먼저 만든 뒤 등급별 증가분을 더하는 실제 반올림 순서 유지
        float startBonus = 1f + MatrixSilverStartBonus(silver);
        float targetBonus = silver == SilverAugmentCatalog.Id.ClosePressure ? 0.12f :
            silver == SilverAugmentCatalog.Id.DistanceAdvantage || silver == SilverAugmentCatalog.Id.ExploitOpening ? 0.10f :
            silver == SilverAugmentCatalog.Id.FirstStrike && partner != (int)GoldAugmentCatalog.Id.FinishingBlow ? 0.15f : 0f;
        float partnerTargetBonus = partner == (int)GoldAugmentCatalog.Id.FinishingBlow ? 0.20f :
            partner == (int)DiamondAugmentCatalog.Id.DuelDeclaration ? 0.25f : 0f;
        startBonus += partner == (int)GoldAugmentCatalog.Id.AttackPreparation ? 0.35f :
            partner == (int)DiamondAugmentCatalog.Id.LinkedStrike || partner == (int)DiamondAugmentCatalog.Id.SingleRound ? 1f :
            partner == (int)DiamondAugmentCatalog.Id.OverchargedMagazine ? 0.40f : 0f;
        startBonus += secondPartner == (int)DiamondAugmentCatalog.Id.SingleRound ? 1f : 0f;
        startBonus -= 1f;
        int flat = partner == (int)GoldAugmentCatalog.Id.HealthPower || partner == (int)GoldAugmentCatalog.Id.ShieldRetaliation
            ? Mathf.RoundToInt(health.MaxHealth * 0.05f) : partner == (int)DiamondAugmentCatalog.Id.ShieldCapacitor ? MatrixStoredDamage : 0;
        int baseDamage = source.GetAttackDamage(source.SelectedStartingAugment.Damage);
        int count = source.SelectedStartingAugment.BulletCount;
        bool twin = partner == (int)DiamondAugmentCatalog.Id.TwinProjectiles || secondPartner == (int)DiamondAugmentCatalog.Id.TwinProjectiles;
        int expectedRaw = count * Mathf.RoundToInt(baseDamage * (1f + startBonus)) + flat;

        if (twin)
        {
            expectedRaw += count * Mathf.RoundToInt(baseDamage * (1f + startBonus) * 0.6f);
        }

        var rawHits = new List<int>();
        int before = target.CurrentHealth;
        int sourceBefore = health.CurrentHealth;

        if (useRealTime)
        {
            // 단독 조합은 실제 시간의 투사체 이동과 충돌까지 확인
            await FireAndDrive(shooting);
            // 먼 거리의 점사 마지막 탄환도 도달할 수 있는 실제 비행 시간 보장
            await DriveShooting(shooting, 0.4f);
            rawHits.AddRange(MatrixRawShares(baseDamage, startBonus, flat, count, twin, partner));
        }
        else
        {
            // 조합 행렬은 점사 예약만 앞당기고 기존 충돌 및 RPC 피해 승인 경로 사용
            shooting.enabled = true;
            Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
            Invoke(shooting, "AdvanceBurst", Time.timeAsDouble + 1.0);
            rawHits.AddRange(MatrixRawShares(baseDamage, startBonus, flat, count, twin, partner));
            var bullets = (IList)GetField(shooting, "bullets");
            var snapshot = new object[bullets.Count];
            bullets.CopyTo(snapshot, 0);
            var targets = (List<WaitRoomPlayerHealth>)GetField(shooting, "targets");
            targets.Clear();
            targets.Add(target);
            int actualRaw = 0;

            foreach (object bullet in snapshot)
            {
                actualRaw += (int)bullet.GetType().GetField("Damage").GetValue(bullet);
                Invoke(shooting, "TryApplyHit", bullet, distance + 1f);
            }

            Check(source.SelectedStartingAugment.UsesTriangleBullet || actualRaw == expectedRaw,
                $"발사 원본 총 피해 보존: {job}/{silver}/{partner}+{secondPartner}, 실제 {actualRaw}, 기대 {expectedRaw}");
            shooting.enabled = false;
        }

        int expectedDirect = 0;
        int expectedSwitch = 0;
        int rawTotal = 0;
        int releasedSwitch = 0;

        foreach (int raw in rawHits)
        {
            expectedDirect += Mathf.RoundToInt(raw * (1f + (targetBonus + partnerTargetBonus)));
            rawTotal += raw;

            if (silver == SilverAugmentCatalog.Id.SwitchFire)
            {
                int totalSwitch = Mathf.RoundToInt(rawTotal * 0.12f);
                expectedSwitch += Mathf.RoundToInt((totalSwitch - releasedSwitch) * (1f + partnerTargetBonus));
                releasedSwitch = totalSwitch;
            }
        }

        int giant = partner == (int)DiamondAugmentCatalog.Id.GiantStrike
            ? Mathf.RoundToInt(Mathf.RoundToInt(health.MaxHealth * 0.08f) * (1f + partnerTargetBonus)) : 0;
        int expectedBurn = 0;

        if (silver == SilverAugmentCatalog.Id.EmberBullets)
        {
            if (useRealTime)
            {
                await Wait(2.2f);
            }
            else
            {
                target.GetComponent<PlayerRoomState>().SilverAugments.Tick(runner.SimulationTime + 2.1, 0f);
            }

            expectedBurn = Mathf.RoundToInt(Mathf.RoundToInt(rawTotal * 0.08f) * (1f + partnerTargetBonus));
        }

        int actual = before - target.CurrentHealth;
        int expected = expectedDirect + expectedSwitch + giant + expectedBurn;
        Check(actual == expected, $"직업 조합 피해: {job}/{silver}/{partner}, 실제 {actual}, 기대 {expected}");

        if (silver == SilverAugmentCatalog.Id.SuppressiveFire)
        {
            Check(Mathf.Approximately(target.SilverReloadMultiplier, 0.85f), "직업별 견제 사격 적용 " + job + "/" + partner);
        }

        if (silver == SilverAugmentCatalog.Id.OpenWounds)
        {
            int beforeHeal = target.CurrentHealth;
            target.Heal(100);
            Check(target.CurrentHealth - beforeHeal == 80, "직업별 상처 벌리기 회복 감소 " + job + "/" + partner);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.CombatAdaptation)
        {
            Check(source.AdaptationStacks == 1, "다탄과 추가 피해의 성장 한 번 제한 " + job + "/" + silver);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.Vampirism)
        {
            float scale = source.SelectedStartingAugment.UsesTriangleBullet ? 0.15f : 0.30f;
            int expectedHeal = Mathf.Min(health.MaxHealth - sourceBefore, Mathf.FloorToInt(expected * scale));
            Check(health.CurrentHealth - sourceBefore == expectedHeal,
                $"직업 조합 흡혈: {job}/{silver}, 실제 {health.CurrentHealth - sourceBefore}, 기대 {expectedHeal}");
        }

        ClearPlayers();
    }


    // 발사 시작 조건과 상위 등급의 비교 가능한 발동 상태 구성
    private static void PrepareMatrixConditions(PlayerRoomState source, WaitRoomPlayerHealth target,
        SilverAugmentCatalog.Id silver, int partner, double now)
    {
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();

        // 흡혈 검증의 회복 공간과 실버 자체의 체력 조건 구분
        if (partner == (int)DiamondAugmentCatalog.Id.Vampirism && silver != SilverAugmentCatalog.Id.HealthyOffense)
        {
            SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        }

        if (silver == SilverAugmentCatalog.Id.CorneredAssault)
        {
            SetProperty(health, "CurrentHealth", Mathf.FloorToInt(health.MaxHealth * 0.3f));
        }

        if (silver == SilverAugmentCatalog.Id.Riposte)
        {
            Damage(health, target, 1);
        }

        if (silver == SilverAugmentCatalog.Id.BarrierOffense)
        {
            health.GrantShield(1000, 10f);
        }

        if (silver == SilverAugmentCatalog.Id.Sentry)
        {
            SetField(source.SilverAugments, "stationaryPosition", Vector2.zero);
            SetField(source.SilverAugments, "lastMovedAt", now - 1.0);
        }

        if (silver == SilverAugmentCatalog.Id.ExploitOpening)
        {
            target.ApplyPursuitSlow(target.DamageWindow);
        }

        if (silver == SilverAugmentCatalog.Id.SwitchFire)
        {
            SetField(source.SilverAugments, "previousTarget", health.Id);
        }

        if (silver == SilverAugmentCatalog.Id.HuntingFervor)
        {
            var victim = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
            Damage(victim, health, victim.MaxHealth);
            runner.Despawn(victim.Object);
        }

        // 조건 대기 자체는 기존 수명 검증에서 확인하고 행렬에서는 발동 직전 상태 고정
        SetField(source.GoldAugments, "lastAttackAt", now - 4.0);

        if (partner == (int)GoldAugmentCatalog.Id.FocusFire)
        {
            SetField(source.GoldAugments, "focusTarget", target.Id);
            SetField(source.GoldAugments, "focusStacks", 4);
            SetField(source.GoldAugments, "focusUntil", now + 10.0);
        }

        if (partner == (int)GoldAugmentCatalog.Id.ShieldRetaliation)
        {
            SetField(source.GoldAugments, "retaliationUntil", now + 4.0);
        }

        if (partner == (int)GoldAugmentCatalog.Id.FinishingBlow)
        {
            SetProperty(target, "CurrentHealth", MatrixTargetHealth / 4);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.LinkedStrike)
        {
            SetField(source.DiamondAugments, "linkedUntil", now + 4.0);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.GiantStrike)
        {
            SetField(source.DiamondAugments, "giantHits", 2);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.ShieldCapacitor)
        {
            SetField(source.DiamondAugments, "storedDamage", (float)MatrixStoredDamage);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.OverchargedMagazine)
        {
            SetField(source.DiamondAugments, "fullSince", now - 3.0);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.FinalRound)
        {
            SetProperty(shooting, "AmmoCount", 1);
        }

        if (partner == (int)DiamondAugmentCatalog.Id.DuelDeclaration)
        {
            source.StartDuel(target.Id);
        }

        // 저체력 골드의 실제 보호막과 자원 반응도 발사 이전에 적용
        source.GoldAugments.Tick(now);
    }


    // 기획 수치로 단독 실버의 발사 증가량 계산
    private static float MatrixSilverStartBonus(SilverAugmentCatalog.Id silver)
    {
        // 대상 조건 증가와 이차 피해는 별도 기대값으로 분리
        return silver == SilverAugmentCatalog.Id.SharpBullets ? 0.06f :
            silver == SilverAugmentCatalog.Id.HealthyOffense || silver == SilverAugmentCatalog.Id.BarrierOffense ? 0.08f :
            silver == SilverAugmentCatalog.Id.CorneredAssault || silver == SilverAugmentCatalog.Id.Riposte ||
            silver == SilverAugmentCatalog.Id.HuntingFervor ? 0.12f : silver == SilverAugmentCatalog.Id.Sentry ? 0.10f : 0f;
    }


    // 독립적인 정수 분배 기대값으로 실제 투사체별 피해 구성
    private static List<int> MatrixRawShares(int damage, float bonus, int flat, int count, bool twin, int partner)
    {
        // 추가 투사체가 없는 경우 앞선 투사체부터 나머지 배정
        var hits = new List<int>();
        int projectiles = count * (twin ? 2 : 1);
        float allocatedWeight = 0f;
        int allocatedFlat = 0;

        for (int index = 0; index < projectiles; index++)
        {
            float scale = twin && index % 2 == 1 ? 0.6f : 1f;
            allocatedWeight += scale;
            int cumulativeFlat = twin ? Mathf.RoundToInt(flat * allocatedWeight / (count * 1.6f)) :
                (index + 1) * (flat / projectiles) + Mathf.Min(index + 1, flat % projectiles);
            int hit = Mathf.RoundToInt(damage * (1f + bonus) * scale) + cumulativeFlat - allocatedFlat;
            allocatedFlat = cumulativeFlat;
            hits.Add(partner == (int)GoldAugmentCatalog.Id.FocusFire ? Mathf.RoundToInt(hit * 1.20f) : hit);
        }

        return hits;
    }


    // 피해 대상이 보유한 방어와 회복 및 장전 조합의 별도 검증
    private static async Task VerifyMatrixDefensiveInteractions()
    {
        // 대상이 가진 회복과 보호막 및 자원 증강의 직접 상호작용 확인
        for (int job = 1; job <= 4; job++)
        {
            PlayerRoomState source = SpawnPlayer(true, job);
            Choose(source, SilverAugmentCatalog.Id.OpenWounds);
            PlayerRoomState defender = SpawnPlayer(true, job);
            ChooseGold(defender, GoldAugmentCatalog.Id.Overhealing);
            ChooseDiamond(defender, DiamondAugmentCatalog.Id.Vampirism);
            var sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
            var defenderHealth = defender.GetComponent<WaitRoomPlayerHealth>();
            SetProperty(defenderHealth, "CurrentHealth", defenderHealth.MaxHealth - 1000);
            Damage(defenderHealth, sourceHealth, 100);
            int before = defenderHealth.CurrentHealth;
            Damage(sourceHealth, defenderHealth, 100);
            Check(defenderHealth.CurrentHealth - before == 24, "회복 감소와 흡혈의 실제 회복 합산 직업 " + job);
            SetProperty(defenderHealth, "CurrentHealth", defenderHealth.MaxHealth);
            defenderHealth.Heal(100);
            Check(defenderHealth.Shield == 40, "회복 감소 이후 과잉 회복 보호막 전환 직업 " + job);
            ClearPlayers();

            source = SpawnPlayer(true, job);
            Choose(source, SilverAugmentCatalog.Id.SuppressiveFire);
            defender = SpawnPlayer(true, job);
            Choose(defender, SilverAugmentCatalog.Id.QuickReload);
            ChooseGold(defender, GoldAugmentCatalog.Id.HuntingMomentum);
            ChooseDiamond(defender, DiamondAugmentCatalog.Id.BreakEncirclement);
            sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
            defenderHealth = defender.GetComponent<WaitRoomPlayerHealth>();
            PositionPair(source, defenderHealth, 2f);
            source.transform.position = Vector3.zero;
            defender.transform.position = Vector3.right * 2f;
            var nearby = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
            nearby.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 3f);
            nearby.transform.position = Vector3.right * 3f;
            var victim = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
            Damage(victim, defenderHealth, victim.MaxHealth);
            runner.Despawn(victim.Object);
            defender.DiamondAugments.Tick(runner.SimulationTime);
            Damage(defenderHealth, sourceHealth, 1);
            var shooting = defender.GetComponent<WaitRoomPlayerShooting>();
            SetProperty(shooting, "AmmoCount", 0);
            SetField(shooting, "reloadDuration", 2.0);
            SetField(shooting, "nextReloadTime", Time.timeAsDouble + 1.0);
            Invoke(shooting, "ReloadAmmo", Time.timeAsDouble);
            Check(defender.IsSurrounded && Mathf.Abs((float)(double)GetField(shooting, "reloadDuration") - 2f / (1.9f * 0.85f)) < 0.001f &&
                Mathf.Abs(shooting.ReloadProgress - 0.5f) < 0.02f,
                "견제 사격·신속 장전·사냥의 기세·포위 돌파 합산과 진행률 보존 직업 " + job);
            ClearPlayers();

            source = SpawnPlayer(true, job);
            Choose(source, SilverAugmentCatalog.Id.BarrierOffense);
            ChooseGold(source, GoldAugmentCatalog.Id.EmergencyBarrier);
            ChooseGold(source, GoldAugmentCatalog.Id.ShieldAmplification);
            ChooseDiamond(source, DiamondAugmentCatalog.Id.SecondWind);
            sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
            var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
            SetProperty(sourceHealth, "CurrentHealth", sourceHealth.MaxHealth / 5);
            source.GoldAugments.Tick(runner.SimulationTime);
            Check(sourceHealth.Shield == Mathf.RoundToInt(Mathf.RoundToInt(sourceHealth.MaxHealth * 0.4f) * 1.5f) &&
                Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.12f),
                "위기 방벽과 보호막 증폭의 방벽 공세 활성화 직업 " + job);
            Damage(sourceHealth, attacker, sourceHealth.Shield + sourceHealth.CurrentHealth);
            Check(sourceHealth.CurrentHealth == 1 && sourceHealth.Shield > 0 &&
                Mathf.Approximately(source.SilverAugments.GetAttackMultiplier(3, 3), 1.12f),
                "재기의 심장으로 생성된 보호막의 방벽 공세 유지 직업 " + job);
            ClearPlayers();
        }

        // 실제 시간의 만료와 대상별 재사용 제한은 기존 수명 검증으로 재확인
        await VerifyOffensiveDebuffs();
    }
}
#endif
