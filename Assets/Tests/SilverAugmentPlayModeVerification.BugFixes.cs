#if UNITY_EDITOR
using System.Collections;
using System.Threading.Tasks;
using Fusion;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 경기 경계의 카메라와 피해 식별자 및 지연 명중과 점사 회귀 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 관련 전투 경로만 실행할 배치 검증 상태
    private const string BugFixesOnlyKey = "SilverAugmentVerification.BugFixesOnly";
    private const string NetworkFixesKey = "SilverAugmentVerification.NetworkFixes";
    private const string NetworkPreviousSceneKey = "SilverAugmentVerification.NetworkPreviousScene";


    // 열린 에디터를 종료하지 않고 네트워크 전투 회귀 검증 실행
    [UnityEditor.MenuItem("Tools/Shape Ruckus/Verify Network Combat")]
    public static void RunNetworkCombat()
    {
        // 저장되지 않은 사용자 장면과 진행 중인 플레이 보호
        Scene current = SceneManager.GetActiveScene();

        if (UnityEditor.EditorApplication.isPlayingOrWillChangePlaymode || current.isDirty ||
            SceneManager.sceneCount != 1 || string.IsNullOrEmpty(current.path))
        {
            Debug.LogWarning("네트워크 검증 전 저장된 단일 장면과 편집 모드 필요");
            return;
        }

        UnityEditor.SessionState.SetString(NetworkPreviousSceneKey, current.path);
        UnityEditor.SessionState.SetBool(NetworkFixesKey, true);
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(
            UnityEditor.SceneManagement.NewSceneSetup.EmptyScene,
            UnityEditor.SceneManagement.NewSceneMode.Single);
        UnityEditor.SessionState.SetBool(PendingKey, true);
        UnityEditor.EditorApplication.EnterPlaymode();
    }


    // 버그 수정과 직접 영향받는 기존 동작의 배치 검증 진입점
    public static void RunBugFixes()
    {
        // 기존 프리팹과 Fusion 실행 환경을 공유하는 독립 검증 요청
        UnityEditor.SessionState.SetBool(BugFixesOnlyKey, true);
        Run();
    }


    // 실제 프리팹과 기존 공격 경로를 사용하는 버그 수정 검증
    private static async Task VerifyBugFixes()
    {
        // 카메라 수명과 전투 상태 변경을 독립 시나리오로 확인
        await VerifyAimCameraReplacement();
        VerifyDamageWindowReuse();
        VerifyBurstSnapshot();
        VerifyDelayedHitWindow();
    }


    // 비활성 카메라와 이전 씬의 캐시를 현재 카메라로 교체 검증
    private static async Task VerifyAimCameraReplacement()
    {
        PlayerRoomState player = SpawnPlayer();
        var shooting = player.GetComponent<WaitRoomPlayerShooting>();
        var oldCamera = new GameObject("Previous Aim Camera").AddComponent<Camera>();
        var currentCamera = new GameObject("Current Aim Camera").AddComponent<Camera>();
        Scene previousScene = SceneManager.CreateScene("Previous Aim Scene");

        try
        {
            // 다른 씬의 카메라를 캐시한 상태에서 현재 씬의 MainCamera 선택 확인
            SceneManager.MoveGameObjectToScene(oldCamera.gameObject, previousScene);
            currentCamera.tag = "MainCamera";
            SetField(shooting, "aimCamera", oldCamera);
            var pointerPosition = new Vector2(Screen.width * 0.75f, Screen.height * 0.5f);
            Invoke(shooting, "ReadPointerDirection", pointerPosition);
            Check((Camera)GetField(shooting, "aimCamera") == currentCamera, "이전 씬의 조준 카메라 교체");
            oldCamera.enabled = false;
            SetField(shooting, "aimCamera", oldCamera);
            Invoke(shooting, "ReadPointerDirection", pointerPosition);
            Check((Camera)GetField(shooting, "aimCamera") == currentCamera, "비활성 조준 카메라 교체");

            // 실제 경기 초기화에서 카메라 캐시 정리 확인
            player.ResetProgress(false);
            Check((Camera)GetField(shooting, "aimCamera") == null, "경기 초기화의 조준 카메라 캐시 제거");
        }
        finally
        {
            // 다음 검증에 카메라와 추가 씬이 남지 않도록 정리
            UnityEngine.Object.Destroy(currentCamera.gameObject);
            ClearPlayers();
            await SceneManager.UnloadSceneAsync(previousScene);
        }
    }


    // 재경기와 부활 구간에서 같은 피해 번호의 정상 승인 및 중복 거절 검증
    private static void VerifyDamageWindowReuse()
    {
        PlayerRoomState source = SpawnPlayer();
        PlayerRoomState victim = SpawnPlayer();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        var target = victim.GetComponent<WaitRoomPlayerHealth>();
        int id = -++shotId;
        int oldWindow = target.DamageWindow;
        target.ApplyDamage(shooting.Id, id, oldWindow, 10, runner.LocalPlayer, Vector2.zero, Vector2.right);
        victim.ResetProgress(false);
        Check(((ICollection)GetField(target, "hitOrder")).Count == 0, "재경기의 이전 피해 기록 제거");
        int before = target.CurrentHealth;
        target.ApplyDamage(shooting.Id, id, target.DamageWindow, 10, runner.LocalPlayer, Vector2.zero, Vector2.right);
        Check(target.CurrentHealth == before - 10, "재경기에서 재사용한 추가 피해 번호 승인");

        // 부활 뒤 늦게 도착한 이전 구간의 동일 번호가 현재 명중을 막지 않는지 확인
        oldWindow = target.DamageWindow;
        SetProperty(target, "DamageWindow", oldWindow + 1);
        before = target.CurrentHealth;
        target.ApplyDamage(shooting.Id, id, oldWindow, 10, runner.LocalPlayer, Vector2.zero, Vector2.right);
        target.ApplyDamage(shooting.Id, id, target.DamageWindow, 10, runner.LocalPlayer, Vector2.zero, Vector2.right);
        target.ApplyDamage(shooting.Id, id, target.DamageWindow, 10, runner.LocalPlayer, Vector2.zero, Vector2.right);
        Check(target.CurrentHealth == before - 10, "생존 구간별 피해 구분과 같은 구간의 중복 차단");

        // 전투를 떠난 발신자의 늦은 일반 피해 요청 거절 확인
        SetProperty(source, "IsInGame", (NetworkBool)true);
        before = target.CurrentHealth;
        Invoke(shooting, "RPC_Hit", ++shotId, shotId, target.Id, target.DamageWindow, 10,
            Vector2.zero, Vector2.right, false, (Vector2)target.transform.position, default(RpcInfo));
        Check(target.CurrentHealth == before, "전투 비활성 발신자의 지연 일반 피해 차단");
        ClearPlayers();
    }


    // 점사 중 증강 선택이 이미 예약된 탄환의 능력치를 바꾸지 않는지 검증
    private static void VerifyBurstSnapshot()
    {
        PlayerRoomState source = SpawnPlayer(true, 3);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        float range = source.SelectedStartingAugment.Range;
        float speed = source.SelectedStartingAugment.BulletSpeed;
        double now = Time.timeAsDouble;
        Invoke(shooting, "TryStartBurst", now, Vector2.right);

        // 첫 탄 이후 실제 선택 API로 사거리와 투사체 속도 변경
        ChooseGold(source, GoldAugmentCatalog.Id.LongRange);
        Choose(source, SilverAugmentCatalog.Id.SteadyAim);
        Invoke(shooting, "AdvanceBurst", now + 1.0);
        var bullets = (IList)GetField(shooting, "bullets");
        Check(bullets.Count == 5, "증강 선택 뒤 기존 속사포 점사 다섯 발 완료");

        foreach (object bullet in bullets)
        {
            // 실제 생성된 모든 탄환의 이동 상태를 발사 시작 시점과 비교
            var type = bullet.GetType();
            Check(Mathf.Approximately((float)type.GetField("Speed").GetValue(bullet), speed) &&
                Mathf.Approximately((float)type.GetField("RemainingDistance").GetValue(bullet), range),
                "점사 중 증강 선택에도 탄속과 사거리 유지");
        }

        ClearPlayers();
    }


    // 부활 이후 도착한 명중 보상이 새 생명에 추가 피해나 둔화를 주지 않는지 검증
    private static void VerifyDelayedHitWindow()
    {
        PlayerRoomState source = SpawnPlayer();
        ChooseGold(source, GoldAugmentCatalog.Id.RelentlessPursuit);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.GiantStrike);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        var target = SpawnPlayer().GetComponent<WaitRoomPlayerHealth>();
        int window = target.DamageWindow;

        // 발사 기록을 가진 두 번의 정상 명중으로 세 번째 후속 효과 준비
        DiamondHit(target, source, 1);
        DiamondHit(target, source, 1);
        SetProperty(target, "DamageWindow", window + 1);
        int before = target.CurrentHealth;
        int attack = ++shotId;
        source.DiamondAugments.BeginNormalAttack(attack, shooting.AmmoCount, shooting.AmmoCapacity,
            false, runner.SimulationTime);
        Invoke(target, "RPC_PlayerHit", shooting.Id, attack, false, true, false, false, 1, false, false, 1, window,
            runner.LocalPlayer);
        Check(target.CurrentHealth == before && Mathf.Approximately(target.SlowMultiplier, 1f),
            "지연된 명중의 거인의 일격과 끈질긴 추격이 새 생명에 적용되지 않음");
        ClearPlayers();
    }


    // 공격 제한 직전 입력의 단일 소비와 만료 및 취소 검증
    private static void VerifyBufferedAttackInput(PlayerRoomState source)
    {
        // 실제 프리팹의 입력 보관부터 첫 발 생성까지 같은 경로 사용
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        double now = Time.timeAsDouble;
        SetField(shooting, "nextBurstTime", now + 0.05);
        Invoke(shooting, "BufferShot", now, Vector2.right);
        Invoke(shooting, "ConsumeBufferedShot", now);
        Check((int)GetField(shooting, "attackId") == 0, "입력 보관 중 공격 간격 유지");
        Invoke(shooting, "ConsumeBufferedShot", now + 0.06);
        Invoke(shooting, "ConsumeBufferedShot", now + 0.07);
        Check((int)GetField(shooting, "attackId") == 1 && shooting.AmmoCount == shooting.AmmoCapacity - 1,
            "공격 제한 해제 직후 보관 입력 한 번만 발사");

        // 오래된 입력과 조작 취소 입력은 나중에 발사되지 않는지 확인
        shooting.ResetForMatch();
        Invoke(shooting, "BufferShot", now, Vector2.up);
        Invoke(shooting, "ConsumeBufferedShot", now + 0.16);
        Check((int)GetField(shooting, "attackId") == 1, "만료된 공격 입력의 뒤늦은 발사 차단");
        Invoke(shooting, "BufferShot", now, Vector2.up);
        Invoke(shooting, "ClearAimInput");
        Invoke(shooting, "ConsumeBufferedShot", now);
        Check((int)GetField(shooting, "attackId") == 1, "취소된 공격 입력의 재발사 차단");
        shooting.ResetForMatch();
    }


    // 초기화 실패 후 실제 Runner 종료와 안내 상태 복구 검증
    private static async Task VerifyInitializationRecovery()
    {
        const string ExpectedError = "검증용 GamePlay 초기화 실패";
        int expectedErrors = 0;
        Application.LogCallback capture = (message, stack, type) =>
        {
            // 의도적으로 발생시킨 실패 로그만 구분하고 다른 오류는 계속 계측
            if (message == ExpectedError && type == UnityEngine.LogType.Error)
            {
                expectedErrors++;
            }
            else
            {
                CountErrors(message, stack, type);
            }
        };
        Application.logMessageReceived -= CountErrors;
        Application.logMessageReceived += capture;

        try
        {
            // 화면 로드와 분리하여 연결 종료 및 재접속 안내 복구 경계 확인
            SetProperty(session, "CurrentScreen", SharedSession.Screen.Start);
            Invoke(session, "RecoverGameInitialization", runner, ExpectedError);
            await WaitUntil(() => !session.IsBusy && !runner.IsRunning, 10f);
            Check(expectedErrors == 1 && GetField(session, "runner") == null &&
                session.CurrentScreen == SharedSession.Screen.Start && session.Status.Contains("다시 연결"),
                "게임 초기화 실패 시 Runner 종료와 재접속 안내 및 입력 잠금 해제");
        }
        finally
        {
            // 다음 실행에 시험 로그 필터가 남지 않도록 원래 구독 복원
            Application.logMessageReceived -= capture;
            Application.logMessageReceived += CountErrors;
        }
    }
}
#endif
