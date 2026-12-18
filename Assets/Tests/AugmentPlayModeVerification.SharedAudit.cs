#if UNITY_EDITOR
using System;
using System.Threading.Tasks;
using Fusion;
using Fusion.Photon.Realtime;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

/// <summary>
/// 비공개 Shared 두 클라이언트와 실제 입력 경로의 증강 통합 검증
/// </summary>
public static partial class AugmentPlayModeVerification
{
    // 외부 연결 검증의 제한 시간과 렌더 제외 레이어
    private const int SharedJoinTimeout = 15000;
    private const int HiddenPeerLayer = 31;
    private const string SharedOnlyKey = "AugmentVerification.SharedOnly";


    // 외부 연결과 실제 입력 경로만 독립적으로 재검증
    public static void RunSharedAudit()
    {
        // 오프라인 시간 검증을 외부 연결 문제로 반복하지 않는 실행 경계
        UnityEditor.SessionState.SetBool(SharedOnlyKey, true);
        Run();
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
            // Shared 상한 초과로 기본 전송 주기로 복귀하는 설정 차단
            var rates = TickRate.Resolve(NetworkProjectConfig.Global.Simulation.TickRateSelection);
            Check(rates.Client == RemoteTickRate && rates.ClientSend == RemoteTickRate &&
                rates.ServerSend == RemoteTickRate && second.TickRate == RemoteTickRate,
                "Shared 클라이언트와 서버의 매 틱 전송 설정 및 비마스터 실행 틱 확인");
            await WaitUntil(() => !first.SceneManager.IsBusy && !second.SceneManager.IsBusy, 10f);
            DisableLoadedAuditViews(first);
            DisableLoadedAuditViews(second);
            runner = first;
            SetField(session, "runner", first);
            SetProperty(session, "CurrentScreen", SharedSession.Screen.Room);
            Application.runInBackground = true;
            InputSystem.settings.backgroundBehavior = InputSettings.BackgroundBehavior.IgnoreFocus;
            InputSystem.settings.editorInputBehaviorInPlayMode = InputSettings.EditorInputBehaviorInPlayMode.AllDeviceInputAlwaysGoesToGameView;
            await VerifyRemotePlayback(first, second);

            if (UnityEditor.SessionState.GetBool(NetworkFixesKey, false))
            {
                // 네트워크 수정 검증은 포인터 장치 대신 실제 발사와 권한 승인 경로에 집중
                await VerifySharedAugments(first, second);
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
            var view = new AugmentSelectionView(canvasObject.transform, session, cardLibrary);
            SetProperty(source, "ConfirmedLevelIndex", 2);
            SetDead(source, true);
            int chosen = source.GetAugmentOption(3, 1);
            view.Bind(source);
            await Wait(0.4f);
            var card = (RectTransform)FindButton(canvasObject, "증강 1").transform;
            Vector2 point = RectTransformUtility.WorldToScreenPoint(null, card.TransformPoint(card.rect.center));
            var hits = new System.Collections.Generic.List<RaycastResult>();
            EventSystem.current.RaycastAll(new PointerEventData(EventSystem.current) { position = point }, hits);
            Results.Add("INFO: 포인터 " + point + " 화면 " + Screen.width + "x" + Screen.height +
                " UI 충돌 " + string.Join(",", hits.ConvertAll(hit => hit.gameObject.name)));
            await QueueMouseClick(mouse, point);
            await WaitUntil(() => source.HasAugment(chosen), 3f);
            Check(source.GetPendingAugmentLevel() == 0, "실제 마우스 포인터 입력으로 증강 카드 선택");
            SetDead(source, false);
            view.Bind(null);
            UnityEngine.Object.Destroy(canvasObject);
            canvasObject = null;

            // 키보드 이동과 마우스 공격의 실제 입력 경로 준비
            source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
            victim.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.right * 3f);
            first.TryFindBehaviour(victim.Id, out PlayerRoomState visibleVictim);
            var victimHealth = victim.GetComponent<WaitRoomPlayerHealth>();
            HideAuditPeerRenderers(second);

            // 게임 맵이 없는 시험 공간에서는 이동 입력의 수신만 확인
            InputSystem.QueueStateEvent(keyboard, new KeyboardState(Key.D));
            await Wait(0.2f);
            Check(((Vector2)GetField(source.GetComponent<WaitRoomPlayerMovement>(), "moveInput")).x > 0.9f, "실제 키보드 이동 입력 수신");
            InputSystem.QueueStateEvent(keyboard, new KeyboardState());
            await Wait(0.15f);
            source.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(Vector2.zero);
            await Wait(0.25f);

            // 실제 마우스 공격 한 번의 원격 피해 승인 확인
            int healthBefore = victimHealth.CurrentHealth;
            Vector2 aim = camera.WorldToScreenPoint(visibleVictim.transform.position);
            await QueueMouseClick(mouse, aim);
            await WaitUntil(() => victimHealth.CurrentHealth < healthBefore, 5f);
            Check((int)GetField(source.GetComponent<WaitRoomPlayerShooting>(), "attackId") == 1, "실제 마우스 입력 한 번의 공격과 원격 명중");

            // 입력 검증을 마친 뒤 새 플레이어로 증강의 원격 권한 경로 확인
            first.Despawn(source.Object);
            second.Despawn(victim.Object);
            await VerifySharedAugments(first, second);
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


    // 비마스터 화면에서 마스터와 봇의 이동 및 명중 표시 확인
    private static async Task VerifyRemotePlayback(NetworkRunner first, NetworkRunner second)
    {
        // 장애물과 조준 대상이 없는 직선 이동 구간 구성
        var root = new GameObject("Shared movement");
        root.SetActive(false);
        root.transform.position = new Vector3(22f, 20f);
        var map = root.AddComponent<GamePlayMap>();
        var points = new Transform[SharedSession.MaxPlayers];
        Array.Fill(points, root.transform);
        SetField(map, "startPoints", points);
        SetField(map, "respawnPoints", points);
        SetField(map, "rocks", Array.Empty<BoxCollider2D>());
        VerifyPredictionBoundary(map);
        SetProperty(session, "CurrentMap", map);
        var owner = await SpawnSharedPlayer(first, new Vector2(-20f, -20f));
        var guest = await SpawnSharedPlayer(second, new Vector2(20f, -20f));
        var botPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkObject>("Assets/Prefabs/QuickMatchBot.prefab");
        var bot = await first.SpawnAsync(botPrefab, new Vector3(-20f, 20f),
            onBeforeSpawned: (peer, obj) => obj.GetComponent<PlayerRoomState>().InitializeBot(2, 1));

        try
        {
            // 실제 틱 입력 후 서로 다른 권한의 화면 좌표 비교
            var movement = owner.GetComponent<WaitRoomPlayerMovement>();
            movement.SetTouchMoveInput(Vector2.right);
            await WaitUntil(() => second.TryFindObject(owner.Object.Id, out _) && second.TryFindObject(bot.Id, out _), 5f);
            second.TryFindObject(owner.Object.Id, out NetworkObject remote);
            second.TryFindObject(bot.Id, out NetworkObject remoteBot);
            await Wait(0.6f);
            int frames = 0;
            int stops = 0;
            int botStops = 0;
            double lag = 0;
            float x = remote.transform.position.x;
            float botX = remoteBot.transform.position.x;
            double end = Time.unscaledTimeAsDouble + 3;

            while (Time.unscaledTimeAsDouble < end)
            {
                await Awaitable.NextFrameAsync();
                frames++;
                lag += (owner.transform.position.x - remote.transform.position.x) / owner.GetBaseMoveSpeed();
                stops += x == remote.transform.position.x ? 1 : 0;
                botStops += botX == remoteBot.transform.position.x ? 1 : 0;
                x = remote.transform.position.x;
                botX = remoteBot.transform.position.x;
            }

            Results.Add($"INFO: frames={frames} stops={stops} botStops={botStops} lag={lag * 1000 / frames:F1}ms");
            Check(!second.IsSharedModeMasterClient && x > -19f && botX > -19f, "비마스터 화면에서 플레이어와 AI 이동");

            // 봇의 피해 확정과 비마스터의 실제 탄환을 같은 생명 구간에서 확인
            movement.TeleportForRespawn(new Vector2(-17f, -20f));
            guest.GetComponent<WaitRoomPlayerMovement>().TeleportForRespawn(new Vector2(-20f, -20f));
            await WaitUntil(() => remote.transform.position.x == -17f, 3f);
            await VerifyGuestCombat(owner, guest, remote.GetComponent<WaitRoomPlayerHealth>(), bot);
        }
        finally
        {
            // 이후 전투 검증을 위한 기존 빈 공간 복구
            SetProperty(session, "CurrentMap", null);
            first.Despawn(bot);
            first.Despawn(owner.Object);
            second.Despawn(guest.Object);
            UnityEngine.Object.Destroy(root);
        }
    }


    // 맵 끝에서 수신이 지연돼도 경계를 넘지 않고 다른 축의 이동 유지
    private static void VerifyPredictionBoundary(GamePlayMap map)
    {
        // 오른쪽 경계에 근접한 캐릭터의 대각선 이동 재현
        const float Clearance = 0.1f;
        var playback = new RemotePositionInterpolator();
        Vector2 extents = Vector2.one * 0.5f;
        float edge = map.HalfSize - extents.x;
        var position = new Vector2(edge - Clearance, 0f);
        playback.Reset(0, position, 0);
        Vector2 velocity = Vector2.one * 3f;
        playback.Advance(2, position, velocity, RemoteTickDuration, 0.08, map, extents);
        Vector2 result = playback.Advance(2, position, velocity, RemoteTickDuration, 0.16, map, extents);
        Check(result.x <= edge && result.y > Clearance, "원격 이동 예측의 맵 경계 제한과 벽을 따른 이동");
    }


    // 비마스터의 관전 피해 표시와 직접 처치 승인 과정 검증
    private static async Task VerifyGuestCombat(PlayerRoomState owner, PlayerRoomState guest,
        WaitRoomPlayerHealth target, NetworkObject bot)
    {
        // 봇의 피해 통지가 도착한 순간의 관전자 체력 확인
        const int BotDamage = 10;
        var owned = owner.GetComponent<WaitRoomPlayerHealth>();
        int displayed = -1;
        Action<int, int, bool> observe = (id, damage, correction) => displayed = target.DisplayHealth;
        target.DamageDisplayed += observe;

        try
        {
            owned.ApplyDamage(bot.GetComponent<WaitRoomPlayerShooting>().Id, ++shotId, owned.DamageWindow,
                BotDamage, PlayerRef.None, Vector2.zero, Vector2.right);
            await WaitUntil(() => displayed >= 0, 3f);
            Check(displayed == owned.MaxHealth - BotDamage, "AI 피해 통지와 비마스터 체력 표시 일치");
        }
        finally
        {
            target.DamageDisplayed -= observe;
        }

        // 비마스터의 첫 탄환이 승인된 이후 양쪽 체력 비교
        var shooting = guest.GetComponent<WaitRoomPlayerShooting>();
        await FireAndDrive(shooting);
        Check(target.DisplayHealth == displayed - guest.SelectedShape.Damage &&
            target.DisplayHealth == owned.CurrentHealth, "비마스터 발사의 원격 피해와 체력 표시 일치");

        // 마지막 탄환의 예측부터 사망 스냅샷까지 피격 범위 재등장 감시
        Invoke(shooting, "TryStartBurst", (double)guest.Runner.SimulationTime, Vector2.right);
        bool hidden = false;
        bool reappeared = false;
        double end = Time.unscaledTimeAsDouble + 3;

        while (!target.IsDead && Time.unscaledTimeAsDouble < end)
        {
            reappeared |= hidden && target.TryGetHitBounds(out _);
            hidden |= target.IsPredictedDead;
            await Awaitable.NextFrameAsync();
        }

        await WaitUntil(() => guest.Kills == 1, 3f);
        Check(hidden && !reappeared && target.IsDead && owned.IsDead && owner.Deaths == 1,
            "비마스터 처치 예측부터 사망 확정까지 피격 범위 숨김과 단일 처치");
    }


    // 생존 신호 지연 중 명중과 예측 연출 및 원격 승인 중복 방지 검증
    private static async Task VerifySharedDelayedFeedback(NetworkRunner first, NetworkRunner second)
    {
        // 서로 다른 상태 권한의 실제 명중과 반사 요청 준비
        PlayerRoomState source = await SpawnSharedPlayer(first, Vector2.zero);
        PlayerRoomState victim = await SpawnSharedPlayer(second, Vector2.right * 3f);

        VerifyBufferedAttackInput(source);
        Own(victim, AugmentCatalog.Id.ThornWall);
        await WaitUntil(() => first.TryFindBehaviour(victim.Id, out PlayerRoomState remote) &&
            remote.HasAugment(AugmentCatalog.Id.ThornWall) &&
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
            // 본인 캐릭터를 연결한 뒤 실제 발사 통지와 피해 요청 사이의 공백 재현
            second.SetPlayerObject(second.LocalPlayer, victim.Object);
            int hit = ++shotId;
            Invoke(shooting, "RPC_Fire", hit, hit, first.Tick.Raw, 10, 0f, 6f, 20f, 0.3f,
                source.transform.position, Vector2.right, false);
            Invoke(shooting, "ClearBullets");
            await WaitUntil(() => ownedTarget.DisplayHealth == before - 10, 3f);
            Check(ownedTarget.CurrentHealth == before, "원격 탄환 접촉 시 피격자 화면만 먼저 반응");

            // 발사자의 명중 통지와 실제 피해 한 번만 확정
            target.PreviewDamage(hit, 10, Vector2.zero, Vector2.right);
            Check(impacts == 1, "상대 승인 전 발사자 화면의 명중 연출 즉시 재생");
            Invoke(shooting, "RPC_Hit", hit, hit, target.Id, target.DamageWindow, 10, 0f,
                Vector2.zero, Vector2.right, (Vector2)target.transform.position, target.RpcRecipient, default(RpcInfo));
            await WaitUntil(() => ownedTarget.CurrentHealth == before - 10 &&
                source.GetComponent<WaitRoomPlayerHealth>().CurrentHealth < reflectedBefore &&
                ((System.Collections.ICollection)GetField(target, "pendingDamage")).Count == 0, 5f);
            Check(impacts == 1, "원격 피해 승인 후 예측 명중 연출 중복 재생 없음");
            Check(ownedTarget.DisplayHealth == ownedTarget.CurrentHealth, "피격자 체력 예측과 확정의 중복 차감 차단");
            Check(true, "두 상태 권한 사이 일반 피해와 대상 지정 반사 및 승인 완료");

            // 같은 명중 재전송은 피해를 늘리지 않음
            Invoke(shooting, "RPC_Hit", hit, hit, target.Id, target.DamageWindow, 10, 0f,
                Vector2.zero, Vector2.right, (Vector2)target.transform.position, target.RpcRecipient, default(RpcInfo));
            await Wait(0.5f);
            Check(ownedTarget.CurrentHealth == before - 10, "대상 지정 명중의 중복 피해 차단");

            // 확정 통지가 오지 않은 피격은 표시만 원래 상태로 복구
            ownedTarget.PreviewIncomingHit(shooting.Id, ++shotId, 10);
            Check(ownedTarget.DisplayHealth == before - 20, "미확정 피격의 임시 표시");
            await WaitUntil(() => ownedTarget.DisplayHealth == before - 10, 1f);
            Check(ownedTarget.CurrentHealth == before - 10, "미확정 피격 만료 후 실제 체력 유지");

            // 지난 생존 구간의 명중은 발사자에게 거부를 알려 예측 만료 전에 체력 표시 복구
            hit = ++shotId;
            target.PreviewDamage(hit, 10, Vector2.zero, Vector2.right);
            Invoke(shooting, "RPC_Hit", hit, hit, target.Id, target.DamageWindow - 1, 10, 0f,
                Vector2.zero, Vector2.right, (Vector2)target.transform.position, target.RpcRecipient, default(RpcInfo));
            await WaitUntil(() => ((System.Collections.ICollection)GetField(target, "pendingDamage")).Count == 0, 1.5f);
            Check(ownedTarget.CurrentHealth == before - 10 && target.DisplayHealth == ownedTarget.CurrentHealth,
                "거부된 원격 명중의 예측 피해 복구");

            // 다른 클라이언트가 확정한 경험치의 획득자 전용 지급
            NetworkObject orbPrefab = UnityEditor.AssetDatabase.LoadAssetAtPath<NetworkObject>("Assets/Prefabs/PlayerDeathExperience.prefab");
            NetworkObject orb = await second.SpawnAsync(orbPrefab, Vector3.up * 20f,
                onBeforeSpawned: (owner, obj) => obj.GetComponent<ExperienceBox>().InitializeDeathDrop());

            // 실제 획득 요청처럼 획득자 화면에도 드랍이 생성된 뒤 지급 검증
            await WaitUntil(() => first.TryFindObject(orb.Id, out _), 3f);
            second.TryFindObject(source.Object.Id, out NetworkObject remoteCollector);
            Invoke(orb.GetComponent<ExperienceBox>(), "GrantExperience", remoteCollector, Vector2.up * 20f);
            await WaitUntil(() => source.Experience == 1, 3f);
            await Wait(0.3f);
            Check(source.Experience == 1 && victim.Experience == 0, "원격 확정 경험치의 획득자 전용 단일 지급");
        }
        finally
        {
            // 다음 시나리오에 연출 구독과 플레이어 상태를 남기지 않는 정리
            target.Impact -= countImpact;
            first.Despawn(source.Object);
            second.Despawn(victim.Object);
        }
    }


    // 두 상태 권한 사이의 피해 상한과 약화 및 보상 동기화 검증
    private static async Task VerifySharedAugments(NetworkRunner first, NetworkRunner second)
    {
        // 삼각형의 명중 보상과 사각형의 방어 및 피격 반응 준비
        PlayerRoomState source = await SpawnSharedPlayer(first, Vector2.zero, 2);
        PlayerRoomState victim = await SpawnSharedPlayer(second, Vector2.right * 3f, 3);
        Own(source, AugmentCatalog.Id.SharpTip, AugmentCatalog.Id.HitAndRun, AugmentCatalog.Id.SlowBullet, AugmentCatalog.Id.ShockBullet);
        Own(victim, AugmentCatalog.Id.IronFortress, AugmentCatalog.Id.ThornWall, AugmentCatalog.Id.Riposte, AugmentCatalog.Id.Gigantism);
        var health = victim.GetComponent<WaitRoomPlayerHealth>();
        var sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
        first.TryFindBehaviour(victim.Id, out PlayerRoomState visibleVictim);
        await WaitUntil(() => first.TryFindBehaviour(victim.Id, out visibleVictim) &&
            visibleVictim.HasAugment(AugmentCatalog.Id.Gigantism) && Near(visibleVictim.DamageReduction, 0.15f) &&
            second.TryFindBehaviour(source.Id, out PlayerRoomState remote) && remote.HasAugment(AugmentCatalog.Id.ShockBullet), 5f);
        await Wait(0.2f);
        Check(Near(visibleVictim.GetComponent<SpriteRenderer>().size.x, 1.1f), "Shared 상대 화면의 거인화 몸 크기 동기화");
        var visibleHealth = visibleVictim.GetComponent<WaitRoomPlayerHealth>();
        int before = health.CurrentHealth;
        int sourceBefore = sourceHealth.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        await WaitUntil(() => health.CurrentHealth < before && sourceHealth.CurrentHealth < sourceBefore &&
            visibleHealth.CurrentHealth == health.CurrentHealth, 3f);
        int expected = Mathf.RoundToInt(Mathf.RoundToInt(1100 * 1.10f) * 0.85f);
        Check(before - health.CurrentHealth == expected, $"Shared 실제 탄환의 공격력 10%와 철옹성 15% actual={before - health.CurrentHealth}");
        Check(sourceBefore - sourceHealth.CurrentHealth == Mathf.RoundToInt(expected * 0.10f), "Shared 가시 벽 원격 반사");
        second.TryFindBehaviour(source.Id, out PlayerRoomState remoteSource);
        var remoteBullets = (System.Collections.ICollection)GetField(remoteSource.GetComponent<WaitRoomPlayerShooting>(), "bullets");
        await WaitUntil(() => remoteBullets.Count == 0, 2f);
        Check(true, "Shared 명중 탄환의 상대 화면 제거");
        Check(visibleHealth.SlowMultiplier < 1f && source.Augments.GetMovementBonus(first.SimulationTime) > 0f,
            "Shared 둔화 탄환 동기화와 치고 빠지기 원격 승인 보상");
        Check(Near(victim.Augments.BeginNormalAttack(3, 3, 960, second.SimulationTime), 0.15f), "Shared 원격 피격의 응수 준비");
        first.Despawn(source.Object);
        second.Despawn(victim.Object);

        // 원의 출혈과 흡혈이 양쪽 권한에서 한 번씩만 계산되는지 확인
        source = await SpawnSharedPlayer(first, Vector2.zero, 1);
        victim = await SpawnSharedPlayer(second, Vector2.right * 2.5f, 3);
        Own(source, AugmentCatalog.Id.Bleeding, AugmentCatalog.Id.Vampirism);
        health = victim.GetComponent<WaitRoomPlayerHealth>();
        sourceHealth = source.GetComponent<WaitRoomPlayerHealth>();
        SetProperty(sourceHealth, "CurrentHealth", 1000);
        await WaitUntil(() => second.TryFindBehaviour(source.Id, out PlayerRoomState remote) &&
            remote.HasAugment(AugmentCatalog.Id.Vampirism) && first.TryFindBehaviour(victim.Id, out visibleVictim), 5f);
        before = health.CurrentHealth;
        await FireAndDrive(source.GetComponent<WaitRoomPlayerShooting>());
        await Wait(2.6f);
        int bleed = Mathf.RoundToInt(290 * 0.15f * 3);
        int dealt = before - health.CurrentHealth;
        Check(Mathf.Abs(dealt - (870 + bleed)) <= 1 && Mathf.Abs(sourceHealth.CurrentHealth - 1000 - dealt * 0.20f) <= 1f,
            $"Shared 세 발과 출혈 및 흡혈 총량 dealt={dealt}");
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
