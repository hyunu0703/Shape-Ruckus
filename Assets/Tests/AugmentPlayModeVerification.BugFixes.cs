#if UNITY_EDITOR
using System.Collections;
using System.Threading.Tasks;
using Fusion;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 경기 경계의 카메라와 피해 식별자 및 점사와 입력 보관 회귀 검증
/// </summary>
public static partial class AugmentPlayModeVerification
{
    // Shared 모드에서 기록한 작성 틱 간격
    private const int RemoteTickRate = 32;
    private const float RemoteTickDuration = 1f / RemoteTickRate;

    // 열린 에디터에서 시작한 네트워크 검증 상태
    private const string NetworkFixesKey = "AugmentVerification.NetworkFixes";
    private const string NetworkPreviousSceneKey = "AugmentVerification.NetworkPreviousScene";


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


    // 실제 프리팹과 기존 공격 경로를 사용하는 버그 수정 검증
    private static async Task VerifyBugFixes()
    {
        // 카메라 수명과 전투 상태 변경을 독립 시나리오로 확인
        await VerifyAimCameraReplacement();
        VerifyRemoteTiming();
        VerifyDamageWindowReuse();
        VerifyBurstSnapshot();
        await VerifyTickCombat();
    }


    // 불규칙한 패킷 수신과 중단 이후의 원격 이동 검증
    private static void VerifyRemoteTiming()
    {
        // 느린 화면과 고주사율 화면에서 같은 직선 이동 수신
        VerifyRemoteSpeed(30);
        VerifyRemoteSpeed(60);
        VerifyRemoteSpeed(120);
        VerifyPeriodicDelay();
        VerifyLongGapRecovery();
        VerifyBatchedMovement(30);
        VerifyBatchedMovement(60);
        VerifyBatchedMovement(120);

        // 방향 전환과 정지 통지를 받은 뒤 잔여 속도 및 오차 제거
        var playback = new RemotePositionInterpolator();
        playback.Reset(0, Vector2.zero, 0);
        Vector2 velocity = Vector2.right * 4f;
        Vector2 forward = playback.Advance(2, Vector2.right * 0.25f, velocity, RemoteTickDuration, 0.08, null, default);
        Vector2 reverse = playback.Advance(4, Vector2.zero, -velocity, RemoteTickDuration, 0.14, null, default);
        Check(forward.x - reverse.x <= velocity.x * 0.06f * 1.21f, "급반전 직후 과도한 보정 가속 차단");
        Vector2 stopped = playback.Advance(6, Vector2.zero, Vector2.zero, RemoteTickDuration, 0.2, null, default);
        Vector2 settled = playback.Advance(6, Vector2.zero, Vector2.zero, RemoteTickDuration, 0.42, null, default);
        Check(reverse.x < forward.x && Mathf.Abs(settled.x) <= Mathf.Abs(stopped.x) && settled.magnitude < 0.01f,
            "원격 방향 반전 및 정지 뒤 잔여 이동 제거");

        // 통신 중단 중 무한 직진 차단 및 수신 재개와 부활 구분
        Vector2 start = Vector2.up;
        playback.Reset(10, start, 1);
        playback.Advance(12, start, velocity, RemoteTickDuration, 1.1, null, default);
        Vector2 limit = start;

        // 네트워크가 멈춰도 60 FPS로 표시하는 화면에서 예측 한계까지 진행
        for (int frame = 1; frame <= 15; frame++)
        {
            double time = 1.1 + frame / 60.0;
            limit = playback.Advance(12, start, velocity, RemoteTickDuration, time, null, default);
        }

        Vector2 held = playback.Advance(12, start, velocity, RemoteTickDuration, 1.65, null, default);
        Check(limit.x > 0f && held.x < 0.7f && Mathf.Abs(held.x - limit.x) < 0.01f, "수신 중단 시 예측 거리 제한");
        Vector2 stale = playback.Advance(11, -start, -velocity, RemoteTickDuration, 1.67, null, default);
        Check(Vector2.Distance(stale, held) < 0.01f, "뒤늦은 과거 틱으로 인한 역방향 순간이동 차단");
        Vector2 resumed = playback.Advance(34, start + velocity, velocity, RemoteTickDuration, 1.8, null, default);
        Check(resumed.x > held.x && resumed.x - held.x < 0.5f, "긴 중단 후 순간이동 없이 위치 복구");
        playback.Reset(35, Vector2.left, 2);
        Check(playback.Advance(35, Vector2.left, Vector2.zero, RemoteTickDuration, 2, null, default) == Vector2.left,
            "부활 좌표로 이동 기록 초기화");
    }


