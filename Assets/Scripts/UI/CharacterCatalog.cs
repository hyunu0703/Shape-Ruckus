using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// 메인 메뉴에서 시작 캐릭터의 아트와 도감 정보를 탐색하는 캐러셀
/// </summary>
public sealed class CharacterCatalog : MonoBehaviour
{
    /// <summary>
    /// 같은 캐릭터의 아트와 정보 카드 연결
    /// </summary>
    [System.Serializable]
    private sealed class Entry
    {
        // 캐릭터별 표시 참조
        [SerializeField] private Image portrait;
        [SerializeField] private GameObject information;

        public Image Portrait => this.portrait;
        public GameObject Information => this.information;
    }

    // 씬에 구성된 시작 캐릭터와 탐색 버튼
    [SerializeField] private Entry[] entries;
    [SerializeField] private PressFeedbackButton previousButton;
    [SerializeField] private PressFeedbackButton nextButton;
    private int selectedIndex;
    private bool isReady;

    // 메인 메뉴 기준 해상도와 안쪽 배치 영역
    private const float ReferenceWidth = 1280f;
    private const float ReferenceHeight = 720f;
    [SerializeField] private RectTransform layout;
    private RectTransform viewport;

    // 아트가 한 화면씩 좌우로 이동하는 위치와 시간
    private const float TransitionDuration = 0.12f;
    [SerializeField] private RectTransform portraitViewport;
    private float slidePosition;
    private float slideOrigin;
    private float slideDestination;
    private float transitionTime;


    // 화면을 열기 전에 도감 연결 확인
    private void Awake()
    {
        // 탐색 버튼과 표시 가능한 캐릭터 구성 확인
        this.viewport = transform as RectTransform;

        if (this.viewport == null || this.layout == null || this.portraitViewport == null ||
            this.previousButton == null || this.nextButton == null ||
            this.entries == null || this.entries.Length == 0)
        {
            Debug.LogError("CharacterCatalog의 캐릭터 또는 탐색 버튼 참조 누락", this);
            enabled = false;
            return;
        }

        foreach (var entry in this.entries)
        {
            if (entry == null || entry.Portrait == null || entry.Information == null)
            {
                Debug.LogError("CharacterCatalog의 아트 또는 정보 카드 참조 누락", this);
                enabled = false;
                return;
            }
        }

        // 눌림 효과 재생 중에도 캐릭터 선택을 즉시 전달
        this.previousButton.InvokeImmediately = true;
        this.nextButton.InvokeImmediately = true;
        this.isReady = true;
    }


    // 표시 상태 초기화 및 탐색 버튼 연결
    private void OnEnable()
    {
        // 현재 선택 표시와 활성 상태의 버튼 입력 연결
        UpdateLayout();
        this.slidePosition = this.selectedIndex;
        this.slideDestination = this.selectedIndex;
        UpdatePortraitPositions();

        for (int index = 0; index < this.entries.Length; index++)
        {
            this.entries[index].Information.SetActive(index == this.selectedIndex);
        }

        this.previousButton.gameObject.SetActive(this.entries.Length > 1);
        this.nextButton.gameObject.SetActive(this.entries.Length > 1);
        this.previousButton.onClick.AddListener(SelectPrevious);
        this.nextButton.onClick.AddListener(SelectNext);
    }


    // 도감 비활성화 시 버튼 구독 해제
    private void OnDisable()
    {
        // 초기화 실패나 씬 종료 중 이미 제거된 버튼 제외
        if (!this.isReady)
        {
            return;
        }

        if (this.previousButton != null)
        {
            this.previousButton.onClick.RemoveListener(SelectPrevious);
        }

        if (this.nextButton != null)
        {
            this.nextButton.onClick.RemoveListener(SelectNext);
        }
    }


    // 화면 크기에 맞춰 도감의 아트와 카드 비율 유지
    private void OnRectTransformDimensionsChange()
    {
        // 프리팹 초기화 전에 발생하는 크기 알림 제외
        if (this.isReady && isActiveAndEnabled)
        {
            UpdateLayout();
        }
    }


