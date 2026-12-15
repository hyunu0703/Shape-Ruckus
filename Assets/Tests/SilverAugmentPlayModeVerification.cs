#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using LogType = UnityEngine.LogType;

/// <summary>
/// 실제 플레이어 프리팹과 오프라인 Fusion 틱으로 실버 증강 통합 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 배치 실행과 도메인 재로드 사이 검증 수명 보관
    private const string PendingKey = "SilverAugmentVerification.Pending";
    private const string ExitKey = "SilverAugmentVerification.Exit";
    private const string GoldKey = "SilverAugmentVerification.Gold";
    private const string DiamondKey = "SilverAugmentVerification.Diamond";
    private const string ResultPath = "Logs/SilverAugmentVerification.txt";
    private const string PrefabPath = "Assets/Prefabs/WaitRoomPlayer.prefab";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> Results = new();
    private static readonly List<PlayerRoomState> Players = new();
    private static NetworkRunner runner;
    private static NetworkObject prefab;
    private static SharedSession session;
    private static int shotId;
    private static int errorCount;


    // 도메인 재로드 후 플레이 모드 전환 콜백 복구
    [InitializeOnLoadMethod]
    private static void Initialize()
    {
        // 중복 콜백 등록 방지
        EditorApplication.playModeStateChanged -= OnPlayModeChanged;
        EditorApplication.playModeStateChanged += OnPlayModeChanged;
    }


    // 배치 Unity의 executeMethod 진입점
    public static void Run()
    {
        // 사용자 편집 세션의 장면을 변경하지 않는 배치 실행 전용 제한
        if (!Application.isBatchMode)
        {
            throw new InvalidOperationException("배치 모드에서 실행할 실버 증강 통합 검증");
        }

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        SessionState.SetBool(PendingKey, true);
        EditorApplication.EnterPlaymode();
    }


    // 실버 회귀와 골드 조합 검증의 배치 실행 진입점
    public static void RunGold()
    {
        // 기존 오프라인 실행 환경을 공유하고 골드 시나리오만 추가
        SessionState.SetBool(GoldKey, true);
        Run();
    }


    // 플레이 진입 시 검증 시작 및 종료 코드 전달
    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        // 요청된 배치 실행만 자동 진행
        if (state == PlayModeStateChange.EnteredPlayMode && SessionState.GetBool(PendingKey, false))
        {
            VerifyAsync();
        }
        else if (state == PlayModeStateChange.EnteredEditMode && SessionState.GetBool(PendingKey, false))
        {
            SessionState.SetBool(PendingKey, false);

            if (!string.IsNullOrEmpty(SessionState.GetString(MobilePreviousSceneKey, "")))
            {
                // 에디터 메뉴로 시작한 모바일 검증 뒤 원본 씬 복귀
                string previousScene = SessionState.GetString(MobilePreviousSceneKey, "");
                SessionState.SetString(MobilePreviousSceneKey, "");
                EditorSceneManager.OpenScene(previousScene);
                return;
            }

            // 열린 에디터에서 시작한 검증은 기존 장면으로 복귀
            if (SessionState.GetBool(NetworkFixesKey, false))
            {
                SessionState.SetBool(NetworkFixesKey, false);
                EditorSceneManager.OpenScene(SessionState.GetString(NetworkPreviousSceneKey, ""));
                return;
            }

            EditorApplication.Exit(SessionState.GetInt(ExitKey, 1));
        }
    }


    // 네트워크 실행과 전투 및 UI 시나리오 순차 검증
    private static async void VerifyAsync()
    {
        // 새 검증 복사본의 에디터 시작 지연 작업이 끝난 뒤 게임 오류 계측 시작
        await Wait(0.5f);

        // 예외 발생 시에도 결과 파일과 종료 상태 보존
        int exitCode = 1;
        Application.logMessageReceived += CountErrors;

        try
        {
            await StartRunner();

            if (SessionState.GetBool(MobilePendingKey, false))
            {
                await VerifyMobileControls();
                Check(errorCount == 0, "모바일 조작 플레이 중 오류 로그 없음");
                exitCode = 0;
                return;
            }

            await VerifyBugFixes();

            if (SessionState.GetBool(NetworkFixesKey, false))
            {
                // 입력과 기존 보상 회귀 후 실제 두 클라이언트 통신 검증
                await VerifyAttackAndMovement();
                await VerifyApprovalAndGiantRewards();
                await VerifySharedInputAudit();
                Check(errorCount == 0, "네트워크 전투 회귀 중 예상하지 않은 오류 로그 없음");
                exitCode = 0;
                return;
            }

            if (SessionState.GetBool(BugFixesOnlyKey, false))
            {
                // 변경된 공격과 명중 보상 경로에 검증 범위 한정
                await VerifyAttackAndMovement();
                await VerifyApprovalAndGiantRewards();
                Check(errorCount == 0, "버그 회귀 플레이 중 예상하지 않은 오류 로그 없음");
                exitCode = 0;
                return;
            }

            if (SessionState.GetBool(ClassMatrixKey, false))
            {
                await VerifyClassMatrix();
            }

            if (SessionState.GetBool(OffenseKey, false))
            {
                await VerifyOffensiveSilver();
                await VerifyAllOwnedCandidates();
            }

            if (SessionState.GetBool(SharedOnlyKey, false))
            {
                await VerifySharedInputAudit();
                Check(errorCount == 0, "Shared 플레이 중 오류 로그 없음");
                exitCode = 0;
                return;
            }

            if (SessionState.GetBool(AuditKey, false))
            {
                await VerifyAugmentAudit();
            }

            await VerifyShieldOverlay();
            await VerifySelection();
            await VerifyDeathSelection();
            await VerifyAttackAndMovement();
            await VerifyHealing();
            await VerifyShield();
            await VerifyReflectionAndExplosion();

            if (SessionState.GetBool(GoldKey, false))
            {
                await VerifyGoldSelection();
                await VerifyGoldGrowthAndAttack();
                await VerifyGoldProtection();
                await VerifyGoldAmmoAndPursuit();
                await VerifySkillHooks();
            }

            if (SessionState.GetBool(DiamondKey, false))
            {
                await VerifyDiamondSelection();
                await VerifyDiamondProjectiles();
                await VerifyDiamondAmmoAndLinks();
                await VerifyDiamondHealingAndBank();
                await VerifyDiamondSurvival();
                await VerifyDiamondDuelAndSurround();
                await VerifyDiamondGrowthAndSkills();
            }

            if (SessionState.GetBool(AuditKey, false))
            {
                await VerifySharedInputAudit();
            }

            Check(errorCount == 0, "플레이 중 오류 로그 없음");
            exitCode = 0;
        }
        catch (Exception exception)
        {
            Results.Add("FAIL: " + exception);
            Debug.LogException(exception);
        }
        finally
        {
            // 네트워크와 이벤트 수명 정리 후 편집 모드로 복귀
            Application.logMessageReceived -= CountErrors;

            if (runner != null && runner.IsRunning)
            {
                await runner.Shutdown();
            }

            Directory.CreateDirectory(Path.GetDirectoryName(ResultPath));
            string resultPath = SessionState.GetBool(MobilePendingKey, false) ? "Logs/MobileControlsVerification.txt" :
                SessionState.GetBool(NetworkFixesKey, false) ? "Logs/NetworkCombatVerification.txt" :
                SessionState.GetBool(BugFixesOnlyKey, false) ? "Logs/BugFixVerification.txt" :
                SessionState.GetBool(ClassMatrixKey, false) ? "Logs/SilverClassMatrixVerification.txt" :
                SessionState.GetBool(OffenseKey, false) ? "Logs/SilverOffenseVerification.txt" :
                SessionState.GetBool(SharedOnlyKey, false) ? "Logs/AugmentSharedAuditVerification.txt" :
                SessionState.GetBool(AuditKey, false) ? "Logs/AugmentAuditVerification.txt" :
                SessionState.GetBool(DiamondKey, false) ? "Logs/DiamondAugmentVerification.txt" :
                SessionState.GetBool(GoldKey, false) ? "Logs/GoldAugmentVerification.txt" : ResultPath;
            File.WriteAllLines(resultPath, Results, new System.Text.UTF8Encoding(false));

            if (SessionState.GetBool(MobilePendingKey, false))
            {
                EditorPrefs.SetBool("ShapeRuckus.MobileControlsQA", SessionState.GetBool(MobilePreviousSettingKey, false));
                SessionState.SetBool(MobilePendingKey, false);
            }

            SessionState.SetBool(BugFixesOnlyKey, false);
            SessionState.SetBool(GoldKey, false);
            SessionState.SetBool(DiamondKey, false);
            SessionState.SetBool(AuditKey, false);
            SessionState.SetBool(SharedOnlyKey, false);
            SessionState.SetBool(OffenseKey, false);
            SessionState.SetBool(ClassMatrixKey, false);
            SessionState.SetInt(ExitKey, exitCode);
            EditorApplication.ExitPlaymode();
        }
    }


    // 클라우드 접속 없이 실제 네트워크 프리팹 실행
    private static async Task StartRunner()
    {
        // 비활성 객체에 필수 프리팹을 먼저 연결해 Awake 검증 통과
        prefab = AssetDatabase.LoadAssetAtPath<NetworkObject>(PrefabPath);
        Check(prefab != null, "플레이어 프리팹 로드");
        var sessionObject = new GameObject("Silver Verification Session");
        sessionObject.SetActive(false);
        session = sessionObject.AddComponent<SharedSession>();
        SetField(session, "playerPrefab", prefab.GetComponent<PlayerRoomState>());
        sessionObject.SetActive(true);
        SetProperty(session, "CurrentScreen", SharedSession.Screen.Room);
        runner = new GameObject("Silver Verification Runner").AddComponent<NetworkRunner>();
        SetField(session, "runner", runner);
        var sceneManager = runner.gameObject.AddComponent<NetworkSceneManagerDefault>();
        StartGameResult result = await runner.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Single,
            SceneManager = sceneManager
        });
        Check(result.Ok, "오프라인 Fusion 플레이 시작");
        await Wait(0.2f);
    }


    // 카드 선택과 레벨업 및 리롤을 실제 UI 경로로 검증
    private static async Task VerifySelection()
    {
        // 프리팹 폰트와 기존 선택창의 버튼 및 코루틴 재사용
        PlayerRoomState player = SpawnPlayer();
        var canvasObject = new GameObject("Silver Verification Canvas", typeof(Canvas));
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        TMP_FontAsset font = (TMP_FontAsset)GetField(player.GetComponent<WaitRoomPlayerHud>(), "nicknameFont");
        var view = new AugmentSelectionView(canvasObject.transform, session, font);
        view.Bind(player);
        await Wait(0.35f);
        Check(player.GetPendingAugmentLevel() == 0 && !player.BlocksCombatInput, "직업 선택 없이 시작 직후 조작 가능");

        // 기존 경험치 경로로 3레벨 증강창 진입
        player.AddExperience();
        player.AddExperience();
        player.AddExperience();
        await WaitUntil(() => (int)GetProperty(player, "ConfirmedLevelIndex") >= 2, 5f);
        Check(player.GetPendingAugmentLevel() == 0 && !player.BlocksCombatInput, "생존 중 3레벨 도달 시 증강 선택 보류");
        SetDead(player, true);
        await Wait(0.5f);
        int first = player.GetAugmentOption(3, 1);
        int second = player.GetAugmentOption(3, 2);
        int third = player.GetAugmentOption(3, 3);
        Check(first != second && first != third && second != third, "실버 초기 후보 중복 없음");
        Check(player.BlocksCombatInput, "증강 선택 중 전투 입력 잠금");
        FindButton(canvasObject, "증강 1 리롤").onClick.Invoke();
        await Wait(0.5f);
        int rerolled = player.GetAugmentOption(3, 1);
        Check(rerolled != first && rerolled != second && rerolled != third, "리롤 후보 교체 및 카드 간 중복 제외");
        Check(!player.TryRerollAugment(3, 1, out int unusedCandidate), "카드당 리롤 한 번 제한");
        bool hasDescription = false;

        foreach (TextMeshProUGUI label in canvasObject.GetComponentsInChildren<TextMeshProUGUI>())
        {
            bool isGold = GoldAugmentCatalog.IsValid(rerolled);
            bool isDiamond = DiamondAugmentCatalog.IsValid(rerolled);
            var definition = isDiamond ? DiamondAugmentCatalog.Get(rerolled) :
                isGold ? GoldAugmentCatalog.Get(rerolled) : SilverAugmentCatalog.Get(rerolled);
            hasDescription |= label.text.Contains(definition.Name) && label.text.Contains(isDiamond ? "다이아" : isGold ? "골드" : "실버");
        }

        Check(hasDescription, "선택 카드의 등급 및 이름·효과 표시");
        FindButton(canvasObject, "증강 1").onClick.Invoke();
        await Wait(0.3f);
        Check(player.HasAugment(rerolled), "증강 UI 선택의 실제 보유 상태 반영");
        SetProperty(player, "ConfirmedLevelIndex", 5);
        Check(player.GetAugmentOption(6, 1) != rerolled && player.GetAugmentOption(6, 2) != rerolled &&
            player.GetAugmentOption(6, 3) != rerolled, "다음 레벨에서 기보유 증강 후보 제외");
        view.Bind(null);
        UnityEngine.Object.Destroy(canvasObject);
        ClearPlayers();
    }


    // 생존 중 누적된 증강의 사망 시 연속 선택과 부활 후 이월 검증
    private static async Task VerifyDeathSelection()
    {
        // 실제 피해와 부활 타이머로 사망 구간을 구성하고 실제 선택창 연결
        PlayerRoomState player = SpawnPlayer();
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetField(health, "respawnPoint", attacker.transform);
        var canvasObject = new GameObject("Death Verification Canvas", typeof(Canvas));
        var font = (TMP_FontAsset)GetField(player.GetComponent<WaitRoomPlayerHud>(), "nicknameFont");
        var view = new AugmentSelectionView(canvasObject.transform, session, font);
        GameObject overlay = canvasObject.transform.Find("Augment Selection").gameObject;
        view.Bind(player);

        // 9레벨까지 생존한 상태의 선택 보류 확인
        SetProperty(player, "ConfirmedLevelIndex", 8);
        await Wait(0.2f);
        Check(!overlay.activeSelf && player.GetPendingAugmentLevel() == 0 && !player.BlocksCombatInput,
            "9레벨까지 생존 중 증강창 숨김과 조작 유지");

        // 한 번의 사망에서 3·6·9레벨 증강을 순서대로 선택
        Damage(health, attacker, health.CurrentHealth);

        foreach (int level in new[] { 3, 6, 9 })
        {
            await WaitUntil(() => overlay.activeSelf && player.GetPendingAugmentLevel() == level, 1f);
            await WaitUntil(() => GetField(view, "cardAnimation") == null, 1f);
            int candidate = player.GetAugmentOption(level, 1);
            FindButton(canvasObject, "증강 1").onClick.Invoke();
            await WaitUntil(() => player.HasAugment(candidate), 1f);
            Check(health.IsDead, $"사망 중 {level}레벨 누적 증강 선택");
        }

        Check(!overlay.activeSelf && player.GetPendingAugmentLevel() == 0, "누적 증강 세 번 선택 후 증강창 닫힘");
        await WaitUntil(() => health.CanUseAugments, 10f);

        // 선택하지 않고 부활한 증강의 숨김과 다음 사망 이월 확인
        SetProperty(player, "ConfirmedLevelIndex", 11);
        Damage(health, attacker, health.CurrentHealth);
        await WaitUntil(() => overlay.activeSelf, 1f);
        int carried = player.GetAugmentOption(12, 1);
        await WaitUntil(() => health.CanUseAugments, 10f);
        Check(!overlay.activeSelf && !player.BlocksCombatInput, "미선택 부활 시 증강창 닫힘과 조작 복구");
        Damage(health, attacker, health.CurrentHealth);
        await WaitUntil(() => overlay.activeSelf, 1f);
        Check(player.GetPendingAugmentLevel() == 12 && player.GetAugmentOption(12, 1) == carried,
            "미선택 증강과 후보의 다음 사망 이월");
        view.Bind(null);
        UnityEngine.Object.Destroy(canvasObject);
        ClearPlayers();
    }


    // 공격·장전·이동 효과와 실제 투사체 명중 검증
    private static async Task VerifyAttackAndMovement()
    {
        PlayerRoomState source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.LastRound);
        Choose(source, SilverAugmentCatalog.Id.OpeningRound);
        Choose(source, SilverAugmentCatalog.Id.SteadyAim);
        Choose(source, SilverAugmentCatalog.Id.PursuingSteps);
        Choose(source, SilverAugmentCatalog.Id.QuickReload);
        SilverAugmentState state = source.SilverAugments;
        Check(Mathf.Approximately(state.GetAttackMultiplier(3, 3), 1.10f) &&
            Mathf.Approximately(state.GetAttackMultiplier(1, 3), 1.15f), "첫 탄과 마지막 탄 피해 배율");
        Check(Mathf.Approximately(state.GetProjectileSpeedMultiplier(), 1.15f), "안정된 조준 투사체 배율");
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        target.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(new Vector2(3f, 0f));
        await Wait(0.15f);
        int before = target.CurrentHealth;
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        // Single 모드의 StateAuthority=None 차이를 시험 어댑터에서만 보완
        shooting.enabled = false;
        await DriveShooting(shooting, 0.5f);
        int expected = Mathf.RoundToInt(source.GetAttackDamage(source.SelectedShape.Damage) * 1.10f);
        Check(before - target.CurrentHealth == expected,
            $"실제 일반 공격 투사체의 첫 탄 피해와 명중 승인 actual={before - target.CurrentHealth}, expected={expected}, " +
            $"control={shooting.HasLocalControl}, authority={source.Object.StateAuthority}, local={runner.LocalPlayer}, " +
            $"source={source.transform.position}, target={target.transform.position}, ammo={shooting.AmmoCount}");
        Check(Mathf.Approximately(state.GetMovementMultiplier(runner.SimulationTime), 1.05f), "추격의 발걸음 명중 발동");
        await DriveShooting(shooting, 1.35f);
        Check(shooting.AmmoCount == WaitRoomPlayerShooting.MaxAmmo, "신속 장전 한 칸 약 1.67초 회복");
        await DriveShooting(shooting, 0.3f);
        Check(Mathf.Approximately(state.GetMovementMultiplier(runner.SimulationTime), 1f), "추격 보너스 시간 만료");
        ClearPlayers();

        PlayerRoomState survivor = SpawnPlayer();
        Choose(survivor, SilverAugmentCatalog.Id.SurvivalInstinct);
        var health = survivor.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", Mathf.FloorToInt(health.MaxHealth * 0.3f));
        Check(Mathf.Approximately(survivor.SilverAugments.GetMovementMultiplier(runner.SimulationTime), 1.08f),
            "생존 본능 30% 임계값 발동");
        ClearPlayers();
    }


    // 오프라인 권한 표현을 보완해 기존 탄환 이동과 장전 함수 실행
    private static async Task DriveShooting(WaitRoomPlayerShooting shooting, float duration)
    {
        // 실제 Fusion 틱을 사용하되 Shared 전용 로컬 입력 권한 분기만 시험에서 우회
        double deadline = EditorApplication.timeSinceStartup + duration;

        while (EditorApplication.timeSinceStartup < deadline)
        {
            // 점사 예약탄도 기존 발사 함수로 생성한 뒤 오프라인 이동 판정 진행
            shooting.enabled = true;
            Invoke(shooting, "AdvanceBurst", Time.timeAsDouble);
            shooting.enabled = false;
            Invoke(shooting, "AdvanceBullets", true);
            Invoke(shooting, "ReloadAmmo", Time.timeAsDouble);
            await Wait(0.02f);
        }
    }


    // 최대 체력과 지속 회복 및 처치 보상 검증
    private static async Task VerifyHealing()
    {
        PlayerRoomState player = SpawnPlayer();
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        Choose(player, SilverAugmentCatalog.Id.SturdyFoundation);
        Check(health.MaxHealth == Mathf.RoundToInt(player.GetBaseMaxHealth() * 1.08f), "튼튼한 기초 최대 체력 8% 증가");
        Choose(player, SilverAugmentCatalog.Id.FirstAid);
        SetProperty(health, "CurrentHealth", Mathf.FloorToInt(health.MaxHealth * 0.2f));
        int before = health.CurrentHealth;
        await Wait(4.25f);
        int recovered = health.CurrentHealth - before;
        Check(Mathf.Abs(recovered - health.MaxHealth * 0.08f) <= 2f, "응급 처치 4초간 총 8% 회복");
        await Wait(0.3f);
        Check(health.CurrentHealth == before + recovered, "응급 처치 쿨타임 중 반복 회복 차단");
        Choose(player, SilverAugmentCatalog.Id.Recuperation);
        player.SilverAugments.RecordCombat(runner.SimulationTime);
        before = health.CurrentHealth;
        await Wait(4.7f);
        Check(health.CurrentHealth == before, "재정비 비전투 5초 이전 회복 차단");
        await Wait(1.3f);
        Check(health.CurrentHealth > before, "재정비 비전투 5초 후 회복");
        Choose(player, SilverAugmentCatalog.Id.HuntingReward);
        var victim = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        before = health.CurrentHealth;
        Damage(victim, health, victim.MaxHealth);
        Check(health.CurrentHealth - before == Mathf.RoundToInt(health.MaxHealth * 0.1f), "사냥의 보상 승인된 처치 회복");
        ClearPlayers();
    }


    // 실제 피해 경로와 HUD에서 보호막 겹침 및 양방향 감소 검증
    private static async Task VerifyShieldOverlay()
    {
        // 회복 증강 없이 요청 예시의 체력과 보호막 구성
        PlayerRoomState player = SpawnPlayer();
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        var hud = player.GetComponent<WaitRoomPlayerHud>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "MaxHealth", 1000);
        SetProperty(health, "CurrentHealth", 1000);
        health.GrantShield(500, 10f);
        await Wait(0.1f);
        Invoke(hud, "LateUpdate");
        var fill = (SpriteRenderer)GetField(hud, "fill");
        var shield = (SpriteRenderer)GetField(hud, "shieldFill");
        float fullWidth = fill.transform.localScale.x;
        float rightEdge = fullWidth * 0.5f;
        Check(shield.enabled && shield.color == Color.white && shield.sortingOrder > fill.sortingOrder,
            "흰 보호막을 초록 체력보다 앞에 표시");
        Check(Mathf.Approximately(shield.transform.localScale.x, fullWidth * 0.5f) &&
            Mathf.Approximately(shield.transform.localPosition.x, fullWidth * 0.25f) &&
            Mathf.Approximately(shield.transform.localPosition.y, fill.transform.localPosition.y) &&
            Mathf.Approximately(shield.transform.localScale.y, fill.transform.localScale.y),
            "체력 1000과 보호막 500에서 같은 높이의 오른쪽 절반 덮기");

        // 보호막만 감소할 때 체력 유지와 흰 영역 왼쪽 경계 이동 확인
        Damage(health, attacker, 250);
        Invoke(hud, "LateUpdate");
        Check(health.CurrentHealth == 1000 && health.Shield == 250 &&
            Mathf.Approximately(fill.transform.localScale.x, fullWidth), "보호막 250 흡수 중 초록 체력 유지");
        Check(Mathf.Approximately(shield.transform.localScale.x, fullWidth * 0.25f) &&
            Mathf.Approximately(shield.transform.localPosition.x + shield.transform.localScale.x * 0.5f, rightEdge),
            "보호막 오른쪽 끝 고정 및 왼쪽에서 오른쪽으로 감소");

        // 보호막 초과 피해만 체력에 전달하고 기존 체력 감소 방향 확인
        Damage(health, attacker, 400);
        Invoke(hud, "LateUpdate");
        Check(health.Shield == 0 && health.CurrentHealth == 850 && !shield.enabled,
            "보호막 소진 후 초과 피해 150만 체력 차감 및 흰 영역 숨김");
        Damage(health, attacker, 100);
        Invoke(hud, "LateUpdate");
        Check(health.CurrentHealth == 750 && Mathf.Approximately(fill.transform.localScale.x, fullWidth * 0.75f) &&
            Mathf.Approximately(fill.transform.localPosition.x - fill.transform.localScale.x * 0.5f, -rightEdge),
            "보호막 소진 후 초록 체력의 왼쪽 끝 고정 및 오른쪽부터 감소");

        // 최대 체력 초과 보호막도 테두리 안에 표시하고 실제 흡수량 유지
        health.GrantShield(1500, 10f);
        Invoke(hud, "LateUpdate");
        Check(Mathf.Approximately(shield.transform.localScale.x, fullWidth) &&
            Mathf.Approximately(shield.transform.localPosition.x, 0f), "최대 체력 초과 보호막 표시 너비 제한");
        Damage(health, attacker, 1000);
        Check(health.Shield == 500 && health.CurrentHealth == 750, "표시 너비와 무관하게 실제 보호막 전량 흡수");
        ClearPlayers();
    }


    // 실제 30초 주기와 보호막 흡수·파괴·만료 검증
    private static async Task VerifyShield()
    {
        PlayerRoomState player = SpawnPlayer();
        Choose(player, SilverAugmentCatalog.Id.CyclicBarrier);
        Choose(player, SilverAugmentCatalog.Id.AbsorptionEmber);
        Choose(player, SilverAugmentCatalog.Id.ShieldAfterglow);
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        Check(health.Shield == 0, "순환 방벽 선택 직후 즉시 생성 없음");
        await WaitUntil(() => health.Shield > 0, 32f);
        int expectedShield = Mathf.RoundToInt(health.MaxHealth * 0.1f);
        Check(health.Shield == expectedShield, "순환 방벽 실제 30초 후 최대 체력 10% 생성");
        SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
        int before = health.CurrentHealth;
        Damage(health, attacker, expectedShield / 2);
        Check(health.Shield == expectedShield - expectedShield / 2 &&
            health.CurrentHealth == before + Mathf.RoundToInt(health.MaxHealth * 0.03f),
            "보호막 우선 흡수와 흡수의 잔열 3% 회복");
        before = health.CurrentHealth;
        Damage(health, attacker, health.Shield + 10);
        Check(health.Shield == 0 && health.CurrentHealth == before - 10, "보호막 파괴 시 초과 피해와 회복 쿨타임");
        Check(Mathf.Approximately(player.SilverAugments.GetMovementMultiplier(runner.SimulationTime), 1.08f),
            "방패의 여운 피해 파괴 시 이동 보너스");
        await Wait(2.2f);
        health.GrantShield(expectedShield, 0.2f);
        await Wait(0.35f);
        Check(health.Shield == 0 && Mathf.Approximately(player.SilverAugments.GetMovementMultiplier(runner.SimulationTime), 1f),
            "보호막 자연 만료 시 파괴 보너스 미발동");
        ClearPlayers();
    }


    // 반사 연쇄 차단과 실제 사망 예고 및 범위 피해 검증
    private static async Task VerifyReflectionAndExplosion()
    {
        PlayerRoomState first = SpawnPlayer();
        PlayerRoomState second = SpawnPlayer();
        Choose(first, SilverAugmentCatalog.Id.ThornArmor);
        Choose(second, SilverAugmentCatalog.Id.ThornArmor);
        var firstHealth = first.GetComponent<WaitRoomPlayerHealth>();
        var secondHealth = second.GetComponent<WaitRoomPlayerHealth>();
        int firstBefore = firstHealth.CurrentHealth;
        int secondBefore = secondHealth.CurrentHealth;
        Damage(firstHealth, secondHealth, 100);
        Check(firstHealth.CurrentHealth == firstBefore - 100 && secondHealth.CurrentHealth == secondBefore - 10,
            "가시 갑옷 실제 체력 피해 10% 반사 및 재반사 차단");
        Choose(first, SilverAugmentCatalog.Id.FinalExplosion);
        PlayerRoomState far = SpawnPlayer();
        first.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        second.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right);
        far.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 8f);
        await Wait(0.15f);
        secondBefore = secondHealth.CurrentHealth;
        int farBefore = far.GetComponent<WaitRoomPlayerHealth>().CurrentHealth;
        int lethalDamage = firstHealth.CurrentHealth;
        Damage(firstHealth, secondHealth, lethalDamage);
        Check(firstHealth.IsDead && firstHealth.ExplosionRemaining > 0f, "최후의 폭발 사망 후 예고 예약");
        Check(secondHealth.CurrentHealth == secondBefore - Mathf.RoundToInt(lethalDamage * 0.1f),
            "치명타 직후 반사만 적용하고 폭발 지연");
        secondBefore = secondHealth.CurrentHealth;
        await Wait(0.85f);
        Check(secondBefore - secondHealth.CurrentHealth == Mathf.RoundToInt(firstHealth.MaxHealth * 0.5f),
            "최후의 폭발 예고 후 반경 내 최대 체력 50% 피해");
        Check(far.GetComponent<WaitRoomPlayerHealth>().CurrentHealth == farBefore, "폭발 반경 밖 대상 피해 없음");
        ClearPlayers();
    }


    // 골드 선택 레벨의 등급과 중복 제외 및 스킬 후보 차단 검증
    private static async Task VerifyGoldSelection()
    {
        PlayerRoomState player = SpawnPlayer();
        Choose(player, SilverAugmentCatalog.Id.SturdyFoundation);
        ChooseGold(player, GoldAugmentCatalog.Id.ReserveMagazine);
        SetProperty(player, "ConfirmedLevelIndex", 8);
        SetDead(player, true);

        // 9레벨의 골드 전용 후보와 미보유 및 구현 상태 확인
        for (int iteration = 0; iteration < 40; iteration++)
        {
            SetField(player, "rerollLevel", -1);

            for (int option = 1; option <= 3; option++)
            {
                int candidate = player.GetAugmentOption(9, option);
                Check(GoldAugmentCatalog.IsValid(candidate) && !player.HasAugment(candidate) && player.IsSelectableAugment(candidate),
                    "9레벨 골드 후보의 등급과 미보유 및 구현 상태 확인");
            }
        }

        ((int[])GetField(player, "rerollOptions"))[0] = (int)GoldAugmentCatalog.Id.ReserveMagazine;
        SetField(player, "lastAugmentSelectionFrame", -1);
        Check(!player.TrySelectAugment(9, 1), "기보유 골드 강제 후보 선택도 거절");

        foreach (GoldAugmentCatalog.Id id in new[] { GoldAugmentCatalog.Id.SkillBarrier,
            GoldAugmentCatalog.Id.SkillAmplification, GoldAugmentCatalog.Id.CrossAttack, GoldAugmentCatalog.Id.CombatCycle })
        {
            Check(!player.IsSelectableAugment((int)id), "스킬 미구현 후보 제외: " + id);
        }

        // 실제 선택창에서 골드 이름과 효과 및 선택 반영 확인
        ((int[])GetField(player, "rerollOptions"))[0] = (int)GoldAugmentCatalog.Id.LongRange;
        var canvasObject = new GameObject("Gold Verification Canvas", typeof(Canvas));
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var font = (TMP_FontAsset)GetField(player.GetComponent<WaitRoomPlayerHud>(), "nicknameFont");
        var view = new AugmentSelectionView(canvasObject.transform, session, font);
        view.Bind(player);
        await Wait(0.35f);
        bool goldLabel = false;

        foreach (TextMeshProUGUI label in canvasObject.GetComponentsInChildren<TextMeshProUGUI>())
        {
            goldLabel |= label.text.Contains("골드") && label.text.Contains("장거리 사격");
        }

        Check(goldLabel, "골드 카드 이름과 등급 표시");
        FindButton(canvasObject, "증강 1").onClick.Invoke();
        await Wait(0.3f);
        Check(player.HasGoldAugment(GoldAugmentCatalog.Id.LongRange), "실제 골드 카드 선택 반영");
        float range = (float)GetProperty(player.GetComponent<WaitRoomPlayerShooting>(), "AttackRange");
        Check(Mathf.Approximately(range, player.SelectedShape.Range + 2f), "장거리 사격 사거리 증가");
        view.Bind(null);
        UnityEngine.Object.Destroy(canvasObject);
        ClearPlayers();
    }


    // 영구 체력 성장과 실버 처치 회복 및 다탄 추가 피해 검증
    private static async Task VerifyGoldGrowthAndAttack()
    {
        PlayerRoomState source = SpawnPlayer();
        Choose(source, SilverAugmentCatalog.Id.SturdyFoundation);
        ChooseGold(source, GoldAugmentCatalog.Id.FeastGrowth);
        Choose(source, SilverAugmentCatalog.Id.HuntingReward);
        var health = source.GetComponent<WaitRoomPlayerHealth>();

        // 처치 성장 상한과 새 최대 체력 기준의 실버 회복 확인
        for (int kill = 1; kill <= 6; kill++)
        {
            var victim = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
            SetProperty(health, "CurrentHealth", health.MaxHealth / 2);
            int before = health.CurrentHealth;
            int beforeMax = health.MaxHealth;
            Damage(victim, health, victim.MaxHealth);
            int expectedMax = Mathf.RoundToInt(source.GetBaseMaxHealth() * (1.08f + Mathf.Min(kill, 5) * 0.05f));
            Check(source.FeastStacks == Mathf.Min(kill, 5) && health.MaxHealth == expectedMax, "포식 성장 중첩과 상한 " + kill);
            Check(health.CurrentHealth == before + expectedMax - beforeMax + Mathf.RoundToInt(expectedMax * 0.1f),
                "성장 후 최대 체력 기준 실버 처치 회복 " + kill);
            runner.Despawn(victim.Object);
        }

        ClearPlayers();
        // 사망 폭발과 포식 성장의 조합도 실제 사망 상태에서 확인
        source = SpawnPlayer();
        ChooseGold(source, GoldAugmentCatalog.Id.FeastGrowth);
        Choose(source, SilverAugmentCatalog.Id.FinalExplosion);
        ChooseGold(source, GoldAugmentCatalog.Id.FinishingBlow);
        var blastTarget = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        blastTarget.SetMaxHealth(100000);
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        blastTarget.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right);
        int blastDamage = Mathf.RoundToInt(source.GetComponent<WaitRoomPlayerHealth>().MaxHealth * 0.5f);
        SetProperty(blastTarget, "CurrentHealth", Mathf.CeilToInt(blastDamage * 1.1f));
        await Wait(0.15f);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        Damage(health, blastTarget, health.CurrentHealth);
        await Wait(0.85f);
        Check(health.IsDead && blastTarget.IsDead && source.FeastStacks == 1,
            "사망 폭발의 마무리 일격 증폭과 처치 후 포식 성장 영구 중첩");
        ClearPlayers();
        source = SpawnPlayer(1);
        ChooseGold(source, GoldAugmentCatalog.Id.HealthPower);
        ChooseGold(source, GoldAugmentCatalog.Id.AttackPreparation);
        Choose(source, SilverAugmentCatalog.Id.OpeningRound);
        ChooseGold(source, GoldAugmentCatalog.Id.FocusFire);
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        target.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(new Vector2(1.5f, 0f));
        await Wait(3.15f);
        int targetBefore = target.CurrentHealth;
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        shooting.enabled = false;
        await DriveShooting(shooting, 0.6f);
        int baseDamage = source.GetAttackDamage(source.SelectedShape.Damage);
        int flat = Mathf.RoundToInt(source.GetComponent<WaitRoomPlayerHealth>().MaxHealth * 0.05f);
        int expected = Mathf.RoundToInt(baseDamage * 1.45f) * 3 + flat;
        Check(targetBefore - target.CurrentHealth == expected,
            $"공격 준비+첫 탄 합산 및 체력 추가 피해 3탄 분배 actual={targetBefore - target.CurrentHealth}, expected={expected}");
        Check(Mathf.Approximately(source.GoldAugments.BeginNormalAttack(runner.SimulationTime).DamageBonus, 0f),
            "공격 준비 다음 공격 소비");
        Check(Mathf.Approximately(source.GoldAugments.BeginNormalAttack(runner.SimulationTime).FocusBonus, 0.05f),
            "점사 세 발 명중을 집중 사격 한 중첩으로 계산");

        // 다음 실제 점사에 이전 공격의 집중 배율을 동일하게 고정
        targetBefore = target.CurrentHealth;
        shooting.enabled = true;
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        shooting.enabled = false;
        await DriveShooting(shooting, 0.6f);
        expected = 0;

        for (int pellet = 0; pellet < 3; pellet++)
        {
            int share = flat / 3 + (pellet < flat % 3 ? 1 : 0);
            expected += Mathf.RoundToInt((baseDamage + share) * 1.05f);
        }

        Check(targetBefore - target.CurrentHealth == expected, "집중 사격의 다음 공격 실제 투사체 피해와 공격 내 배율 고정");
        ClearPlayers();
    }


    // 실버 보호막과 골드 증폭 및 회복 전환과 반격 검증
    private static async Task VerifyGoldProtection()
    {
        PlayerRoomState player = SpawnPlayer();
        ChooseGold(player, GoldAugmentCatalog.Id.EmergencyBarrier);
        ChooseGold(player, GoldAugmentCatalog.Id.ShieldAmplification);
        Choose(player, SilverAugmentCatalog.Id.AbsorptionEmber);
        Choose(player, SilverAugmentCatalog.Id.ShieldAfterglow);
        ChooseGold(player, GoldAugmentCatalog.Id.ShieldRetaliation);
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetProperty(health, "CurrentHealth", health.MaxHealth / 5);
        await Wait(0.15f);
        int emergency = Mathf.RoundToInt(Mathf.RoundToInt(health.MaxHealth * 0.4f) * 1.5f);
        Check(health.Shield == emergency, "위기 방벽과 보호막 증폭 조합");
        health.GrantShield(100, 0.2f);
        Check(health.Shield == emergency + 150, "서로 다른 보호막 출처 합산 및 실버 보호막 증폭");
        await Wait(0.35f);
        Check(health.Shield == emergency, "짧은 보호막 만료가 긴 보호막을 제거하지 않는 처리");
        int before = health.CurrentHealth;
        Damage(health, attacker, health.Shield + 10);
        Check(health.CurrentHealth == before - 10 + Mathf.RoundToInt(health.MaxHealth * 0.03f), "골드 보호막에 실버 흡수 회복 적용");
        Check(Mathf.Approximately(player.SilverAugments.GetMovementMultiplier(runner.SimulationTime), 1.08f),
            "골드 보호막 파괴에 실버 이동 보너스 적용");
        var modifiers = player.GoldAugments.BeginNormalAttack(runner.SimulationTime);
        Check(modifiers.FlatDamage == Mathf.RoundToInt(health.MaxHealth * 0.05f) &&
            player.GoldAugments.BeginNormalAttack(runner.SimulationTime).FlatDamage == 0, "방패 반격 한 공격 추가 피해 및 소비");
        ClearPlayers();

        player = SpawnPlayer();
        ChooseGold(player, GoldAugmentCatalog.Id.Overhealing);
        ChooseGold(player, GoldAugmentCatalog.Id.ShieldAmplification);
        Choose(player, SilverAugmentCatalog.Id.Recuperation);
        health = player.GetComponent<WaitRoomPlayerHealth>();
        health.GrantShield(100, 6f);
        health.Heal(200);
        Check(health.Shield == 300, "초과 회복 50% 전환과 보호막 50% 증폭");
        health.Heal(health.MaxHealth * 10);
        int cap = Mathf.RoundToInt(health.MaxHealth * 0.1f * 1.5f);
        Check(health.Shield == 150 + cap, "과잉 회복 보호막 출처별 상한");
        player.SilverAugments.RecordCombat(runner.SimulationTime);
        await Wait(4.2f);
        Check(health.Shield == 150, "과잉 회복 만료 후 다른 보호막 유지");
        await Wait(1.3f);
        Check(health.Shield > 150, "실버 재정비의 초과 회복도 보호막으로 전환");
        ClearPlayers();
    }


    // 게이지 확장과 부분 회복 및 추격과 마무리 검증
    private static async Task VerifyGoldAmmoAndPursuit()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseGold(source, GoldAugmentCatalog.Id.ReserveMagazine);
        ChooseGold(source, GoldAugmentCatalog.Id.EmergencyReload);
        Choose(source, SilverAugmentCatalog.Id.QuickReload);
        ChooseGold(source, GoldAugmentCatalog.Id.HuntingMomentum);
        var health = source.GetComponent<WaitRoomPlayerHealth>();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        Check(shooting.AmmoCapacity == 4 && shooting.AmmoCount == 4, "예비 탄창 최대 4칸과 추가 탄약 지급");
        SetProperty(shooting, "AmmoCount", 0);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        SetProperty(health, "CurrentHealth", health.MaxHealth / 5);
        await Wait(0.15f);
        Check(shooting.AmmoCount == 1, "긴급 장전 저체력 한 칸 회복");
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        Damage(target, health, target.MaxHealth);
        Invoke(shooting, "ReloadAmmo", Time.timeAsDouble);
        Check(Mathf.Abs((float)(double)GetField(shooting, "reloadDuration") - 2f / 1.5f) < 0.001f,
            "사냥의 기세와 실버 신속 장전 회복 속도 합산");
        Check(Mathf.Approximately(source.GoldAugments.GetMovementBonus(runner.SimulationTime), 0.1f), "사냥의 기세 이동 보너스");
        ClearPlayers();

        source = SpawnPlayer();
        ChooseGold(source, GoldAugmentCatalog.Id.ShieldBreaker);
        ChooseGold(source, GoldAugmentCatalog.Id.FinishingBlow);
        ChooseGold(source, GoldAugmentCatalog.Id.RelentlessPursuit);
        ChooseGold(source, GoldAugmentCatalog.Id.FocusFire);
        Choose(source, SilverAugmentCatalog.Id.PursuingSteps);
        health = source.GetComponent<WaitRoomPlayerHealth>();
        shooting = source.GetComponent<WaitRoomPlayerShooting>();
        target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        target.SetMaxHealth(100000);
        target.GrantShield(50, 10f);
        SetProperty(shooting, "AmmoCount", 2);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        int before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(target.Shield == 0 && before - target.CurrentHealth == 64, "방패 파쇄자 증폭을 보호막 구간에만 적용");
        Check(shooting.AmmoCount == 2 && shooting.ReloadProgress >= 0.49f, "보호막 파괴 보상 0.5칸 진행률 반영");
        shooting.RestoreAmmo(0.5f);
        Check(shooting.AmmoCount == 3, "부분 게이지 보상 누적 시 완충");
        Damage(target, health, 100);
        Damage(target, health, 100);
        Check(Mathf.Approximately(target.SlowMultiplier, 0.8f), "끈질긴 추격 세 번째 일반 공격 명중 둔화");
        Check(Mathf.Approximately(source.GoldAugments.BeginNormalAttack(runner.SimulationTime).FocusBonus, 0.15f),
            "집중 사격 공격 단위 중첩");
        Damage(target, health, 100);
        Damage(target, health, 100);
        Check(Mathf.Approximately(source.GoldAugments.BeginNormalAttack(runner.SimulationTime).FocusBonus, 0.2f),
            "집중 사격 20% 상한");
        await Wait(1.15f);
        Check(Mathf.Approximately(target.SlowMultiplier, 1f), "둔화 1초 만료와 6초 재사용 제한");

        // 실제 최대 체력에서 경계값을 계산해 정상 피해와 저체력 증폭을 구분
        Check(source.HasGoldAugment(GoldAugmentCatalog.Id.FinishingBlow), "마무리 일격 실제 보유 상태");
        int threshold = Mathf.FloorToInt(target.MaxHealth * SilverAugmentCatalog.LowHealthThreshold);
        SetProperty(target, "CurrentHealth", threshold + 1);
        before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(before - target.CurrentHealth == 100,
            $"마무리 일격 30% 초과에서 추가 피해 없음 actual={before - target.CurrentHealth}, max={target.MaxHealth}");
        SetProperty(target, "CurrentHealth", threshold);
        before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(before - target.CurrentHealth == 120,
            $"마무리 일격 30% 경계에서 피해 20% 증가 actual={before - target.CurrentHealth}, max={target.MaxHealth}");
        SetProperty(target, "CurrentHealth", threshold - 1);
        before = target.CurrentHealth;
        Damage(target, health, 100);
        Check(before - target.CurrentHealth == 120,
            $"마무리 일격 30% 미만에서 피해 20% 증가 actual={before - target.CurrentHealth}, max={target.MaxHealth}");
        ClearPlayers();
    }


    // 선택 후보에서 제외한 스킬 네 증강의 연동 함수 검증
    private static async Task VerifySkillHooks()
    {
        PlayerRoomState player = SpawnPlayer();
        var selected = (NetworkArray<int>)GetProperty(player, "SelectedAugments");
        selected.Set(1, (int)GoldAugmentCatalog.Id.SkillBarrier);
        selected.Set(2, (int)GoldAugmentCatalog.Id.SkillAmplification);
        selected.Set(3, (int)GoldAugmentCatalog.Id.CrossAttack);
        selected.Set(4, (int)GoldAugmentCatalog.Id.CombatCycle);
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        var shooting = player.GetComponent<WaitRoomPlayerShooting>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        Damage(target, health, 10);
        Check(player.GoldAugments.GetSkillDamage(100, runner.SimulationTime) == 170, "스킬 증폭과 교차 스킬 피해 연동");
        player.GoldAugments.OnSkillUsed();
        Check(player.GoldAugments.GetSkillDamage(100, runner.SimulationTime) == 150, "교차 스킬 강화 사용 소비");
        SetProperty(shooting, "AmmoCount", 1);
        SetField(shooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        int id = ++shotId;
        target.ApplyDamage(shooting.Id, id, target.DamageWindow, 10, runner.LocalPlayer, Vector2.zero,
            Vector2.right, id, isSkill: true);
        Check(health.Shield == Mathf.RoundToInt(health.MaxHealth * 0.2f) && shooting.AmmoCount == 2,
            $"승인된 스킬 명중의 스킬 방벽과 전투 순환 연동 shield={health.Shield}, ammo={shooting.AmmoCount}");
        Check(Mathf.Approximately(player.GoldAugments.BeginNormalAttack(runner.SimulationTime).DamageBonus, 0.2f),
            "스킬 명중의 교차 일반 공격 강화 연동");
        player.GoldAugments.OnSkillHit(id, runner.SimulationTime);
        Check(shooting.AmmoCount == 2, "같은 스킬 중복 명중의 게이지 보상 차단");
        await Wait(0.05f);
        ClearPlayers();
    }


    // 실제 프리팹을 생성하고 선택 및 자동 회복의 시험 조건 구성
    private static PlayerRoomState SpawnPlayer(int shape = 2)
    {
        // 기존 초기화와 스폰 콜백을 그대로 사용하는 오프라인 플레이어 생성
        NetworkObject instance = runner.Spawn(prefab, new Vector3(20f + Players.Count * 5f, 0f),
            onBeforeSpawned: (source, obj) => InitializePlayer(source, obj, shape));
        var player = instance.GetComponent<PlayerRoomState>();
        SetField(instance.GetComponent<WaitRoomPlayerHealth>(), "regeneratesHealth", false);
        Players.Add(player);
        return player;
    }


    // 저장된 메뉴 선택과 무관한 시험 도형 지정
    private static void InitializePlayer(NetworkRunner owner, NetworkObject instance, int shape)
    {
        // 기존 식별 초기화 뒤 스폰 전 도형만 교체
        var player = instance.GetComponent<PlayerRoomState>();
        player.Initialize(owner.LocalPlayer);
        SetProperty(player, "ShapeNumber", shape);
    }


    // 시나리오에 필요한 후보만 고정하고 실제 선택 검증 경로 사용
    private static void Choose(PlayerRoomState player, SilverAugmentCatalog.Id id)
    {
        // 실버 식별자와 표시 이름을 공통 선택 경로에 전달
        ChooseCandidate(player, (int)id, "시험 증강 선택: " + SilverAugmentCatalog.Get((int)id).Name);
    }


    // 시나리오의 골드 후보를 고정하고 실제 선택 검증 경로 사용
    private static void ChooseGold(PlayerRoomState player, GoldAugmentCatalog.Id id)
    {
        // 골드 식별자와 표시 이름을 공통 선택 경로에 전달
        ChooseCandidate(player, (int)id, "시험 골드 선택: " + GoldAugmentCatalog.Get((int)id).Name);
    }


    // 사망 중에만 허용되는 선택을 거친 뒤 시험 전투용 생존 상태 복구
    private static void ChooseCandidate(PlayerRoomState player, int candidate, string message)
    {
        // 장시간 성장 대신 레벨만 준비하고 보유 상태 변경은 선택 API에 위임
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        int missingHealth = health.MaxHealth - health.CurrentHealth;
        SetDead(player, true);
        int level = player.GetPendingAugmentLevel();

        while (level == 0)
        {
            int index = (int)GetProperty(player, "ConfirmedLevelIndex");
            SetProperty(player, "ConfirmedLevelIndex", index + 1);
            level = player.GetPendingAugmentLevel();
        }

        player.GetAugmentOption(level, 1);
        ((int[])GetField(player, "rerollOptions"))[0] = candidate;
        SetField(player, "lastAugmentSelectionFrame", -1);
        Check(player.TrySelectAugment(level, 1), message);
        player.RefreshMaxHealth();
        SetField(player, "lastAugmentSelectionFrame", -1);

        // 사망 중 늘어난 최대 체력을 기존 피해량 기준의 현재 체력에 반영
        SetDead(player, false);
        SetProperty(health, "CurrentHealth", Mathf.Max(1, health.MaxHealth - missingHealth));
    }


    // 피해와 부활 대기 없이 선택 시험에 필요한 사망 상태만 전환
    private static void SetDead(PlayerRoomState player, bool isDead)
    {
        // 비공개 생존 상태를 시험에서만 직접 지정
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        Type stateType = GetProperty(health, "State").GetType();
        SetProperty(health, "State", Enum.Parse(stateType, isDead ? "Dead" : "Alive"));
    }


    // 기존 피해 승인과 RPC 보상 경로로 시험 피해 전달
    private static void Damage(WaitRoomPlayerHealth target, WaitRoomPlayerHealth source, int amount)
    {
        // 고유 탄환과 공격 번호로 중복 방지 규칙 유지
        int id = ++shotId;
        target.ApplyDamage(source.GetComponent<WaitRoomPlayerShooting>().Id, id, target.DamageWindow,
            amount, runner.LocalPlayer, Vector2.zero, Vector2.right, id);
    }


    // 시나리오 간 플레이어와 진행 중 공격 정리
    private static void ClearPlayers()
    {
        // 다음 시험의 충돌 후보와 네트워크 상태 간섭 방지
        foreach (PlayerRoomState player in Players)
        {
            if (player != null && player.Object != null && player.Object.IsValid)
            {
                runner.Despawn(player.Object);
            }
        }

        Players.Clear();
    }


    // 선택창에서 활성 버튼 이름 조회
    private static Button FindButton(GameObject root, string name)
    {
        // 실제 생성된 선택 버튼만 사용
        foreach (Button button in root.GetComponentsInChildren<Button>())
        {
            if (button.name == name)
            {
                return button;
            }
        }

        throw new InvalidOperationException("선택 버튼 누락: " + name);
    }


    // Unity 프레임을 차단하지 않는 실시간 대기
    private static async Task Wait(float seconds)
    {
        // 플레이 모드가 계속 실행되는 동안 비동기 대기
        await Task.Delay(Mathf.CeilToInt(seconds * 1000f));
    }


    // 실제 틱 결과에 대한 제한 시간 대기
    private static async Task WaitUntil(Func<bool> condition, float timeout)
    {
        // Unity 프레임마다 갱신되는 조건을 짧은 간격으로 관찰
        double deadline = EditorApplication.timeSinceStartup + timeout;

        while (!condition())
        {
            if (EditorApplication.timeSinceStartup > deadline)
            {
                throw new TimeoutException("플레이 검증 조건 대기 시간 초과");
            }

            await Wait(0.05f);
        }
    }


    // 시험 결과 기록 및 실패 시 중단
    private static void Check(bool passed, string message)
    {
        // 미실행 결과를 통과로 기록하지 않는 즉시 판정
        if (!passed)
        {
            throw new InvalidOperationException(message);
        }

        Results.Add("PASS: " + message);
        Debug.Log("SILVER_VERIFY: " + message);
    }


    // 플레이 중 예외와 오류 로그 계수
    private static void CountErrors(string message, string stackTrace, LogType type)
    {
        // 정상 경고와 정보 로그는 검증 오류에서 제외
        if (type == LogType.Error || type == LogType.Exception || type == LogType.Assert)
        {
            errorCount++;
            Results.Add("ERROR: " + message);
        }
    }


    // 시험 설정을 위한 비공개 필드 조회
    private static object GetField(object target, string name)
    {
        // 제품 API를 늘리지 않는 시험 전용 접근
        return target.GetType().GetField(name, PrivateInstance).GetValue(target);
    }


    // 시험 설정을 위한 비공개 필드 변경
    private static void SetField(object target, string name, object value)
    {
        // 초기 상태와 결정적 후보만 시험에서 직접 설정
        target.GetType().GetField(name, PrivateInstance).SetValue(target, value);
    }


    // 시험 설정을 위한 비공개 프로퍼티 조회
    private static object GetProperty(object target, string name)
    {
        // 장시간 성장 준비에 필요한 레벨 상태 조회
        return target.GetType().GetProperty(name, PrivateInstance | BindingFlags.Public).GetValue(target);
    }


    // 시험 설정을 위한 비공개 프로퍼티 변경
    private static void SetProperty(object target, string name, object value)
    {
        // 제품 실행 경로에는 노출하지 않는 시험 조건 구성
        target.GetType().GetProperty(name, PrivateInstance | BindingFlags.Public).SetValue(target, value);
    }


    // 실제 공격 시작 함수에 대한 시험 입력 전달
    private static void Invoke(object target, string name, params object[] arguments)
    {
        // 기존 탄약 소비와 발사 및 명중 경로 재사용
        target.GetType().GetMethod(name, PrivateInstance).Invoke(target, arguments);
    }
}
#endif
