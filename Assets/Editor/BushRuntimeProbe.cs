using System;
using System.IO;
using System.Reflection;
using System.Text;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 실행 중 수풀 참조와 은신 상태를 읽기만 하는 임시 진단
/// </summary>
[InitializeOnLoad]
public static class BushRuntimeProbe
{
    // 진단 빈도 제한
    private static double nextRead;


    // 편집기 갱신에 진단 등록
    static BushRuntimeProbe()
    {
        // 컴파일 후 현재 상태 조회
        EditorApplication.update += ReadState;
    }


    // 씬과 플레이어의 실제 은신 상태 기록
    private static void ReadState()
    {
        // 매 프레임 조회를 피하는 진단 주기 제한
        if (EditorApplication.timeSinceStartup < nextRead)
        {
            return;
        }

        nextRead = EditorApplication.timeSinceStartup + 2.0;
        var text = new StringBuilder();
        text.AppendLine("Playing=" + Application.isPlaying);
        SharedSession session = SharedSession.Instance;
        text.AppendLine("Session=" + (session != null));

        if (session != null)
        {
            text.AppendLine("Screen=" + session.CurrentScreen);
            text.AppendLine("Area=" + ReadProperty(session, "CurrentBushArea"));
        }

        for (int index = 0; index < SceneManager.sceneCount; index++)
        {
            Scene scene = SceneManager.GetSceneAt(index);
            text.AppendLine("Scene=" + scene.path + " Loaded=" + scene.isLoaded);
        }

        foreach (PlayerBushArea area in UnityEngine.Object.FindObjectsByType<PlayerBushArea>(FindObjectsSortMode.None))
        {
            text.AppendLine("BushArea=" + area.name + " Enabled=" + area.enabled);

            foreach (SpriteRenderer sprite in area.GetComponentsInChildren<SpriteRenderer>())
            {
                text.AppendLine("Bush=" + sprite.name + " Bounds=" + sprite.bounds + " Alpha=" + sprite.color.a);
            }
        }

        foreach (WaitRoomPlayerHealth health in UnityEngine.Object.FindObjectsByType<WaitRoomPlayerHealth>(FindObjectsSortMode.None))
        {
            text.AppendLine("Health=" + health.name + " Pos=" + health.transform.position + " Combat=" + ReadProperty(health, "CombatPosition") +
                " InRoom=" + ReadProperty(health, "IsInWaitRoom") + " Concealed=" + ReadProperty(health, "IsConcealedInBush"));
        }

        // 기존 객체 상태 변경 없이 프로젝트 내부 임시 파일에 결과 기록
        File.WriteAllText("Temp/BushRuntimeProbe.txt", text.ToString(), new UTF8Encoding(false));
    }


    // 제품 API를 늘리지 않고 상태 프로퍼티 조회
    private static object ReadProperty(object target, string name)
    {
        // 초기화 전 네트워크 속성 오류도 진단 문자열로 보존
        try
        {
            return target.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).GetValue(target);
        }
        catch (Exception exception)
        {
            return exception.GetBaseException().Message;
        }
    }
}