    // 기준 배치를 메인 메뉴 안에 맞춤
    private void UpdateLayout()
    {
        // 세로와 가로 중 작은 배율로 카드와 아트 및 화살표를 함께 조정
        var size = this.viewport.rect.size;
        float scale = Mathf.Min(size.x / ReferenceWidth, size.y / ReferenceHeight);
        this.layout.localScale = Vector3.one * scale;
    }


    // 하단 도감 버튼에서 화면 안의 탐색 컨트롤에 포커스 이동
    public void Focus()
    {
        // 탐색할 캐릭터가 여럿일 때 오른쪽 화살표 선택
        if (isActiveAndEnabled && this.entries.Length > 1)
        {
            this.nextButton.Select();
        }
    }


    // 키 입력 수집 및 재생 중인 슬라이드 갱신
    private void Update()
    {
        // 현재 이동 갱신 후 전환 도중에도 새 키 입력 수집
        if (this.slidePosition != this.slideDestination)
        {
            AdvanceSlide();
        }

        var keyboard = Keyboard.current;

        if (keyboard == null)
        {
            return;
        }

        bool previousPressed = keyboard.aKey.wasPressedThisFrame;
        bool nextPressed = keyboard.dKey.wasPressedThisFrame;

        if (previousPressed != nextPressed)
        {
            // 단축키 입력을 해당 화살표의 눌림 효과와 클릭 동작에 전달
            var arrow = previousPressed ? this.previousButton : this.nextButton;
            arrow.ActivateWithFeedback();
        }
    }


    // 왼쪽 화살표 입력을 이전 캐릭터 요청으로 전달
    private void SelectPrevious()
    {
        BeginSlide(-1);
    }


    // 오른쪽 화살표 입력을 다음 캐릭터 요청으로 전달
    private void SelectNext()
    {
        BeginSlide(1);
    }


    // 현재 위치에서 이동 목표를 입력 방향으로 한 칸 변경
    private void BeginSlide(int direction)
    {
        // 탐색할 캐릭터가 하나면 이동 생략
        int count = this.entries.Length;

        if (count < 2)
        {
            return;
        }

        // 도중에 다시 눌러도 현재 아트 위치에서 이어서 이동
        this.slideOrigin = this.slidePosition;
        this.slideDestination += direction;
        this.transitionTime = 0f;

        // 정보 카드는 입력 시점의 새 선택으로 갱신
        this.entries[this.selectedIndex].Information.SetActive(false);
        this.selectedIndex = (this.selectedIndex + direction + count) % count;
        this.entries[this.selectedIndex].Information.SetActive(true);
    }


    // 현재 아트 위치를 선택한 위치까지 부드럽게 이동
    private void AdvanceSlide()
    {
        // 시간 배율과 무관하게 이동 위치 보간
        this.transitionTime += Time.unscaledDeltaTime;
        float progress = Mathf.Clamp01(this.transitionTime / TransitionDuration);
        this.slidePosition = Mathf.SmoothStep(this.slideOrigin, this.slideDestination, progress);

        if (this.slidePosition == this.slideDestination)
        {
            // 같은 화면 위치에서 이동 좌표를 실제 목록 범위로 정리
            this.slidePosition = this.selectedIndex;
            this.slideDestination = this.selectedIndex;
        }

        UpdatePortraitPositions();
    }


    // 나란히 배치된 아트의 위치를 갱신하고 보이는 아트 활성화
    private void UpdatePortraitPositions()
    {
        // 뷰포트 너비만큼 이동하며 목록 끝의 순환은 화면 밖에서 처리
        int count = this.entries.Length;
        float halfCount = count * 0.5f;
        float spacing = this.portraitViewport.rect.width;

        for (int index = 0; index < count; index++)
        {
            float offset = Mathf.Repeat(index - this.slidePosition + halfCount, count) - halfCount;
            var portrait = this.entries[index].Portrait.rectTransform;
            portrait.anchoredPosition = new Vector2(offset * spacing, portrait.anchoredPosition.y);
            portrait.gameObject.SetActive(Mathf.Abs(offset) < 1f);
        }
    }
}
