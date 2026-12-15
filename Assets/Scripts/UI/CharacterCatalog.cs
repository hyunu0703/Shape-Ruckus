using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// 메인 메뉴에서 시작 캐릭터를 탐색하고 선택과 표정을 표시하는 캐러셀
/// </summary>
public sealed class CharacterCatalog : MonoBehaviour
{
    /// <summary>
    /// 캐릭터별 초상화와 정보 카드 연결 및 미리보기 표정 보관
    /// </summary>
    [System.Serializable]
    private sealed class Entry
    {
        // 캐릭터별 표시 참조
        [SerializeField] private Image portrait;
        [SerializeField] private GameObject information;
        [SerializeField] private Image expressionOverlay;
        [SerializeField] private GameObject lockIcon;

        // 서버 지갑에 기록되는 캐릭터 상품 번호
        [SerializeField] private string itemId;

        // 도형별 로컬 표정 저장
        [SerializeField] private string expressionPreferenceKey;
        private int expressionIndex;

        public Image Portrait => this.portrait;
        public GameObject Information => this.information;
        public Image ExpressionOverlay => this.expressionOverlay;
        public GameObject LockIcon => this.lockIcon;
        public string ItemId => this.itemId;
        public string ExpressionPreferenceKey => this.expressionPreferenceKey;
        public int ExpressionIndex => this.expressionIndex;


        // 사용할 수 있는 저장 표정 복원
        public void RestoreExpression(Sprite[] expressions, int index)
        {
            // 보유 확인을 마친 순서를 미리보기 오버레이에 반영
            this.expressionIndex = index;
            this.expressionOverlay.sprite = expressions[index];
        }


        // 미보유 캐릭터를 검은 실루엣과 잠금 아이콘으로 표시
        public void SetLocked(bool isLocked)
        {
            // 본체는 윤곽만 남기고 얼굴은 숨김
            this.portrait.color = isLocked ? Color.black : Color.white;
            this.expressionOverlay.gameObject.SetActive(!isLocked);
            this.lockIcon.SetActive(isLocked);
        }


        // 도형에 저장된 표정 순서 조회
        public int GetSavedExpressionIndex(Sprite[] expressions)
        {
            // 이름으로 저장된 표정 검색 및 누락 시 목록 첫 표정 사용
            string spriteName = PlayerPrefs.GetString(this.expressionPreferenceKey);
            int savedIndex = System.Array.FindIndex(expressions, expression => expression.name == spriteName);
            return Mathf.Max(savedIndex, DefaultExpressionIndex);
        }


        // 고른 표정을 미리보기와 도형별 저장값에 적용
        public void SelectExpression(Sprite[] expressions, int index)
        {
            // 이미 적용한 표정의 중복 저장 방지
            if (this.expressionIndex == index)
            {
                return;
            }

            // 선택한 스프라이트를 해당 도형의 오버레이와 저장 키에 반영
            this.expressionIndex = index;
            Sprite expression = expressions[this.expressionIndex];
            this.expressionOverlay.sprite = expression;
            PlayerPrefs.SetString(this.expressionPreferenceKey, expression.name);
            PlayerPrefs.Save();
        }
    }

    // 씬에 구성된 시작 캐릭터와 탐색 버튼
    [SerializeField] private Entry[] entries;
    [SerializeField] private PressFeedbackButton previousButton;
    [SerializeField] private PressFeedbackButton nextButton;
    private int previewIndex;
    private bool isReady;

    // 확정 선택과 현재 미리보기의 표정 조작
    private const string SelectionPreferenceKey = "CharacterCatalog.SelectedCharacter";
    private const int NoCharacterSelected = -1;
    [SerializeField] private PressFeedbackButton selectButton;
    [SerializeField] private TMP_Text selectButtonLabel;
    [SerializeField] private Color selectedCharacterColor;
    [SerializeField] private Image selectButtonDepth;
    [SerializeField] private Color selectedDepthColor;
    [SerializeField] private PressFeedbackButton expressionButton;
    [SerializeField] private ExpressionPicker expressionPicker;
    [SerializeField] private Sprite[] expressions;
    internal int ExpressionCount => this.expressions?.Length ?? 0;
    private const int DefaultExpressionIndex = 0;
    private Color unselectedCharacterColor;
    private Color unselectedDepthColor;
    private int selectedIndex = NoCharacterSelected;
    internal bool HasSelectedCharacter => this.selectedIndex != NoCharacterSelected && IsCharacterOwned(this.selectedIndex);

