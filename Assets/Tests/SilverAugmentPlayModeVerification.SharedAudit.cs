#if UNITY_EDITOR
using System;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// 비공개 Shared 두 클라이언트와 실제 입력 경로의 증강 통합 검증
/// </summary>
public static partial class SilverAugmentPlayModeVerification
{
    // 외부 연결 검증의 제한 시간과 렌더 제외 레이어
    private const int SharedJoinTimeout = 15000;
    private const int HiddenPeerLayer = 31;
    private const string SharedOnlyKey = "SilverAugmentVerification.SharedOnly";


    // 외부 연결과 실제 입력 경로만 독립적으로 재검증
    public static void RunSharedAudit()
    {
        // 이미 통과한 오프라인 시간 검증을 외부 연결 문제로 반복하지 않는 실행 경계
        UnityEditor.SessionState.SetBool(SharedOnlyKey, true);
        RunAudit();
    }


    // 두 상태 권한 사이의 실제 UI와 키보드 및 마우스 전투 검증
    private static async Task VerifySharedInputAudit()
    {
        // 기존 오프라인 Runner와 별개인 비공개 세션 준비
        ClearPlayers();
        await runner.Shutdown();
        UnityEngine.Object.Destroy(runner.gameObject);
        await Wait(0.2f);
        NetworkRunner first = null;
        NetworkRunner second = null;
        PlayerRoomState source = null;
        PlayerRoomState victim = null;
        GameObject cameraObject = null;
        GameObject canvasObject = null;
        GameObject eventObject = null;
        Keyboard keyboard = null;
        Mouse mouse = null;
        var background = InputSystem.settings.backgroundBehavior;
        var editorInput = InputSystem.settings.editorInputBehaviorInPlayMode;

        try
        {
            // 부팅 단계의 외부 연결 오류를 실제 게임 실행 오류와 구분
            Application.logMessageReceived -= CountErrors;
            bool connected;

            try
            {
                var config = NetworkProjectConfig.Deserialize(NetworkProjectConfig.Serialize(NetworkProjectConfig.Global));
                // 직렬화 대상이 아닌 로드된 프리팹 표를 원본 설정과 공유
                var prefabTable = typeof(NetworkProjectConfig).GetField("PrefabTable", PrivateInstance | System.Reflection.BindingFlags.Public);
                prefabTable.SetValue(config, prefabTable.GetValue(NetworkProjectConfig.Global));
                config.PeerMode = NetworkProjectConfig.PeerModes.Multiple;
                string room = "Codex-Augment-QA-" + Guid.NewGuid().ToString("N");
                first = new GameObject("Shared Audit A").AddComponent<NetworkRunner>();
                second = new GameObject("Shared Audit B").AddComponent<NetworkRunner>();
                connected = await JoinAuditPeer(first, config, room, true) && await JoinAuditPeer(second, config, room, false);
            }
            catch (Exception exception)
            {
                // 외부 서비스와 초기화 실패는 통과로 기록하지 않는 명시적 제한
                Results.Add("UNVERIFIED: Shared 연결 준비 실패 " + exception.GetType().Name + ": " + exception.Message);
                connected = false;
            }
            finally
            {
                Application.logMessageReceived += CountErrors;
            }

            if (!connected)
            {
                return;
            }

            Check(first.LocalPlayer != second.LocalPlayer, "실제 Shared 두 클라이언트의 서로 다른 상태 권한");
            await WaitUntil(() => !first.SceneManager.IsBusy && !second.SceneManager.IsBusy, 10f);
            DisableLoadedAuditViews(first);
            DisableLoadedAuditViews(second);
            runner = first;
            SetField(session, "runner", first);
            SetProperty(session, "CurrentScreen", SharedSession.Screen.Room);
            Application.runInBackground = true;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;

            if (UnityEditor.SessionState.GetBool(NetworkFixesKey, false))
            {
                // 네트워크 수정 검증은 포인터 장치 대신 실제 발사와 권한 승인 경로에 집중
                await VerifySharedOffensiveSilver(first, second);
                await VerifySharedDelayedFeedback(first, second);
                return;
            }

            keyboard = InputSystem.AddDevice<Keyboard>();
            mouse = InputSystem.AddDevice<Mouse>();
            keyboard.MakeCurrent();
            mouse.MakeCurrent();
            cameraObject = new GameObject("Shared Audit Camera", typeof(Camera), typeof(AudioListener));
            cameraObject.tag = "MainCamera";
            var camera = cameraObject.GetComponent<Camera>();
            camera.orthographic = true;
            camera.orthographicSize = 6f;
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.10f, 0.13f, 0.18f);
            camera.cullingMask = ~(1 << HiddenPeerLayer);
            camera.transform.position = new Vector3(0f, 0f, -10f);
            source = await SpawnSharedPlayer(first, Vector2.zero);
            victim = await SpawnSharedPlayer(second, Vector2.right * 3f, 3);
            await WaitUntil(() => first.TryFindBehaviour(victim.Id, out PlayerRoomState remote) &&
                second.TryFindBehaviour(source.Id, out PlayerRoomState other), 5f);
            first.TryFindBehaviour(victim.Id, out PlayerRoomState syncedVictim);
            Check(syncedVictim.SelectedShape.Health == victim.SelectedShape.Health &&
                syncedVictim.GetComponent<SpriteRenderer>().sprite == victim.GetComponent<SpriteRenderer>().sprite &&
                syncedVictim.GetComponent<SpriteRenderer>().sprite != source.GetComponent<SpriteRenderer>().sprite,
                "Shared 상대 화면의 도형 수치와 외형 동기화");

            // 두 씬의 지연 생성 메뉴까지 준비된 뒤 시험용 표시와 입력만 유지
            foreach (Canvas loadedCanvas in UnityEngine.Object.FindObjectsByType<Canvas>(FindObjectsSortMode.None))
            {
                loadedCanvas.gameObject.SetActive(false);
            }

            foreach (EventSystem loadedEvents in UnityEngine.Object.FindObjectsByType<EventSystem>(FindObjectsSortMode.None))
            {
                loadedEvents.gameObject.SetActive(false);
            }

            foreach (Camera loadedCamera in UnityEngine.Object.FindObjectsByType<Camera>(FindObjectsSortMode.None))
            {
                if (loadedCamera != camera)
                {
                    loadedCamera.gameObject.SetActive(false);
                }
            }

            // 실제 Input System UI 모듈과 포인터 이벤트로 3레벨 증강 카드 선택
            eventObject = new GameObject("Shared Audit Event System", typeof(EventSystem), typeof(InputSystemUIInputModule));
            EventSystem.current = eventObject.GetComponent<EventSystem>();
            eventObject.GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
            canvasObject = new GameObject("Shared Audit Canvas", typeof(Canvas), typeof(GraphicRaycaster));
            canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
            var font = (TMP_FontAsset)GetField(source.GetComponent<WaitRoomPlayerHud>(), "nicknameFont");
            var view = new AugmentSelectionView(canvasObject.transform, session, font);
            SetProperty(source, "ConfirmedLevelIndex", 2);
            SetDead(source, true);
            source.GetAugmentOption(3, 1);
            ((int[])GetField(source, "rerollOptions"))[0] = (int)SilverAugmentCatalog.Id.QuickReload;
            view.Bind(source);
            await Wait(0.4f);
            var card = (RectTransform)FindButton(canvasObject, "증강 1").transform;
            Vector2 point = RectTransformUtility.WorldToScreenPoint(null, card.TransformPoint(card.rect.center));
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
            Results.Add("INFO: 포인터 " + point + " 화면 " + Screen.width + "x" + Screen.height +
                " UI 충돌 " + string.Join(",", hits.ConvertAll(hit => hit.gameObject.name)));
            await QueueMouseClick(mouse, point);
            await WaitUntil(() => source.HasSilverAugment(SilverAugmentCatalog.Id.QuickReload), 3f);
            Check(source.GetPendingAugmentLevel() == 0, "실제 마우스 포인터 입력으로 증강 카드 선택");
            SetDead(source, false);
            view.Bind(null);
            UnityEngine.Object.Destroy(canvasObject);
            canvasObject = null;

            // 시험 빌드만 고정하고 실제 공격 시작과 명중은 일반 입력 경로 사용
            ChooseDiamond(source, DiamondAugmentCatalog.Id.TwinProjectiles);
            ChooseDiamond(source, DiamondAugmentCatalog.Id.HitCharge);
            ChooseDiamond(source, DiamondAugmentCatalog.Id.CombatAdaptation);
            ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
            ChooseGold(source, GoldAugmentCatalog.Id.HealthPower);

            ChooseDiamond(victim, DiamondAugmentCatalog.Id.BarrierGuard);
            ChooseGold(victim, GoldAugmentCatalog.Id.ShieldAmplification);
            ChooseGold(victim, GoldAugmentCatalog.Id.Overhealing);
            Choose(victim, SilverAugmentCatalog.Id.ThornArmor);
            SetProperty(victim, "ConfirmedLevelIndex", 14);
            var victimHealth = victim.GetComponent<WaitRoomPlayerHealth>();
            victimHealth.SetMaxHealth(100000);
            victimHealth.GrantShield(10000, 15f);
            var sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
            SetProperty(sourceHealth, "CurrentHealth", sourceHealth.MaxHealth / 2);
            source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
            victim.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 3f);
            first.TryFindBehaviour(victim.Id, out PlayerRoomState visibleVictim);
            await WaitUntil(() => visibleVictim.HasDiamondAugment(DiamondAugmentCatalog.Id.BarrierGuard) &&
                visibleVictim.HasGoldAugment(GoldAugmentCatalog.Id.ShieldAmplification) &&
                visibleVictim.GetComponent<WaitRoomPlayerHealth>().Shield == victimHealth.Shield, 5f);
            second.TryFindBehaviour(source.Id, out PlayerRoomState remoteSource);
            await WaitUntil(() => remoteSource.HasDiamondAugment(DiamondAugmentCatalog.Id.CombatAdaptation) &&
                remoteSource.HasGoldAugment(GoldAugmentCatalog.Id.HealthPower), 5f);
            HideAuditPeerRenderers(second);