    // 1초 이상 끊긴 뒤에도 한 프레임 이동량과 정상 좌표 복구 시간 제한
    private static void VerifyLongGapRecovery()
    {
        // 35틱 수신 단절 뒤에 최신 좌표부터 정상 전송 재개
        const int FrameRate = 60;
        const int LastTick = RemoteTickRate;
        const int ResumeTick = LastTick + 35;
        const float Speed = 4.8f;
        Vector2 velocity = Vector2.right * Speed;
        var playback = new RemotePositionInterpolator();
        playback.Reset(0, Vector2.zero, 0);
        float previous = 0f;
        float peak = 0f;

        for (int frame = 1; frame <= FrameRate * 3; frame++)
        {
            // 수신 재개 후 1초 이내에 직선 이동의 실제 진행 위치와 비교
            double time = (double)frame / FrameRate;
            int clock = (int)(time * RemoteTickRate);
            int tick = clock < ResumeTick ? Mathf.Min(clock, LastTick) : clock;
            float current = playback.Advance(tick, velocity * (tick * RemoteTickDuration), velocity,
                RemoteTickDuration, time, null, default).x;
            peak = Mathf.Max(peak, Mathf.Abs(current - previous) * FrameRate / Speed);
            previous = current;
        }

        Check(peak <= 2.41f && Mathf.Abs(previous / Speed - 3f) < 0.08f,
            "35틱 수신 단절 후 한 프레임 순간이동 없이 1초 안에 위치 복구");
    }


    // 매초 일곱 틱 동안 갱신이 늦어지는 직선 이동의 정지와 보정 지연 검증
    private static void VerifyPeriodicDelay()
    {
        // 배포판 수신 공백에 근접한 219ms 간격으로 최신 위치만 수신
        const int FrameRate = 60;
        const int GapTicks = 7;
        const float Speed = 4.8f;
        var playback = new RemotePositionInterpolator();
        playback.Reset(0, Vector2.zero, 0);
        float previous = 0f;
        Vector2 velocity = Vector2.right * Speed;

        for (int frame = 1; frame <= FrameRate * 5; frame++)
        {
            // 첫 1초 이후부터 매초 같은 구간의 좌표 보류
            double time = (double)frame / FrameRate;
            int tick = (int)(time * RemoteTickRate);

            if (tick >= RemoteTickRate && tick % RemoteTickRate < GapTicks)
            {
                tick -= tick % RemoteTickRate;
            }

            float current = playback.Advance(tick, velocity * (tick * RemoteTickDuration), velocity,
                RemoteTickDuration, time, null, default).x;
            float ratio = (current - previous) * FrameRate / Speed;

            // 완전 정지와 급가속 및 오차 누적 차단
            if (frame > FrameRate && (ratio <= 0f || ratio > 1.21f || time - current / Speed > 0.08))
            {
                throw new System.InvalidOperationException($"주기적 수신 지연 중 이동 이탈 frame={frame} ratio={ratio}");
            }

            previous = current;
        }

        Check(true, "매초 7틱 수신 지연 후 정지와 급가속 없이 위치 복구");
    }


    // 비마스터에서 패킷이 여러 틱씩 묶여 도착할 때 직선 이동의 정지와 순간이동 검출
    private static void VerifyBatchedMovement(int frameRate)
    {
        // 32Hz 작성 기준 10틱 단위 수신 사이에 한 번의 18틱 공백 삽입
        const int BatchTicks = 10;
        const int GapStart = 60;
        const int ExtraTicks = 8;
        const float Speed = 4.8f;
        const float MaxRatio = 1.21f;
        var playback = new RemotePositionInterpolator();
        playback.Reset(0, Vector2.zero, 0);
        float previous = 0f;
        int stalls = 0;
        float peak = 0f;

        for (int frame = 1; frame <= frameRate * 5; frame++)
        {
            // 작성 시각과 수신 프레임을 별도로 진행
            double time = (double)frame / frameRate;
            int clock = (int)(time * RemoteTickRate);
            int tick = clock < GapStart + BatchTicks + ExtraTicks
                ? Mathf.Min(GapStart, clock / BatchTicks * BatchTicks)
                : (clock - ExtraTicks) / BatchTicks * BatchTicks + ExtraTicks;
            float sent = (float)tick / RemoteTickRate;
            Vector2 velocity = Vector2.right * Speed;
            float current = playback.Advance(tick, velocity * sent, velocity, RemoteTickDuration,
                time, null, default).x;
            float ratio = (current - previous) * frameRate / Speed;
            peak = Mathf.Max(peak, Mathf.Abs(ratio));

            // 최초 수신 전과 예측 한도를 넘어선 단발성 단절 구간은 정지 집계에서 제외
            if (time > 1 && (clock < GapStart || clock > GapStart + BatchTicks + ExtraTicks) && ratio < 0.5f)
            {
                stalls++;
            }

            previous = current;
        }

        Check(peak <= MaxRatio && stalls == 0 && previous > Speed * 4.5f,
            $"{frameRate} FPS 묶음 수신 시 최대 속도 {peak:F2}배, 반복 정지 {stalls}프레임, 도달 위치 {previous:F2}");
    }