    // 보유 상품 변경을 알리는 계정 세션
    private SharedSession session;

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


    // 상점과 도감에서 공유하는 표정 원본 조회
    internal Sprite GetExpressionSprite(int index)
    {
        // 도감의 직렬화 순서 그대로 상점 진열에 전달
        return this.expressions[index];
    }


    // 전투 캐릭터와 공유하는 도형 원본 조회
    internal Sprite GetShapeSprite(int index)
    {
        // 도감의 초상화와 같은 이미지 전달
        return this.entries[index].Portrait.sprite;
    }


    // 상점 진열 이미지와 같은 도형의 도감 순서 조회
    internal int FindShapeIndex(Sprite shape)
    {
        // 일치하는 초상화가 없으면 -1 전달
        return System.Array.FindIndex(this.entries, entry => entry.Portrait.sprite == shape);
    }


    // 서버 지갑에 기록되는 캐릭터 상품 번호 조회
    internal string GetCharacterItemId(int index)
    {
        return this.entries[index].ItemId;
    }


    // 서버 지갑에 기록되는 표정 상품 번호 조회
    internal string GetExpressionItemId(int index)
    {
        // 로컬 선택 저장값과 같은 스프라이트 이름 사용
        return this.expressions[index].name;
    }


    // 현재 계정의 캐릭터 보유 여부 조회
    internal bool IsCharacterOwned(int index)
    {
        return IsItemOwned(GetCharacterItemId(index));
    }


    // 현재 계정의 표정 보유 여부 조회
    internal bool IsExpressionOwned(int index)
    {
        // 첫 구매 캐릭터에도 얼굴이 필요하므로 목록 첫 표정은 기본 제공
        return index == DefaultExpressionIndex || IsItemOwned(GetExpressionItemId(index));
    }


    // 인증 세션이 보관한 서버 보유 목록 확인
    private static bool IsItemOwned(string itemId)
    {
        // 게임 씬의 도감 프리팹에서도 같은 영속 세션 조회
        SharedSession current = SharedSession.Instance;
        return current != null && current.Auth != null && current.Auth.OwnsItem(itemId);
    }


    // 초상화 크기를 1로 본 도형별 표정 위치 조회
    internal Vector2 GetExpressionOffset(int index)
    {
        // 도감에서 맞춘 얼굴 위치를 다른 표시 크기에도 같은 비율로 전달
        var entry = this.entries[index];
        return entry.ExpressionOverlay.rectTransform.anchoredPosition / entry.Portrait.rectTransform.sizeDelta;
    }


    // 화면 생성 없이 저장된 선택 도형과 표정 순서 조회
    internal bool TryGetSavedSelection(out int characterIndex, out int expressionIndex)
    {
        // 미선택과 미보유 저장값은 실패와 첫 도형으로 전달
        characterIndex = GetSavedCharacterIndex();
        bool hasSelection = characterIndex != NoCharacterSelected && IsCharacterOwned(characterIndex);
        characterIndex = hasSelection ? characterIndex : 0;
        expressionIndex = GetUsableExpressionIndex(this.entries[characterIndex]);
        return hasSelection;
    }


    // 이 기기에 저장된 캐릭터 순서 조회
    private int GetSavedCharacterIndex()
    {
        // 목록 범위를 벗어난 저장값은 미선택으로 처리
        int savedIndex = PlayerPrefs.GetInt(SelectionPreferenceKey, NoCharacterSelected);
        return savedIndex >= 0 && savedIndex < this.entries.Length ? savedIndex : NoCharacterSelected;
    }


    // 도형에 저장된 표정 중 현재 계정이 사용할 수 있는 순서 조회
    private int GetUsableExpressionIndex(Entry entry)
    {
        // 다른 계정에서 고른 미보유 표정은 기본 표정으로 대체
        int savedIndex = entry.GetSavedExpressionIndex(this.expressions);
        return IsExpressionOwned(savedIndex) ? savedIndex : DefaultExpressionIndex;
    }