            // 임시 키보드 장치의 일반 Update 입력으로 실제 이동 확인
            Vector3 positionBefore = source.transform.position;
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.D));
            await Wait(0.2f);
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            await Wait(0.15f);
            Check(source.transform.position.x > positionBefore.x + 0.3f, "실제 키보드 입력과 네트워크 틱의 캐릭터 이동");
            source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
            await Wait(0.25f);

            // 두 피격 권한 사이에서 투사체 피해와 중복 없는 명중 보상 확인
            int shieldBefore = victimHealth.Shield;
            int healthBefore = sourceHealth.CurrentHealth;
            var shooting = source.GetComponent<WaitRoomPlayerShooting>();
            int baseDamage = source.GetAttackDamage(source.SelectedShape.Damage);
            int flat = Mathf.RoundToInt(sourceHealth.MaxHealth * 0.05f);
            int firstShare = Mathf.RoundToInt(flat / 1.6f);
            int originalDamage = baseDamage + firstShare;
            int additionalDamage = Mathf.RoundToInt(baseDamage * 0.6f) + flat - firstShare;
            int expectedShieldDamage = Mathf.RoundToInt(originalDamage * 0.7f) + Mathf.RoundToInt(additionalDamage * 0.7f);
            Vector2 aim = camera.WorldToScreenPoint(visibleVictim.transform.position);
            await QueueMouseClick(mouse, aim);
            await WaitUntil(() => victimHealth.Shield < shieldBefore && source.AdaptationStacks > 0, 5f);
            await Wait(0.35f);
            Check(shieldBefore - victimHealth.Shield == expectedShieldDamage && victimHealth.CurrentHealth == victimHealth.MaxHealth,
                "Shared 실제 마우스 공격의 쌍발 피해와 골드 추가 피해 및 다이아 보호막 감소");
            Check(source.AdaptationStacks == 1 && sourceHealth.CurrentHealth == healthBefore + Mathf.FloorToInt(expectedShieldDamage * 0.3f),
                "원격 승인에서 전투 적응 한 중첩과 실제 흡혈 계산");
            Check((int)GetField(shooting, "shotId") == 2 && (int)GetField(shooting, "attackId") == 1,
                "실제 입력 한 번의 공격과 추가 투사체 두 발 확인");
            await WaitUntil(() => visibleVictim.GetComponent<WaitRoomPlayerHealth>().Shield == victimHealth.Shield &&
                remoteSource.AdaptationStacks == source.AdaptationStacks &&
                remoteSource.GetComponent<WaitRoomPlayerHealth>().CurrentHealth == sourceHealth.CurrentHealth, 3f);
            Check(true, "두 Shared 클라이언트의 보호막과 영구 성장 상태 동기화");

            // 원래 조합 검증을 마친 뒤 새 실버의 원격 권한 경로 확인
            first.Despawn(source.Object);
            second.Despawn(victim.Object);
            await VerifySharedOffensiveSilver(first, second);
            await VerifySharedDelayedFeedback(first, second);

        }
        finally
        {
            // 시험 입력과 네트워크 세션 및 생성한 표시 객체 수명 정리
            InputSystem.settings.backgroundBehavior = background;
            InputSystem.settings.editorInputBehaviorInPlayMode = editorInput;

            if (keyboard != null)
            {
                InputSystem.RemoveDevice(keyboard);
            }

            if (mouse != null)
            {
                InputSystem.RemoveDevice(mouse);
            }

            UnityEngine.Object.Destroy(canvasObject);
            UnityEngine.Object.Destroy(eventObject);
            UnityEngine.Object.Destroy(cameraObject);

            if (second != null)
            {
                await second.Shutdown();
            }

            if (first != null)
            {
                await first.Shutdown();
            }
        }
    }


    // 생존 신호 지연 중 명중과 예측 연출 및 원격 승인 중복 방지 검증
    private static async Task VerifySharedDelayedFeedback(NetworkRunner first, NetworkRunner second)
    {
        // 서로 다른 상태 권한의 실제 명중과 반사 요청 준비
        PlayerRoomState source = await SpawnSharedPlayer(first, Vector2.zero);
        PlayerRoomState victim = await SpawnSharedPlayer(second, Vector2.right * 3f);

        VerifyBufferedAttackInput(source);
        ChooseGold(source, GoldAugmentCatalog.Id.RelentlessPursuit);
        Choose(victim, SilverAugmentCatalog.Id.ThornArmor);
        await WaitUntil(() => first.TryFindBehaviour(victim.Id, out PlayerRoomState remote) &&
            remote.HasSilverAugment(SilverAugmentCatalog.Id.ThornArmor) &&
            second.TryFindBehaviour(source.Id, out PlayerRoomState other), 5f);
        first.TryFindBehaviour(victim.Id, out PlayerRoomState visibleVictim);
        var target = visibleVictim.GetComponent<WaitRoomPlayerHealth>();
        var ownedTarget = victim.GetComponent<WaitRoomPlayerHealth>();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        int impacts = 0;
        System.Action<Vector2, Vector2> countImpact = (offset, direction) => impacts++;
        target.Impact += countImpact;

        try
        {
            // 생존 신호 지연은 피격 거절 사유가 아닌 표시 상태로만 사용
            SetField(target, "heartbeatReceivedAt", Time.unscaledTimeAsDouble - 3.0);
            Check(target.IsFrozen && target.TryGetHitBounds(out _), "생존 신호 지연 중에도 명중 후보 유지");
            int before = ownedTarget.CurrentHealth;
            int reflectedBefore = source.GetComponent<WaitRoomPlayerHealth>().CurrentHealth;
            int hit = ++shotId;
            target.PreviewDamage(hit, 10, Vector2.zero, Vector2.right);
            Check(impacts == 1, "상대 승인 전 발사자 화면의 명중 연출 즉시 재생");
            Invoke(shooting, "RPC_Hit", hit, hit, target.Id, target.DamageWindow, 10,
                Vector2.zero, Vector2.right, false, (Vector2)target.transform.position, default(RpcInfo));
            await WaitUntil(() => ownedTarget.CurrentHealth == before - 10 &&
                source.GetComponent<WaitRoomPlayerHealth>().CurrentHealth < reflectedBefore &&
                ((System.Collections.ICollection)GetField(target, "pendingDamage")).Count == 0, 5f);
            Check(impacts == 1, "원격 피해 승인 후 예측 명중 연출 중복 재생 없음");
            Check(true, "두 상태 권한 사이 일반 피해와 대상 지정 반사 및 승인 완료");

            // 같은 명중 재전송은 피해를 늘리지 않고 서로 다른 세 공격만 둔화 발동
            Invoke(shooting, "RPC_Hit", hit, hit, target.Id, target.DamageWindow, 10,
                Vector2.zero, Vector2.right, false, (Vector2)target.transform.position, default(RpcInfo));

            for (int index = 0; index < 2; index++)
            {
                hit = ++shotId;
                Invoke(shooting, "RPC_Hit", hit, hit, target.Id, target.DamageWindow, 10,
                    Vector2.zero, Vector2.right, false, (Vector2)target.transform.position, default(RpcInfo));
            }

            await WaitUntil(() => ownedTarget.SlowMultiplier < 1f, 5f);
            Check(ownedTarget.CurrentHealth == before - 30, "대상 지정 명중 보상과 세 번째 명중 둔화 및 중복 피해 차단");
        }
        finally
        {
            // 다음 시나리오에 연출 구독과 플레이어 상태를 남기지 않는 정리
            target.Impact -= countImpact;
            first.Despawn(source.Object);
            second.Despawn(victim.Object);
        }
    }


    // 두 상태 권한 사이의 공격형 실버 피해와 약화 및 화상 검증
    private static async Task VerifySharedOffensiveSilver(NetworkRunner first, NetworkRunner second)
    {
        // 이전 빌드의 일시 상태와 성장 중첩이 없는 새 플레이어 준비
        PlayerRoomState source = await SpawnSharedPlayer(first, Vector2.zero);
        PlayerRoomState victim = await SpawnSharedPlayer(second, Vector2.right * 3f);

        Choose(source, SilverAugmentCatalog.Id.SharpBullets);
        Choose(source, SilverAugmentCatalog.Id.FirstStrike);
        Choose(source, SilverAugmentCatalog.Id.EmberBullets);
        Choose(source, SilverAugmentCatalog.Id.OpenWounds);
        Choose(source, SilverAugmentCatalog.Id.SuppressiveFire);
        Choose(victim, SilverAugmentCatalog.Id.QuickReload);
        Choose(victim, SilverAugmentCatalog.Id.Riposte);
        var health = victim.GetComponent<WaitRoomPlayerHealth>();
        var victimShooting = victim.GetComponent<WaitRoomPlayerShooting>();
        health.SetMaxHealth(100000);
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        victim.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 3f);
        await WaitUntil(() => second.TryFindBehaviour(source.Id, out PlayerRoomState remote) &&
            remote.HasSilverAugment(SilverAugmentCatalog.Id.SuppressiveFire) &&
            first.TryFindBehaviour(victim.Id, out PlayerRoomState visible) &&
            visible.GetComponent<WaitRoomPlayerHealth>().MaxHealth == health.MaxHealth, 5f);
        first.TryFindBehaviour(victim.Id, out PlayerRoomState visibleVictim);
        var visibleHealth = visibleVictim.GetComponent<WaitRoomPlayerHealth>();
        int rawDamage = Mathf.RoundToInt(source.GetAttackDamage(source.SelectedShape.Damage) * 1.10f);
        int directDamage = Mathf.RoundToInt(rawDamage * 1.20f);
        int burnDamage = Mathf.RoundToInt(rawDamage * SilverAugmentCatalog.BurnFraction);
        int before = health.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        await WaitUntil(() => health.CurrentHealth < before && visibleHealth.SilverReloadMultiplier < 1f, 3f);
        Check(Mathf.Approximately(health.SilverReloadMultiplier, 0.85f) &&
            Mathf.Approximately(visibleHealth.SilverReloadMultiplier, 0.85f), "Shared 견제 사격 대상 권한 적용과 원격 타이머 동기화");
        int beforeHeal = health.CurrentHealth;
        health.Heal(100);
        Check(health.CurrentHealth - beforeHeal == 80, "Shared 상처 벌리기 원격 명중의 실제 회복 감소");
        SetProperty(victimShooting, "AmmoCount", 0);
        SetField(victimShooting, "nextReloadTime", Time.timeAsDouble + 2.0);
        Invoke(victimShooting, "ReloadAmmo", Time.timeAsDouble);
        Check(Mathf.Abs((float)(double)GetField(victimShooting, "reloadDuration") - 2f / (1.2f * 0.85f)) < 0.001f,
            "Shared 신속 장전과 견제 사격의 속도 합산 후 감속");
        Check(Mathf.Approximately(victim.SilverAugments.BeginNormalAttack(3, 3, true), 1.18f),
            "Shared 원격 일반 공격 피격의 응수 준비");
        await Wait(2.3f);
        Check(before - health.CurrentHealth + 80 == directDamage + burnDamage,
            "Shared 실제 투사체의 날카로운 탄환·선제 타격·화상 총 피해");
        await WaitUntil(() => visibleHealth.CurrentHealth == health.CurrentHealth &&
            Mathf.Approximately(visibleHealth.SilverReloadMultiplier, 1f), 3f);
        Check(true, "Shared 화상 확정 체력과 견제 만료의 두 클라이언트 동기화");

        // 일반 공격의 이차 피해도 원격 승인에서 동일 흡혈 효율을 유지하는지 확인
        first.Despawn(source.Object);
        second.Despawn(victim.Object);
        source = await SpawnSharedPlayer(first, Vector2.zero);
        victim = await SpawnSharedPlayer(second, Vector2.right * 2f);

        Choose(source, SilverAugmentCatalog.Id.EmberBullets);
        Choose(source, SilverAugmentCatalog.Id.SwitchFire);
        ChooseDiamond(source, DiamondAugmentCatalog.Id.Vampirism);
        var sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
        health = victim.GetComponent<WaitRoomPlayerHealth>();
        health.SetMaxHealth(MatrixTargetHealth);
        SetProperty(sourceHealth, "CurrentHealth", sourceHealth.MaxHealth / 4);
        SetField(source.SilverAugments, "previousTarget", sourceHealth.Id);
        source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
        victim.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 2f);
        await WaitUntil(() => second.TryFindBehaviour(source.Id, out PlayerRoomState remote) &&
            remote.HasDiamondAugment(DiamondAugmentCatalog.Id.Vampirism) &&
            first.TryFindBehaviour(victim.Id, out PlayerRoomState visible) &&
            visible.GetComponent<WaitRoomPlayerHealth>().MaxHealth == health.MaxHealth, 5f);
        int sourceBefore = sourceHealth.CurrentHealth;
        before = health.CurrentHealth;
        rawDamage = source.GetAttackDamage(source.SelectedShape.Damage);
        int expectedDamage = rawDamage + Mathf.RoundToInt(rawDamage * 0.12f) + Mathf.RoundToInt(rawDamage * 0.08f);
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        await Wait(2.3f);
        Check(before - health.CurrentHealth == expectedDamage &&
            sourceHealth.CurrentHealth - sourceBefore == Mathf.FloorToInt(expectedDamage * 0.3f),
            "Shared 일반 공격·화상·전환 사격 전체에 흡혈 적용");
        second.TryFindBehaviour(source.Id, out PlayerRoomState remoteSource);
        first.TryFindBehaviour(victim.Id, out visibleVictim);
        await WaitUntil(() => remoteSource.GetComponent<WaitRoomPlayerHealth>().CurrentHealth == sourceHealth.CurrentHealth &&
            visibleVictim.GetComponent<WaitRoomPlayerHealth>().CurrentHealth == health.CurrentHealth, 3f);
        Check(true, "Shared 추가 피해와 흡혈 확정 체력의 두 권한 동기화");
        first.Despawn(source.Object);
        second.Despawn(victim.Object);
    }


    // 알려진 이름의 비공개 Shared 방을 만들거나 참가
    private static async Task<bool> JoinAuditPeer(NetworkRunner peer, NetworkProjectConfig config, string room, bool create)
    {
        // 운영 로비에 표시되지 않는 별도 방과 동일 KR 리전 사용
        var settings = PhotonAppSettings.Global.AppSettings.GetCopy();
        settings.FixedRegion = "kr";
        var sceneManager = peer.gameObject.AddComponent<NetworkSceneManagerDefault>();
        // 다중 피어의 기본 공급자가 스폰할 실제 메타 씬 준비
        var scenes = new NetworkSceneInfo();
        int sceneIndex = UnityEngine.SceneManagement.SceneUtility.GetBuildIndexByScenePath("Assets/Scenes/Start.unity");
        scenes.AddSceneRef(SceneRef.FromIndex(sceneIndex), UnityEngine.SceneManagement.LoadSceneMode.Additive);
        Task<StartGameResult> joining = peer.StartGame(new StartGameArgs
        {
            GameMode = GameMode.Shared,
            SessionName = room,
            PlayerCount = 2,
            IsVisible = false,
            IsOpen = true,
            EnableClientSessionCreation = create,
            Config = config,
            SceneManager = sceneManager,
            Scene = scenes,
            CustomPhotonAppSettings = settings
        });

        if (await Task.WhenAny(joining, Task.Delay(SharedJoinTimeout)) != joining)
        {
            Results.Add("UNVERIFIED: Shared 연결 15초 제한 시간 초과");
            return false;
        }

        StartGameResult result = await joining;

        if (!result.Ok)
        {
            Results.Add("UNVERIFIED: Shared 연결 실패 " + result.ShutdownReason);
        }

        return result.Ok;
    }


    // 네트워크 씬의 기존 메뉴와 카메라를 시험 입력 화면에서 제외
    private static void DisableLoadedAuditViews(NetworkRunner peer)
    {
        // 기본 씬 관리자와 프리팹 공급자는 유지하고 중복 UI와 입력 시스템만 비활성화
        var scene = peer.GetComponent<NetworkSceneManagerDefault>().MainRunnerScene;

        foreach (GameObject root in scene.GetRootGameObjects())
        {
            foreach (Canvas canvas in root.GetComponentsInChildren<Canvas>(true))
            {
                canvas.gameObject.SetActive(false);
            }

            foreach (Camera camera in root.GetComponentsInChildren<Camera>(true))
            {
                camera.gameObject.SetActive(false);
            }

            foreach (EventSystem events in root.GetComponentsInChildren<EventSystem>(true))
            {
                events.gameObject.SetActive(false);
            }
        }
    }


    // 지정한 클라이언트가 소유하는 실제 플레이어 프리팹 생성
    private static async Task<PlayerRoomState> SpawnSharedPlayer(NetworkRunner peer, Vector2 position, int shape = 2)
    {
        // 기존 식별 초기화와 Awake 및 Spawned 경로 유지
        NetworkObject instance = await peer.SpawnAsync(prefab, position,
            onBeforeSpawned: (owner, obj) => InitializePlayer(owner, obj, shape));
        var player = instance.GetComponent<PlayerRoomState>();
        SetField(player.GetComponent<WaitRoomPlayerHealth>(), "regeneratesHealth", false);
        return player;
    }


    // 두 번째 클라이언트의 중복 월드 표시만 카메라에서 제외
    private static void HideAuditPeerRenderers(NetworkRunner peer)
    {
        // 피해 판정과 네트워크 틱은 유지하면서 첫 클라이언트 화면만 촬영
        var states = new System.Collections.Generic.List<PlayerRoomState>();
        peer.GetAllBehaviours(states);

        foreach (PlayerRoomState state in states)
        {
            foreach (Transform child in state.GetComponentsInChildren<Transform>(true))
            {
                child.gameObject.layer = HiddenPeerLayer;
            }
        }
    }


    // 실제 Input System 마우스 장치로 이동과 누름 및 해제 전달
    private static async Task QueueMouseClick(Mouse mouse, Vector2 position)
    {
        // 버튼 콜백을 직접 호출하지 않는 일반 포인터 입력 경로
        mouse.MakeCurrent();
        InputSystem.QueueStateEvent(mouse, new MouseState { position = position });
        await Wait(0.08f);
        InputSystem.QueueStateEvent(mouse, new MouseState { position = position, buttons = 1 });
        await Wait(0.08f);
        InputSystem.QueueStateEvent(mouse, new MouseState { position = position });
        await Wait(0.2f);
    }
}
#endif