    // 패킷 누락 중 정지 프레임과 갑작스러운 가속 검증
    private static void VerifyRemoteSpeed(int frameRate)
    {
        // 32Hz 작성 후 두 틱의 전송 지연과 주기적인 패킷 누락 적용
        const int TransitTicks = 2;
        const int Duration = 5;
        const float Speed = 4f;
        const float MaxSpeedError = 0.1f;
        var playback = new RemotePositionInterpolator();
        playback.Reset(0, Vector2.zero, 0);
        float previous = 0f;
        int tick = 0;

        for (int frame = 1; frame <= Duration * frameRate; frame++)
        {
            double time = (double)frame / frameRate;

            // 평소 두 틱마다 도착하는 좌표 중 주기적으로 한 번씩 누락
            int latest = Mathf.Max(0, (int)(time * RemoteTickRate) - TransitTicks) / 2 * 2;

            if (latest % 16 != 8)
            {
                tick = latest;
            }

            // 직선 이동의 프레임별 속도와 표시 지연을 각각 제한
            Vector2 velocity = Vector2.right * Speed;
            float current = playback.Advance(tick, velocity * tick / RemoteTickRate, velocity, RemoteTickDuration, time, null, default).x;
            float ratio = (current - previous) * frameRate / Speed;

            if (frame > frameRate && (Mathf.Abs(ratio - 1f) > MaxSpeedError || Mathf.Abs((float)time - current / Speed) > 0.05f))
            {
                throw new System.InvalidOperationException($"원격 이동 지연 또는 범위 이탈 frame={frame} tick={tick} x={current}");
            }

            previous = current;
        }

        Check(true, $"{frameRate} FPS 간헐적 좌표 누락 중 이동 속도와 지연 범위 유지");
    }


    // 발사 위치와 탄환 진행이 화면 프레임이 아닌 네트워크 틱을 따르는지 검증
    private static async Task VerifyTickCombat()
    {
        // 화면 위치만 어긋난 상태에서 공격 시작
        PlayerRoomState source = SpawnPlayer();
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        Vector2 confirmed = source.GetComponent<WaitRoomPlayerMovement>().CombatPosition;
        source.transform.position += Vector3.up * 3f;
        Invoke(shooting, "TryStartBurst", (double)runner.SimulationTime, Vector2.right);
        var bullets = (IList)GetField(shooting, "bullets");
        var type = bullets[0].GetType();
        Check((Vector2)type.GetField("Origin").GetValue(bullets[0]) == confirmed, "표시 위치와 무관한 네트워크 위치 발사");

        // 프레임 수와 관계없이 발사 이후 지난 틱만큼 이동
        await Wait(0.15f);
        int elapsed = runner.Tick.Raw - (int)type.GetField("FireTick").GetValue(bullets[0]) + 1;
        float traveled = (float)type.GetField("Range").GetValue(bullets[0]) -
            (float)type.GetField("RemainingDistance").GetValue(bullets[0]);
        Check(elapsed > 1 && Mathf.Abs(traveled - elapsed * runner.DeltaTime * source.SelectedShape.BulletSpeed) < 0.01f,
            "발사 이후 틱 수와 탄환 이동 거리 일치");
        ClearPlayers();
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
        Invoke(shooting, "RPC_Hit", ++shotId, shotId, target.Id, target.DamageWindow, 10, 0f,
            Vector2.zero, Vector2.right, (Vector2)target.transform.position, target.RpcRecipient, default(RpcInfo));
        Check(target.CurrentHealth == before, "전투 비활성 발신자의 지연 일반 피해 차단");
        ClearPlayers();
    }


    // 점사 중 증강 선택이 이미 예약된 탄환의 능력치를 바꾸지 않는지 검증
    private static void VerifyBurstSnapshot()
    {
        PlayerRoomState source = SpawnPlayer(1);
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        float range = source.SelectedShape.Range;
        float speed = source.SelectedShape.BulletSpeed;
        double now = runner.SimulationTime;
        Invoke(shooting, "TryStartBurst", now, Vector2.right);

        // 첫 탄 이후 사거리와 투사체 속도 증강 추가
        Own(source, AugmentCatalog.Id.LongRange, AugmentCatalog.Id.SwiftBullet);
        Invoke(shooting, "AdvanceBurst", now + 1.0);
        var bullets = (IList)GetField(shooting, "bullets");
        Check(bullets.Count == 3, "증강 선택 뒤 기존 원 점사 세 발 완료");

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


    // 공격 제한 직전 입력의 단일 소비와 만료 및 취소 검증
    private static void VerifyBufferedAttackInput(PlayerRoomState source)
    {
        // 실제 프리팹의 입력 보관부터 첫 발 생성까지 같은 경로 사용
        var shooting = source.GetComponent<WaitRoomPlayerShooting>();
        double now = runner.SimulationTime;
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
}
#endif
