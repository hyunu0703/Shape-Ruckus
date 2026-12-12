using System;
using System.IO;
using System.Reflection;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 임시 프로젝트의 Start Inspector 및 실제 Editor 플레이 경로 검사
/// </summary>
[InitializeOnLoad]
public static class UnityVerification
{
    // 도메인 재로드 사이 검증 단계 보관
    private const string StageKey = "StartAuthVerificationStage";
    private static double deadline;


    // 플레이 모드 재로드 이후 검증 재개
    static UnityVerification()
    {
        // 실행 중인 검증에만 Editor 업데이트 연결
        if (SessionState.GetInt(StageKey, 0) > 0)
        {
            deadline = EditorApplication.timeSinceStartup + 60;
            EditorApplication.update += Tick;
        }
    }


    // Start 씬 직렬화 참조 확인 및 플레이 모드 시작
    public static void Run()
    {
        try
        {
            // 저장 없이 실제 Start 씬 로드
            EditorSceneManager.OpenScene("Assets/Scenes/Start.unity");
            var ui = UnityEngine.Object.FindFirstObjectByType<StartMenuUI>();
            Require(ui != null, "StartMenuUI missing");

            foreach (FieldInfo field in typeof(StartMenuUI).GetFields(BindingFlags.Instance | BindingFlags.NonPublic))
            {
                if (field.GetCustomAttribute<SerializeField>() != null && typeof(UnityEngine.Object).IsAssignableFrom(field.FieldType))
                {
                    Require((UnityEngine.Object)field.GetValue(ui) != null, "Inspector reference: " + field.Name);
                }
            }

            Require(Field<TMP_InputField>(ui, "loginPassword").contentType == TMP_InputField.ContentType.Password, "Password serialization");
            Debug.Log("START_AUTH_INSPECTOR_PASS");
            SessionState.SetInt(StageKey, 1);
            deadline = EditorApplication.timeSinceStartup + 60;
            EditorApplication.update -= Tick;
            EditorApplication.update += Tick;
            EditorApplication.isPlaying = true;
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
            EditorApplication.Exit(1);
        }
    }


    // 실제 UI 버튼 및 Enter와 실패 복구 확인
    private static void Tick()
    {
        try
        {
            // 도메인 전환이나 Start 실행 이전 프레임 대기
            int stage = SessionState.GetInt(StageKey, 0);

            if (EditorApplication.timeSinceStartup > deadline)
            {
                throw new Exception("Play verification timeout");
            }

            if (stage == 2 && !EditorApplication.isPlaying && !EditorApplication.isPlayingOrWillChangePlaymode)
            {
                SessionState.SetInt(StageKey, 0);
                EditorApplication.update -= Tick;
                Debug.Log("START_AUTH_PLAY_PASS");

                if (SessionState.GetBool("StartAuthBuildAfterVerification", false))
                {
                    SessionState.SetBool("StartAuthBuildAfterVerification", false);
                    BuildWebGL();
                    return;
                }

                EditorApplication.Exit(0);
                return;
            }

            if (stage != 1 || !EditorApplication.isPlaying || SharedSession.Instance == null)
            {
                return;
            }

            var ui = UnityEngine.Object.FindFirstObjectByType<StartMenuUI>();

            if (ui == null || !Field<GameObject>(ui, "loginPanel").activeSelf)
            {
                return;
            }

            Require(ui.enabled, "UI disabled");
            Require(!Field<GameObject>(ui, "signupPanel").activeSelf && !Field<GameObject>(ui, "nicknamePopup").activeSelf, "Single first panel");
            Require(!SharedSession.Instance.HasNickname && SharedSession.Instance.Runner == null, "No anonymous Photon");
            Field<Button>(ui, "openSignup").onClick.Invoke();
            Require(Field<GameObject>(ui, "signupPanel").activeSelf && !Field<GameObject>(ui, "loginPanel").activeSelf, "Signup navigation");
            Field<TMP_InputField>(ui, "signupId").text = "localtest";
            Field<TMP_InputField>(ui, "signupPassword").text = "local-test-password";
            Field<TMP_InputField>(ui, "signupPassword").onSubmit.Invoke("unused");
            Require(Field<TMP_InputField>(ui, "signupPassword").text == "", "Password cleanup");
            Require(Field<Button>(ui, "createAccount").interactable, "Failure unlock");
            Require(Field<TMP_Text>(ui, "signupError").text.Contains("WebGL"), "Editor fail closed");
            Field<Button>(ui, "back").onClick.Invoke();
            Require(Field<GameObject>(ui, "loginPanel").activeSelf, "Back to login");
            Require(SharedSession.Instance.Auth.Uid == "" && SharedSession.Instance.Nickname == "", "Account cleanup");
            Require(SharedSession.AuthErrorMessage("NICKNAME_TAKEN") == "이미 있는 닉네임입니다.", "Nickname duplicate message");

            // 클라이언트와 서버의 대표 닉네임 판정 대조
            foreach (string line in File.ReadAllLines("name-vectors.tsv"))
            {
                string[] vector = line.Split('\t');
                bool accepted = OnlineNameRules.TryValidate(vector[0], true, out _, out _);
                Require(accepted == bool.Parse(vector[1]), "Name policy mismatch: " + vector[0]);
            }

            SessionState.SetInt(StageKey, 2);
            EditorApplication.isPlaying = false;
        }
        catch (Exception exception)
        {
            SessionState.SetInt(StageKey, 0);
            Debug.LogException(exception);
            EditorApplication.Exit(1);
        }
    }


    // 검증용 비공개 Scene 필드 조회
    private static T Field<T>(StartMenuUI ui, string name)
    {
        // 실제 직렬화된 참조 사용
        return (T)typeof(StartMenuUI).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic).GetValue(ui);
    }


    // 임시 복사본에서 WebGL 조건부 컴파일 및 브리지 링크 확인
    public static void BuildWebGL()
    {
        // 기존 빌드 씬 목록을 유지하고 임시 출력에만 쓰기
        var scenes = new System.Collections.Generic.List<string>();

        foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
        {
            if (scene.enabled)
            {
                scenes.Add(scene.path);
            }
        }

        BuildReport report = BuildPipeline.BuildPlayer(scenes.ToArray(), "../StartAuthWebGL", BuildTarget.WebGL, BuildOptions.Development);
        Debug.Log("START_AUTH_WEBGL_" + report.summary.result);
        EditorApplication.Exit(report.summary.result == BuildResult.Succeeded ? 0 : 1);
    }


    // 최종 소스의 플레이 검사 후 같은 복사본에서 WebGL 빌드
    public static void VerifyAndBuild()
    {
        // 플레이 종료 후 빌드 단계 예약
        SessionState.SetBool("StartAuthBuildAfterVerification", true);
        Run();
    }


    // 실패한 검증을 batchmode 종료 코드로 전달
    private static void Require(bool condition, string message)
    {
        // 검증 실패 즉시 원인 전달
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
