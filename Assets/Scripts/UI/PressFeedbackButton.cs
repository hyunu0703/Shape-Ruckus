using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 버튼의 입력 영역을 유지하며 배경과 라벨에 눌림 효과 적용
/// </summary>
public sealed class PressFeedbackButton : Button
{
    // 표시 영역 배율과 전환 시간
    [Range(0.01f, 1f)]
    [SerializeField] private float pressedScale = 0.96f;
    [Min(0f)]
    [SerializeField] private float pressDuration = 0.05f;
    [Min(0f)]
    [SerializeField] private float releaseDuration = 0.08f;
    [SerializeField] private RectTransform visualRoot;

    // 표시 영역과 입력 완료 상태
    private RectTransform visual;
    private float targetScale = 1f;
    private bool isAnimatingScale;
    private bool isActivationPending;
    private bool isSubmitPressed;
    internal bool InvokeImmediately { get; set; }


    // 클릭 영역과 분리된 표시 영역 확인
    protected override void Awake()
    {
        base.Awake();

        // 색상 대상과 별도의 표시 루트를 지정한 버튼의 계층 확인
        if (targetGraphic != null)
        {
            var scaleTarget = this.visualRoot != null ? this.visualRoot : targetGraphic.rectTransform;

            if (scaleTarget.parent == transform && targetGraphic.transform.IsChildOf(scaleTarget))
            {
                this.visual = scaleTarget;
                return;
            }
        }

        Debug.LogError("PressFeedbackButton의 자식 표시 영역 또는 Target Graphic 참조 누락", this);
    }


    // uGUI 버튼 상태를 색상과 표시 크기에 반영
    protected override void DoStateTransition(SelectionState state, bool instant)
    {
        // 키보드 제출 중에도 포인터와 같은 색상 및 크기 상태 사용
        SelectionState visualState = this.isSubmitPressed && state != SelectionState.Disabled
            ? SelectionState.Pressed
            : state;
        base.DoStateTransition(visualState, instant);

        if (!Application.isPlaying || !isActiveAndEnabled || this.visual == null)
        {
            return;
        }

        this.targetScale = visualState == SelectionState.Pressed ? this.pressedScale : 1f;

        // 현재 전환을 마친 뒤 최신 배율로 이어서 재생
        if (!this.isAnimatingScale && this.visual.localScale.x != this.targetScale)
        {
            this.isAnimatingScale = true;
            StartCoroutine(AnimateScale());
        }
    }


    // 표시 크기를 시간 배율과 무관하게 부드럽게 전환
    private IEnumerator AnimateScale()
    {
        // 짧게 클릭해도 축소를 끝낸 뒤 복귀하도록 현재 구간 목적지 보관
        while (this.visual.localScale.x != this.targetScale)
        {
            float from = this.visual.localScale.x;
            float to = this.targetScale;
            float duration = to < from ? this.pressDuration : this.releaseDuration;
            float elapsed = 0f;

            while (elapsed < duration)
            {
                yield return null;
                elapsed += Time.unscaledDeltaTime;
                this.visual.localScale = Vector3.one * Mathf.SmoothStep(from, to, elapsed / duration);
            }

            this.visual.localScale = Vector3.one * to;
        }

        this.isAnimatingScale = false;
    }


    // 복귀 중 중복으로 누른 포인터 입력 차단
    public override void OnPointerDown(PointerEventData eventData)
    {
        // 대기 중인 버튼 동작을 새 눌림 상태로 방해하지 않도록 보호
        if (!this.isActivationPending)
        {
            base.OnPointerDown(eventData);
        }
    }


    // 유효한 포인터 클릭의 동작을 복귀 이후로 예약
    public override void OnPointerClick(PointerEventData eventData)
    {
        // uGUI 기본 버튼과 동일하게 왼쪽 클릭만 사용
        if (eventData.button == PointerEventData.InputButton.Left)
        {
            QueueActivation(false);
        }
    }


    // 키보드와 게임패드 제출에 눌림 및 복귀 효과 적용
    public override void OnSubmit(BaseEventData eventData)
    {
        // 포인터를 사용하지 않는 제출에는 축소와 복귀 모두 재생
        ActivateWithFeedback();
    }


    // 단축키 입력에 제출과 동일한 표시 효과 적용
    internal void ActivateWithFeedback()
    {
        // 버튼 설정에 맞춰 눌림 효과와 클릭 동작 요청
        QueueActivation(true);
    }


    // 버튼 설정에 따라 입력을 즉시 전달하거나 효과 완료 후 전달
    private void QueueActivation(bool animatePress)
    {
        // 사용할 수 없는 버튼과 이미 예약된 버튼 입력 차단
        if (this.isActivationPending || !IsActive() || !IsInteractable())
        {
            return;
        }

        // 지연 없이 처리해야 하는 클릭은 눌림 효과 대기 없이 전달
        if (InvokeImmediately)
        {
            // 키보드 제출의 눌림 효과는 클릭 동작과 함께 재생
            if (animatePress && !this.isSubmitPressed)
            {
                StartCoroutine(PlaySubmitFeedback());
            }

            onClick.Invoke();
            return;
        }

        this.isActivationPending = true;
        StartCoroutine(ActivateAfterFeedback(animatePress));
    }


    // 색상 및 크기가 복귀한 뒤 기존 버튼 이벤트 실행
    private IEnumerator ActivateAfterFeedback(bool animatePress)
    {
        // 제출 입력에서 키를 뗄 포인터 이벤트 대신 눌림 구간 재생
        if (animatePress)
        {
            yield return PlaySubmitFeedback();
        }

        // 패널 닫기와 씬 이동을 포함한 기존 클릭 동작은 복귀 이후 실행
        yield return WaitForFeedback();
        this.isActivationPending = false;

        if (IsActive() && IsInteractable())
        {
            onClick.Invoke();
        }
    }


    // 키보드 제출의 눌림과 복귀 재생
    private IEnumerator PlaySubmitFeedback()
    {
        // 포인터를 떼는 이벤트가 없는 제출 입력의 눌림 상태 직접 관리
        this.isSubmitPressed = true;
        DoStateTransition(currentSelectionState, false);
        yield return WaitForFeedback();
        this.isSubmitPressed = false;
        DoStateTransition(currentSelectionState, false);
    }


    // 축소 및 복귀 배율과 Color Tint 페이드가 끝날 때까지 대기
    private IEnumerator WaitForFeedback()
    {
        // 클릭 시점의 색상 전환 시간과 실제 크기 애니메이션 완료를 함께 확인
        float tintDuration = transition == Transition.ColorTint ? colors.fadeDuration : 0f;
        float finishTime = Time.unscaledTime + tintDuration;

        while (this.isAnimatingScale || Time.unscaledTime < finishTime)
        {
            yield return null;
        }
    }


    // 씬 전환이나 팝업 닫기로 비활성화될 때 표시 크기 복구
    protected override void OnDisable()
    {
        // 숨겨진 버튼의 예약 동작 취소 및 입력 상태 초기화
        StopAllCoroutines();
        this.isActivationPending = false;
        this.isSubmitPressed = false;
        this.isAnimatingScale = false;
        this.targetScale = 1f;
        base.OnDisable();

        if (Application.isPlaying && this.visual != null)
        {
            this.visual.localScale = Vector3.one;
        }
    }
}
