#if UNITY_EDITOR
using System.Threading.Tasks;
using Fusion;
using UnityEditor;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 실제 대기실과 게임 씬에서 모바일 멀티터치 및 공격 조이스틱 통합 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 모바일 검증 요청과 기존 QA 모드 복구값
    private const string MobilePendingKey = "MobileControlsVerification.Pending";
    private const string MobilePreviousSettingKey = "MobileControlsVerification.PreviousSetting";
    private const string MobilePreviousSceneKey = "MobileControlsVerification.PreviousScene";


    // 기존 오프라인 Fusion 환경을 사용하는 모바일 검증 진입점
    [MenuItem("Tools/Shape Ruckus/Verify Mobile Game Loop")]
    public static void RunMobile()
    {
        // 편집 중인 씬과 실행 상태를 보호하고 종료 시 복구할 경로 보관
        Scene current = SceneManager.GetActiveScene();

        if (!Application.isBatchMode && (EditorApplication.isPlayingOrWillChangePlaymode ||
            current.isDirty || SceneManager.sceneCount != 1 || string.IsNullOrEmpty(current.path)))
        {
            Debug.LogWarning("모바일 검증 전 저장된 단일 장면과 편집 모드 필요");
            return;
        }

        SessionState.SetString(MobilePreviousSceneKey, Application.isBatchMode ? "" : current.path);

        // 사용자 설정을 보관한 뒤 자동 터치 UI 생성 경로 선택
        SessionState.SetBool(MobilePreviousSettingKey, EditorPrefs.GetBool("ShapeRuckus.MobileControlsQA", false));
        EditorPrefs.SetBool("ShapeRuckus.MobileControlsQA", true);
        SessionState.SetBool(MobilePendingKey, true);
        if (Application.isBatchMode)
        {
            Run();
            return;
        }

        // 열린 에디터에서는 별도 빈 씬으로 검증하고 원본 씬 저장 방지
        UnityEditor.SceneManagement.EditorSceneManager.NewScene(
            UnityEditor.SceneManagement.NewSceneSetup.EmptyScene, UnityEditor.SceneManagement.NewSceneMode.Single);
        SessionState.SetBool(PendingKey, true);
        EditorApplication.EnterPlaymode();
    }


    // 실제 입력 이벤트로 이동과 조준 및 발사와 경기 전환 검증
    private static async Task VerifyMobileControls()
    {
        // 배치 실행의 비활성 창에서도 동적 입력 이벤트 처리 허용
        InputSettings.BackgroundBehavior previousBackground = InputSystem.settings.backgroundBehavior;
        InputSettings.EditorInputBehaviorInPlayMode previousEditorInput = InputSystem.settings.editorInputBehaviorInPlayMode;
        InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
        InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
        Touchscreen touchscreen = InputSystem.AddDevice<Touchscreen>();

        try
        {
            // 빌드에 등록된 대기실의 실제 UI와 카메라 및 방 상태 사용
            await runner.LoadScene(SceneRef.FromIndex(SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/WaitRoom.unity")), LoadSceneMode.Additive);
            SceneManager.SetActiveScene(SceneManager.GetSceneByPath("Assets/Scenes/WaitRoom.unity"));
            PlayerRoomState source = SpawnPlayer();
            runner.SetPlayerObject(runner.LocalPlayer, source.Object);
            var shooting = source.GetComponent<WaitRoomPlayerShooting>();
            var movement = source.GetComponent<WaitRoomPlayerMovement>();
            var controls = source.GetComponent<WaitRoomTouchControls>();
            Check(controls != null, "QA 모드의 로컬 플레이어에 모바일 조작 자동 연결");
            await Wait(0.3f);
            Check(((GameObject)GetField(controls, "overlay")).activeSelf, "대기실에서 모바일 조작 UI 표시");
            RectTransform moveArea = (RectTransform)GetField(controls, "stickArea");
            RectTransform attackArea = (RectTransform)GetField(controls, "attackArea");
            var handle = ((Image)GetField(controls, "attackVisual")).rectTransform;
            Vector2 moveCenter = MobilePoint(moveArea, Vector2.zero);
            Vector2 attackCenter = MobilePoint(attackArea, Vector2.zero);
            Vector2 diagonal = MobilePoint(attackArea, new Vector2(80f, 80f));
            Vector3 beforeMove = source.transform.position;

            // 이동 손가락을 누른 채 별도 손가락으로 공격 조준
            await SendMobileTouch(touchscreen, 1, UnityEngine.InputSystem.TouchPhase.Began, moveCenter);
            await SendMobileTouch(touchscreen, 1, UnityEngine.InputSystem.TouchPhase.Moved, MobilePoint(moveArea, Vector2.right * 35f));
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Began, attackCenter);
            Check(controls.AimPreviewDirection == Vector2.zero, "공격을 누르기만 한 상태에서 이전 사거리 표시 없음");
            int ammo = shooting.AmmoCount;
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Moved, diagonal);
            Check(Vector2.Dot(controls.AimPreviewDirection, Vector2.one.normalized) > 0.99f &&
                Mathf.Abs(handle.anchoredPosition.magnitude - 57f) < 0.1f, "공격 손잡이 최대 이동 제한과 대각선 조준 방향 일치");
            var previews = (System.Collections.Generic.List<SpriteRenderer>)GetField(shooting, "aimPreviews");
            Check(previews.Count > 0 && previews[0].enabled && shooting.AmmoCount == ammo,
                "드래그 중 실제 사거리 표시와 발사 전 탄약 유지");
            Check(source.transform.position.x > beforeMove.x + 0.1f, "이동과 공격 조준의 동시 멀티터치 처리");
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Ended, diagonal);
            Check(shooting.AmmoCount == ammo - 1 &&
                Vector2.Dot((Vector2)GetField(shooting, "burstDirection"), Vector2.one.normalized) > 0.99f,
                "공격 손가락을 뗀 시점에 표시한 방향으로 한 번 발사");
            Check(controls.AimPreviewDirection == Vector2.zero && handle.anchoredPosition == Vector2.zero,
                "발사 직후 사거리와 조이스틱 손잡이 초기화");
            await SendMobileTouch(touchscreen, 1, UnityEngine.InputSystem.TouchPhase.Ended, moveCenter);
            await Wait(0.2f);
            Check((Vector2)GetField(movement, "touchMoveInput") == Vector2.zero, "이동 손가락 해제 후 이동 입력 제거");

            // 원점 복귀와 운영체제 터치 취소는 발사 없이 조준 종료
            await Wait(0.5f);
            ammo = shooting.AmmoCount;
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Began, attackCenter);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Moved, diagonal);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Moved, attackCenter);
            Check(controls.AimPreviewDirection == Vector2.zero, "중앙 복귀 시 사거리 표시 숨김");
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Ended, attackCenter);
            Check(shooting.AmmoCount == ammo, "중앙으로 돌아온 드래그의 발사 취소");
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Began, attackCenter);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Moved, diagonal);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Canceled, diagonal);
            Check(shooting.AmmoCount == ammo && handle.anchoredPosition == Vector2.zero,
                "취소된 터치에서 발사 차단과 손잡이 복구");

            // 실제 GamePlay 로드 후 기존 플레이어와 입력 UI의 수명 유지
            RoomGameState room = session.RoomState;
            Check(room != null, "대기실의 네트워크 방 상태 연결");
            SetProperty(room, "IsStarting", (NetworkBool)true);
            SetProperty(room, "MatchTimer", TickTimer.CreateFromSeconds(runner, 60f));
            await runner.LoadScene(SceneRef.FromIndex(SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/GamePlay.unity")), LoadSceneMode.Additive);
            session.OnSceneLoadDone(runner);
            await Wait(0.3f);
            Check(session.CurrentScreen == SharedSession.Screen.Game && session.CurrentMap != null &&
                source.GetComponent<WaitRoomTouchControls>() == controls, "대기실에서 경기 진입 시 모바일 조작 유지");
            Check(source.TrySelectAugment(1, 4), "경기 시작 직업 선택으로 전투 입력 해제");
            SetField(source, "lastAugmentSelectionFrame", -1);
            await Wait(0.3f);
            Check(shooting.CanAim && ((GameObject)GetField(controls, "overlay")).activeSelf,
                "실제 GamePlay 경기에서 모바일 이동과 공격 사용 가능");
            attackCenter = MobilePoint(attackArea, Vector2.zero);
            Vector2 right = MobilePoint(attackArea, Vector2.right * 80f);
            ammo = shooting.AmmoCount;
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Began, attackCenter);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Moved, right);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Ended, right);
            Check(shooting.AmmoCount == ammo - 1, "경기 진입 뒤 드래그 해제로 실제 공격 발사");

            // 선택창 잠금 도중 입력 초기화와 이후 마우스 기반 QA 입력 확인
            await Wait(0.6f);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Began, attackCenter);
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Moved, right);
            SetField(session, "isBusy", true);
            await Wait(0.15f);
            Check(controls.AimPreviewDirection == Vector2.zero && !((GameObject)GetField(controls, "overlay")).activeSelf,
                "입력 잠금 시 사거리와 조이스틱 점유 제거");
            await SendMobileTouch(touchscreen, 2, UnityEngine.InputSystem.TouchPhase.Ended, right);
            SetField(session, "isBusy", false);
            await Wait(0.2f);
            var mouse = InputSystem.AddDevice<Mouse>();

            try
            {
                // 터치 시뮬레이터를 거치는 실제 에디터 마우스 드래그
                ammo = shooting.AmmoCount;
                InputSystem.QueueStateEvent(mouse, new MouseState { position = attackCenter, buttons = 1 });
                await Wait(0.1f);
                InputSystem.QueueStateEvent(mouse, new MouseState { position = right, buttons = 1 });
                await Wait(0.1f);
                Check(controls.AimPreviewDirection.x > 0.99f, "에디터 마우스 드래그의 터치 조준 변환");
                InputSystem.QueueStateEvent(mouse, new MouseState { position = right });
                await Wait(0.1f);
                Check(shooting.AmmoCount == ammo - 1, "에디터 QA 마우스 해제 시 중복 없이 한 번 발사");
            }
            finally
            {
                // 시험에서 추가한 마우스만 제거
                InputSystem.RemoveDevice(mouse);
            }
        }
        finally
        {
            // 사용자 입력 설정과 임시 터치 장치 복구
            InputSystem.RemoveDevice(touchscreen);
            InputSystem.settings.backgroundBehavior = previousBackground;
            InputSystem.settings.editorInputBehaviorInPlayMode = previousEditorInput;
        }
    }


    // 캔버스 기준 조이스틱 변위를 실제 화면 터치 좌표로 변환
    private static Vector2 MobilePoint(RectTransform area, Vector2 offset)
    {
        // 해상도와 CanvasScaler가 적용된 UI 위치 사용
        return RectTransformUtility.WorldToScreenPoint(null, area.TransformPoint(offset));
    }


    // 실제 Input System 갱신 프레임에 단일 손가락 상태 전달
    private static async Task SendMobileTouch(Touchscreen touchscreen, int fingerId,
        UnityEngine.InputSystem.TouchPhase phase, Vector2 position)
    {
        // 두 손가락을 서로 다른 식별자로 유지해 멀티터치 경로 실행
        InputSystem.QueueStateEvent(touchscreen, new TouchState { touchId = fingerId, phase = phase, position = position });
        await Wait(0.08f);
    }
}
#endif
