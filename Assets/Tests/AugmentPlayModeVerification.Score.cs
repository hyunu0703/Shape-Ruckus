#if UNITY_EDITOR
using System;
using System.IO;
using Fusion;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 실제 게임 씬과 Fusion 플레이에서 경험치 점수 및 상위 다섯 행 검증
/// </summary>
public static partial class AugmentPlayModeVerification
{
    // 점수 검증의 플레이 모드 전환 상태
    private const string ScorePendingKey = "GamePlayScoreVerification.Pending";


    // 실제 게임 씬을 여는 배치 검증 진입점
    public static void RunScore()
    {
        // 사용자 편집 세션에서 자동 플레이 전환 차단
        if (!Application.isBatchMode)
        {
            throw new InvalidOperationException("배치 모드 전용 점수 검증");
        }

        EditorSceneManager.OpenScene("Assets/Scenes/GamePlay.unity");
        SessionState.SetBool(ScorePendingKey, true);
        EditorApplication.EnterPlaymode();
    }


    // 도메인 재로드 이후 점수 검증 콜백 연결
    [InitializeOnLoadMethod]
    private static void InitializeScoreVerification()
    {
        // 중복 구독 없이 독립 검증 수명 복구
        EditorApplication.playModeStateChanged -= OnScorePlayModeChanged;
        EditorApplication.playModeStateChanged += OnScorePlayModeChanged;
    }


    // 점수 검증의 플레이 진입과 배치 종료 처리
    private static void OnScorePlayModeChanged(PlayModeStateChange state)
    {
        // 다른 통합 검증과 독립된 실행 요청만 처리
        if (!SessionState.GetBool(ScorePendingKey, false))
        {
            return;
        }

        if (state == PlayModeStateChange.EnteredPlayMode)
        {
            VerifyScoreAsync();
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            SessionState.SetBool(ScorePendingKey, false);
            EditorApplication.Exit(SessionState.GetInt(ExitKey, 1));
        }
    }


    // 실제 획득과 성장 및 순위 갱신 경로 검증
    private static async void VerifyScoreAsync()
    {
        // 실패 시에도 결과 기록과 배치 종료 보장
        int exitCode = 1;
        Application.logMessageReceived += CountErrors;

        try
        {
            await StartRunner();
            GamePlayHud hud = UnityEngine.Object.FindFirstObjectByType<GamePlayHud>();
            Check(hud != null, "실제 GamePlay 씬 HUD 연결");
            SetField(hud, "session", session);
            hud.enabled = false;
            var names = (TMP_Text[])GetField(hud, "leaderboardNames");
            var scores = (TMP_Text[])GetField(hud, "leaderboardScores");
            Check(names.Length == 5 && scores[4].text == "-", "빈 순위까지 다섯 행 표시");
            var panel = (RectTransform)names[0].transform.parent;
            Check(panel.anchorMin == new Vector2(0f, 1f) && panel.pivot == new Vector2(0f, 1f), "좌측 상단 기준점 연결");

            // 실제 프리팹 여섯 명을 고유 식별자로 등록
            for (int index = 0; index < 6; index++)
            {
                int playerIndex = index;
                NetworkObject instance = runner.Spawn(prefab, new Vector3(20f + index * 10f, 0f),
                    onBeforeSpawned: (source, obj) => obj.GetComponent<PlayerRoomState>().Initialize(PlayerRef.FromIndex(playerIndex)));
                PlayerRoomState participant = instance.GetComponent<PlayerRoomState>();
                Players.Add(participant);
                SetProperty(participant, "Nickname", (NetworkString<_32>)($"플레이어{index + 1}"));
                Check(participant.Score == 0, "경험치 획득 전 점수 0");

                for (int count = 0; count < index; count++)
                {
                    participant.AddExperience();
                }
            }

            // 실제 사망 드랍 접촉으로 경험치 한 개와 500점 지급
            PlayerRoomState collector = Players[0];
            NetworkObject orbPrefab = AssetDatabase.LoadAssetAtPath<NetworkObject>("Assets/Prefabs/PlayerDeathExperience.prefab");
            Scene pickupScene = SceneManager.CreateScene("ScorePickup");
            NetworkObject orb = runner.Spawn(orbPrefab, collector.transform.position, onBeforeSpawned: (source, obj) =>
            {
                // 스폰 시점에 정해지는 소속 맵이 대기실 참가자와 일치하도록 게임 씬 밖으로 먼저 이동
                SceneManager.MoveGameObjectToScene(obj.gameObject, pickupScene);
                obj.GetComponent<ExperienceBox>().InitializeDeathDrop();
            });
            SetField(orb.GetComponent<ExperienceBox>(), "dropDistance", 0.01f);
            await WaitUntil(() => collector.Experience == 1, 5f);
            Check(collector.Score == 500, "실제 경험치 접촉 획득당 500점 지급");
            collector.AddExperience();
            Check(collector.Experience == 2 && collector.Score == 1000, "연속 획득 시 경험치와 점수 동시 증가");
            await Wait(1.2f);
            collector.GetLevelProgress(out int level, out float progress, out float? remaining);
            Check(level == 2, "점수 배율과 독립된 기존 레벨 성장 유지");

            // 복제 상태 기반 정렬과 동점 순서 및 빈 행 복구 확인
            foreach (PlayerRoomState participant in Players)
            {
                SetProperty(participant, "IsInGame", (NetworkBool)true);
            }

            Invoke(hud, "UpdateLeaderboard", true, null);
            Check(names[0].text == "플레이어6" && scores[0].text == "2500", "여섯 명 중 최고 점수부터 표시");
            Check(names[3].text == "플레이어1" && names[4].text == "플레이어3", "동점 식별자 순서와 상위 다섯 명 제한");
            collector.ResetProgress(true);
            Check(collector.Score == 0 && collector.Experience == 0, "새 경기 초기화 시 점수와 경험치 초기화");
            Invoke(hud, "UpdateLeaderboard", true, null);
            Check(names[4].text == "플레이어2", "초기화된 점수에 따른 순위 재정렬");
            Invoke(hud, "UpdateLeaderboard", false, null);
            Check(names[0].text == "-" && scores[4].text == "-", "경기 이탈 시 이전 참가자 표시 정리");
            Check(errorCount == 0, "플레이 중 오류 로그 없음");
            exitCode = 0;
        }
        catch (Exception exception)
        {
            Results.Add("FAIL " + exception);
            Debug.LogException(exception);
        }
        finally
        {
            // 오류 수집 해제와 결과 저장 후 편집 모드 복귀
            Application.logMessageReceived -= CountErrors;
            ClearPlayers();
            Directory.CreateDirectory("Logs");
            File.WriteAllLines("Logs/GamePlayScoreVerification.txt", Results, new System.Text.UTF8Encoding(false));
            SessionState.SetInt(ExitKey, exitCode);
            EditorApplication.ExitPlaymode();
        }
    }
}
#endif
