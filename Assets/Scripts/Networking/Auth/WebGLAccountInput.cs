using System.Runtime.InteropServices;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;

/// <summary>
/// 계정 입력 전용 브라우저 텍스트 및 비밀번호 입력 연결
/// </summary>
[RequireComponent(typeof(TMP_InputField))]
public sealed class WebGLAccountInput : MonoBehaviour, IPointerClickHandler
{
#if UNITY_WEBGL && !UNITY_EDITOR
    // 브라우저 입력과 화면 좌표 참조
    private TMP_InputField field;
    private Canvas canvas;
    private readonly Vector3[] corners = new Vector3[4];
    private bool editing;
    private bool previousCapture;

    [DllImport("__Internal")] private static extern void SRAccountOpen(string receiver, string value, int password);
    [DllImport("__Internal")] private static extern void SRAccountRect(string receiver, float x, float y, float width, float height);
    [DllImport("__Internal")] private static extern void SRAccountClose(string receiver);


    // 이름 필터와 분리된 계정 입력 준비
    private void Awake()
    {
        // 고유 수신 이름 지정과 TMP 중복 키보드 차단
        gameObject.name = "AccountInput_" + GetInstanceID();
        this.field = GetComponent<TMP_InputField>();
        this.canvas = GetComponentInParent<Canvas>();
        this.field.readOnly = true;
        this.field.shouldHideSoftKeyboard = true;
        this.field.onSelect.AddListener(BeginEdit);
        this.field.onDeselect.AddListener(EndEdit);
    }


    // 터치 입력에서 브라우저 키보드 표시
    private void BeginEdit(string unused)
    {
        // 중복 입력창과 잠긴 입력의 편집 차단
        if (this.editing || !this.field.IsInteractable())
        {
            return;
        }

        this.editing = true;
        this.previousCapture = WebGLInput.captureAllKeyboardInput;
        WebGLInput.captureAllKeyboardInput = false;
        SRAccountOpen(gameObject.name, this.field.text, this.field.inputType == TMP_InputField.InputType.Password ? 1 : 0);
        UpdateRect();
    }


    // 편집 중 입력 위치와 사용 가능 여부 동기화
    private void LateUpdate()
    {
        // 편집 중인 입력에만 좌표 갱신 수행
        if (!this.editing)
        {
            return;
        }

        if (!this.field.IsInteractable())
        {
            EndEdit("");
            return;
        }

        UpdateRect();
    }


    // TMP 입력 영역을 브라우저 canvas 비율로 전달
    private void UpdateRect()
    {
        // Overlay 및 카메라 canvas의 화면 좌표 계산
        Camera camera = this.canvas.renderMode == RenderMode.ScreenSpaceOverlay ? null : this.canvas.worldCamera;
        this.field.textViewport.GetWorldCorners(this.corners);
        Vector2 min = RectTransformUtility.WorldToScreenPoint(camera, this.corners[0]);
        Vector2 max = RectTransformUtility.WorldToScreenPoint(camera, this.corners[2]);
        SRAccountRect(gameObject.name, min.x / Screen.width, 1f - max.y / Screen.height,
            (max.x - min.x) / Screen.width, (max.y - min.y) / Screen.height);
    }


    // 비밀번호 원문을 정규화하거나 자르지 않고 전달
    [UnityEngine.Scripting.Preserve]
    public void OnAccountValue(string value)
    {
        // 닉네임 검증과 별개인 원문 계정 입력 반영
        this.field.text = value;
    }


    // 브라우저 Enter를 기존 TMP 제출 이벤트에 전달
    [UnityEngine.Scripting.Preserve]
    public void OnAccountSubmit(string unused)
    {
        // 키보드 캡처 복원 후 버튼과 같은 제출 경로 호출
        EndEdit("");
        this.field.onSubmit.Invoke(this.field.text);
    }


    // 브라우저 포커스 해제 반영
    [UnityEngine.Scripting.Preserve]
    public void OnAccountBlur(string unused)
    {
        // DOM 입력을 제거하고 Unity 키보드 제어 복원
        EndEdit("");
    }


    // 입력창 폐기와 브라우저 원문 제거
    private void EndEdit(string unused)
    {
        // 종료된 편집의 중복 정리 차단
        if (!this.editing)
        {
            return;
        }

        this.editing = false;
        SRAccountClose(gameObject.name);
        WebGLInput.captureAllKeyboardInput = this.previousCapture;
    }


    // 패널 이동 시 DOM 비밀번호 잔류 차단
    private void OnDisable()
    {
        // 숨겨진 패널에 연결된 입력창 정리
        EndEdit("");
    }


    // 파괴되는 입력의 이벤트 해제
    private void OnDestroy()
    {
        // 편집 정리 후 TMP 구독 해제
        EndEdit("");
        this.field.onSelect.RemoveListener(BeginEdit);
        this.field.onDeselect.RemoveListener(EndEdit);
    }
#endif


    // 선택된 입력을 다시 터치한 경우 편집 재개
    public void OnPointerClick(PointerEventData eventData)
    {
#if UNITY_WEBGL && !UNITY_EDITOR
        // 브라우저 제스처 안에서 키보드 열기
        BeginEdit("");
#endif
    }
}
