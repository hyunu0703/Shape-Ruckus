#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Fusion;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.UI;
using LogType = UnityEngine.LogType;

/// <summary>
/// 실제 플레이어 프리팹과 오프라인 Fusion 틱으로 도형별 증강 통합 검증
/// </summary>
public static partial class AugmentPlayModeVerification
{
    // 배치 실행과 도메인 재로드 사이 검증 수명 보관
    private const string PendingKey = "AugmentVerification.Pending";
    private const string ExitKey = "AugmentVerification.Exit";
    private const string ResultPath = "Logs/AugmentVerification.txt";
    private const string PrefabPath = "Assets/Prefabs/WaitRoomPlayer.prefab";
    private const string CardLibraryPath = "Assets/Settings/AugmentCardLibrary.asset";
    private const BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<string> Results = new();
    private static readonly List<PlayerRoomState> Players = new();
    private static NetworkRunner runner;
    private static NetworkObject prefab;
    private static AugmentCardLibrary cardLibrary;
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
            throw new InvalidOperationException("배치 모드에서 실행할 증강 통합 검증");
        }

        EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        SessionState.SetBool(PendingKey, true);
        EditorApplication.EnterPlaymode();
    }


    // 플레이 진입 시 검증 시작 및 종료 코드 전달
    private static void OnPlayModeChanged(PlayModeStateChange state)
    {
        // 요청된 실행만 자동 진행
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
        // 에디터 시작 지연 작업이 끝난 뒤 게임 오류 계측 시작
        await Wait(0.5f);
        int exitCode = 1;
        Application.logMessageReceived += CountErrors;

        try
        {
            await StartRunner();

            if (SessionState.GetBool(MobilePendingKey, false))
            {
                await VerifyMobileControls();
            }
            else if (SessionState.GetBool(SharedOnlyKey, false) || SessionState.GetBool(NetworkFixesKey, false))
            {
                await VerifyBugFixes();
                await VerifySharedInputAudit();
            }
            else
            {
                await VerifyBugFixes();
                await VerifyAppearanceRules();
                await VerifySelectionView();
                await VerifyDeathSelection();
                await VerifyShieldOverlay();
                await VerifyLimits();
                await VerifyBasicEffects();
                await VerifyCircleEffects();
                await VerifyTriangleEffects();
                await VerifySquareEffects();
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
                SessionState.GetBool(SharedOnlyKey, false) ? "Logs/AugmentSharedVerification.txt" : ResultPath;
            File.WriteAllLines(resultPath, Results, new System.Text.UTF8Encoding(false));

            if (SessionState.GetBool(MobilePendingKey, false))
            {
                EditorPrefs.SetBool("ShapeRuckus.MobileControlsQA", SessionState.GetBool(MobilePreviousSettingKey, false));
                SessionState.SetBool(MobilePendingKey, false);
            }

            SessionState.SetBool(SharedOnlyKey, false);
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
        cardLibrary = AssetDatabase.LoadAssetAtPath<AugmentCardLibrary>(CardLibraryPath);
        Check(cardLibrary != null && cardLibrary.Validate(), "증강 카드 디자인 전체 등록");
        var sessionObject = new GameObject("Augment Verification Session");
        sessionObject.SetActive(false);
        session = sessionObject.AddComponent<SharedSession>();
        SetField(session, "playerPrefab", prefab.GetComponent<PlayerRoomState>());
        sessionObject.SetActive(true);
        SetProperty(session, "CurrentScreen", SharedSession.Screen.Room);
        runner = new GameObject("Augment Verification Runner").AddComponent<NetworkRunner>();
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


    // 생존 중 누적된 증강의 사망 시 연속 선택과 선택 전 부활 차단 검증
    private static async Task VerifyDeathSelection()
    {
        // 실제 피해와 부활 타이머로 사망 구간을 구성하고 실제 선택창 연결
        PlayerRoomState player = SpawnPlayer();
        var health = player.GetComponent<WaitRoomPlayerHealth>();
        var attacker = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        SetField(health, "respawnPoint", attacker.transform);
        var canvasObject = new GameObject("Death Verification Canvas", typeof(Canvas));
        var view = new AugmentSelectionView(canvasObject.transform, session, cardLibrary);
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

        // 부활 대기 시간 5초가 지나도 미선택 증강이 남으면 사망과 선택창 유지
        SetProperty(player, "ConfirmedLevelIndex", 14);
        Damage(health, attacker, health.CurrentHealth);
        await WaitUntil(() => overlay.activeSelf, 1f);
        Check(health.RespawnSeconds > 0, "대기 시간 중 부활 숫자 표시");
        await Wait(7f);
        Check(health.IsDead && overlay.activeSelf && player.GetPendingAugmentLevel() == 12 && health.RespawnSeconds == 0,
            "5초 경과 후 미선택 시 사망과 증강창 유지 및 부활 숫자 숨김");

        // 누적 증강 중 하나만 선택하면 부활하지 않고 모두 선택한 직후 부활
        FindButton(canvasObject, "증강 1").onClick.Invoke();
        await WaitUntil(() => player.GetPendingAugmentLevel() == 15, 1f);
        await Wait(0.5f);
        Check(health.IsDead && overlay.activeSelf, "남은 누적 증강 선택 전 사망 유지");
        FindButton(canvasObject, "증강 1").onClick.Invoke();
        await WaitUntil(() => !health.IsDead, 1f);
        await WaitUntil(() => !overlay.activeSelf, 1f);
        Check(player.GetPendingAugmentLevel() == 0 && health.CurrentHealth == health.MaxHealth && !player.BlocksCombatInput,
            "모든 증강 선택 직후 부활과 조작 복구");
        view.Bind(null);
        UnityEngine.Object.Destroy(canvasObject);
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
        health.GrantShield(500, 10f, WaitRoomPlayerHealth.ShieldSource.Cyclic);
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
        health.GrantShield(1500, 10f, WaitRoomPlayerHealth.ShieldSource.Cyclic);
        Invoke(hud, "LateUpdate");
        Check(Mathf.Approximately(shield.transform.localScale.x, fullWidth) &&
            Mathf.Approximately(shield.transform.localPosition.x, 0f), "최대 체력 초과 보호막 표시 너비 제한");
        Damage(health, attacker, 1000);
        Check(health.Shield == 500 && health.CurrentHealth == 750, "표시 너비와 무관하게 실제 보호막 전량 흡수");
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


    // 실제 선택 API를 거치지 않고 효과 시험에 필요한 보유 상태만 구성
    private static void Own(PlayerRoomState player, params AugmentCatalog.Id[] ids)
    {
        // 등장 규칙 검증과 분리된 시험에서 빈 슬롯에 직접 보관
        var selected = (NetworkArray<int>)GetProperty(player, "SelectedAugments");

        foreach (AugmentCatalog.Id id in ids)
        {
            for (int slot = 0; slot < selected.Length; slot++)
            {
                if (selected[slot] == 0)
                {
                    selected.Set(slot, (int)id);
                    break;
                }
            }

            player.Augments.OnSelected(id, runner.SimulationTime);
        }
    }


    // 원점의 발사자와 오른쪽 피격 대상 배치
    private static void PositionPair(PlayerRoomState source, WaitRoomPlayerHealth target, float distance)
    {
        // 실제 네트워크 위치와 피격 범위로 거리 준비
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        target.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * distance);
    }


    // 오프라인 시험의 실제 공격을 발사하고 탄환 처리 진행
    private static async Task FireAndDrive(WaitRoomPlayerShooting shooting)
    {
        // Shared 전용 로컬 입력 분기를 시험 어댑터로 보완
        shooting.enabled = true;
        Invoke(shooting, "TryStartBurst", Time.timeAsDouble, Vector2.right);
        shooting.enabled = false;
        await DriveShooting(shooting, 0.65f);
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

        // 사망 드랍 경험치가 다음 시험의 레벨과 체력을 바꾸지 않도록 제거
        var boxes = new List<ExperienceBox>();
        runner.GetAllBehaviours(boxes);

        foreach (ExperienceBox box in boxes)
        {
            runner.Despawn(box.Object);
        }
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
        Debug.Log("AUGMENT_VERIFY: " + message);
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
