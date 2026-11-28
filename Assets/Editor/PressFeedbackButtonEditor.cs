using UnityEditor;
using UnityEditor.UI;

/// <summary>
/// 기본 버튼 Inspector에 눌림 크기와 전환 시간 설정 표시
/// </summary>
[CustomEditor(typeof(PressFeedbackButton))]
[CanEditMultipleObjects]
internal sealed class PressFeedbackButtonEditor : ButtonEditor
{
    // 기본 버튼 설정과 함께 눌림 효과 설정 표시
    public override void OnInspectorGUI()
    {
        // uGUI 색상과 클릭 이벤트 Inspector 유지
        base.OnInspectorGUI();

        // 다중 선택과 Undo를 지원하는 직렬화 필드로 효과 설정 편집
        serializedObject.Update();
        EditorGUILayout.Space();
        EditorGUILayout.LabelField("Press Feedback", EditorStyles.boldLabel);
        EditorGUILayout.PropertyField(serializedObject.FindProperty("pressedScale"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("pressDuration"));
        EditorGUILayout.PropertyField(serializedObject.FindProperty("releaseDuration"));
        serializedObject.ApplyModifiedProperties();
    }
}