    // 화면을 열기 전에 도감 연결 확인
    private void Awake()
    {
        // 캐릭터 표시와 조작에 필요한 참조 확인
        this.viewport = transform as RectTransform;

        if (this.viewport == null || this.layout == null || this.portraitViewport == null ||
            this.previousButton == null || this.nextButton == null ||
            this.selectButton == null || this.selectButton.targetGraphic == null ||
            this.selectButtonLabel == null || this.selectButtonDepth == null ||
            this.expressionButton == null || this.expressionPicker == null ||
            this.entries == null || this.entries.Length == 0 ||
            this.expressions == null || this.expressions.Length == 0)
        {
            Debug.LogError("CharacterCatalog의 캐릭터 또는 조작 버튼 참조 누락", this);
            enabled = false;
            return;
        }

        // 저장된 스프라이트 이름과 도형 키 및 상품 번호의 연결 검사
        var expressionNames = new HashSet<string>();

        foreach (var expression in this.expressions)
        {
            if (expression == null || !expressionNames.Add(expression.name))
            {
                Debug.LogError("CharacterCatalog의 표정 이미지 누락 또는 이름 중복", this);
                enabled = false;
                return;
            }
        }

        var preferenceKeys = new HashSet<string>();

        foreach (var entry in this.entries)
        {
            if (entry == null || entry.Portrait == null || entry.Portrait.sprite == null ||
                entry.Information == null || entry.ExpressionOverlay == null ||
                entry.LockIcon == null || string.IsNullOrWhiteSpace(entry.ItemId) ||
                string.IsNullOrWhiteSpace(entry.ExpressionPreferenceKey) ||
                !preferenceKeys.Add(entry.ExpressionPreferenceKey))
            {
                Debug.LogError("CharacterCatalog의 아트, 표정 또는 정보 카드 설정 누락", this);
                enabled = false;
                return;
            }
        }

        // 이전에 확정한 도형을 첫 미리보기로 복원하고 보유 여부는 표시 시점에 확인
        this.selectedIndex = GetSavedCharacterIndex();
        this.previewIndex = Mathf.Max(this.selectedIndex, 0);

        // 보유 표정 목록에서 선택 요청을 받을 패널 구성
        if (!this.expressionPicker.Initialize(this.expressions, SelectExpression))
        {
            enabled = false;
            return;
        }

        // 눌림 효과를 유지하며 입력 시점에 보던 캐릭터에 동작 적용
        this.previousButton.InvokeImmediately = true;
        this.nextButton.InvokeImmediately = true;
        this.selectButton.InvokeImmediately = true;
        this.expressionButton.InvokeImmediately = true;
        this.unselectedCharacterColor = this.selectButton.targetGraphic.color;
        this.unselectedDepthColor = this.selectButtonDepth.color;
        this.isReady = true;
    }


    // 표시 상태 초기화 및 탐색 버튼 연결
    private void OnEnable()
    {
        // 현재 미리보기 위치와 정보 카드 표시 복원
        UpdateLayout();
        this.slidePosition = this.previewIndex;
        this.slideDestination = this.previewIndex;
        UpdatePortraitPositions();

        for (int index = 0; index < this.entries.Length; index++)
        {
            this.entries[index].Information.SetActive(index == this.previewIndex);
        }

        // 보유 상태와 확정 선택 표시 및 활성 상태의 버튼 입력 연결
        RenderOwnership();
        this.previousButton.gameObject.SetActive(this.entries.Length > 1);
        this.nextButton.gameObject.SetActive(this.entries.Length > 1);
        this.previousButton.onClick.AddListener(SelectPrevious);
        this.nextButton.onClick.AddListener(SelectNext);
        this.selectButton.onClick.AddListener(SelectCharacter);
        this.expressionButton.onClick.AddListener(ToggleExpressionPicker);

        // 첫 실행의 세션 연결은 Start에서 처리
        if (this.session != null)
        {
            this.session.Changed += RenderOwnership;
        }
    }


    // 세션 초기화 이후 보유 상품 변경 구독
    private void Start()
    {
        // 세션 누락 오류는 MainMenuUI에서 안내하고 도감은 잠금 상태 유지
        this.session = SharedSession.Instance;

        if (this.session != null)
        {
            this.session.Changed += RenderOwnership;
            RenderOwnership();
        }
    }


    // 도감 비활성화 시 버튼 구독 해제
    private void OnDisable()
    {
        // 초기화 실패나 씬 종료 중 이미 제거된 버튼 제외
        if (!this.isReady)
        {
            return;
        }

        if (this.session != null)
        {
            this.session.Changed -= RenderOwnership;
        }

        if (this.previousButton != null)
        {
            this.previousButton.onClick.RemoveListener(SelectPrevious);
        }

        if (this.nextButton != null)
        {
            this.nextButton.onClick.RemoveListener(SelectNext);
        }

        if (this.selectButton != null)
        {
            this.selectButton.onClick.RemoveListener(SelectCharacter);
        }

        if (this.expressionButton != null)
        {
            this.expressionButton.onClick.RemoveListener(ToggleExpressionPicker);
        }

        // 메뉴가 다시 열릴 때 표정 패널을 닫힌 상태로 복원
        if (this.expressionPicker != null)
        {
            this.expressionPicker.HideImmediately();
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

        // 정보 카드와 선택 문구를 입력 시점의 새 미리보기로 갱신
        this.entries[this.previewIndex].Information.SetActive(false);
        this.previewIndex = (this.previewIndex + direction + count) % count;
        this.entries[this.previewIndex].Information.SetActive(true);
        RenderSelection();

        if (this.expressionPicker.IsOpen)
        {
            RefreshExpressionPicker();
        }
    }


    // 미리보기 캐릭터를 로비 선택으로 확정
    private void SelectCharacter()
    {
        // 목록에서 한 캐릭터만 확정 상태로 보관
        this.selectedIndex = this.previewIndex;
        RenderSelection();

        // 게임 씬과 다음 실행에서 사용할 선택 저장
        PlayerPrefs.SetInt(SelectionPreferenceKey, this.selectedIndex);
        PlayerPrefs.Save();
    }


    // 표정 변경 버튼으로 선택 패널 열기 또는 닫기
    private void ToggleExpressionPicker()
    {
        // 열기 직전에 현재 도형과 저장 표정을 목록에 반영
        if (!this.expressionPicker.IsOpen)
        {
            RefreshExpressionPicker();
        }

        this.expressionPicker.Toggle();
    }


    // 패널의 선택 요청을 현재 도형에 적용
    private void SelectExpression(int index)
    {
        // 미보유 표정의 선택 요청 차단
        if (!IsExpressionOwned(index))
        {
            return;
        }

        // 미리보기 도형의 저장값을 갱신한 뒤 선택 테두리에 반영
        var entry = this.entries[this.previewIndex];
        entry.SelectExpression(this.expressions, index);
        this.expressionPicker.MarkSelected(entry.ExpressionIndex);
    }


    // 패널용 도형과 현재 저장 표정 전달
    private void RefreshExpressionPicker()
    {
        // 캐러셀이 보유한 현재 도형의 아트와 오버레이 배치 재사용
        var entry = this.entries[this.previewIndex];
        this.expressionPicker.SetPreview(entry.Portrait, entry.ExpressionOverlay, entry.ExpressionIndex);
    }


    // 계정의 보유 상품에 맞춰 캐릭터와 표정 잠금 갱신
    private void RenderOwnership()
    {
        // 미보유 캐릭터를 잠그고 보유 표정만 미리보기에 복원
        for (int index = 0; index < this.entries.Length; index++)
        {
            var entry = this.entries[index];
            entry.SetLocked(!IsCharacterOwned(index));
            entry.RestoreExpression(this.expressions, GetUsableExpressionIndex(entry));
        }

        // 표정 패널의 카드 잠금과 현재 선택 동기화
        for (int index = 0; index < this.expressions.Length; index++)
        {
            this.expressionPicker.SetLocked(index, !IsExpressionOwned(index));
        }

        this.expressionPicker.MarkSelected(this.entries[this.previewIndex].ExpressionIndex);
        RenderSelection();
    }


    // 현재 미리보기의 보유 및 확정 여부를 버튼에 표시
    private void RenderSelection()
    {
        // 보유한 캐릭터에서만 선택과 표정 변경 버튼 표시
        bool isOwned = IsCharacterOwned(this.previewIndex);
        this.selectButton.gameObject.SetActive(isOwned);
        this.expressionButton.gameObject.SetActive(isOwned);

        if (!isOwned)
        {
            this.expressionPicker.HideImmediately();
        }

        // 미리보기의 확정 여부에 맞춰 문구와 버튼 색상 갱신
        bool isSelected = this.previewIndex == this.selectedIndex;
        this.selectButtonLabel.text = isSelected ? "선택됨" : "선택";
        this.selectButton.targetGraphic.color = isSelected ? this.selectedCharacterColor : this.unselectedCharacterColor;
        this.selectButtonDepth.color = isSelected ? this.selectedDepthColor : this.unselectedDepthColor;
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
            this.slidePosition = this.previewIndex;
            this.slideDestination = this.previewIndex;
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
