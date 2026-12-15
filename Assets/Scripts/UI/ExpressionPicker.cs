using System;
using System.Collections;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// 표정 카드와 잠금 표시 및 세로 슬라이드 입력 처리
/// </summary>
public sealed class ExpressionPicker : MonoBehaviour
{
    // 메인 메뉴 색상과 카드 배치
    private static readonly Color Ink = new Color32(25, 66, 48, 255);
    private static readonly Color Cream = new Color32(251, 248, 232, 255);
    private static readonly Color PanelDepth = new Color32(121, 173, 98, 255);
    private static readonly Color CardBorder = new Color32(132, 167, 112, 255);
    private static readonly Color SelectedBorder = new Color32(194, 119, 20, 255);
    private static readonly Color SelectedCream = new Color32(255, 238, 186, 255);
    private static readonly Vector2 ViewportSize = new Vector2(124f, 301f);
    private static readonly Vector2 ArrowSize = new Vector2(48f, 28f);
    private const float CardHeight = 70f;
    private const float CardGap = 7f;
    private const float CardStep = CardHeight + CardGap;
    private const float ArrowOffset = 166f;
    private const float ArrowIconSize = 22f;
    private const float PlateInset = 2f;
    private const float PlateSeamOverlap = 1f;
    private const float PanelLip = 7f;
    private const float PlateCornerScale = 3f;
    private const float PortraitSize = 58f;
    private const float CardInset = 3f;
    private const float LockSize = 30f;
    [SerializeField] private Sprite plateSprite;
    [SerializeField] private Sprite chevronSprite;
    [SerializeField] private Sprite lockSprite;

    // 목록 표시와 선택 요청 전달
    private CanvasGroup panel;
    private ScrollRect scroll;
    private Button upButton;
    private Button downButton;
    private (Image Border, Image Background, Image Portrait, Image Face, Image Lock, Button Button)[] cards;
    private Action<int> selectExpression;
    private int selectedIndex;

    // 키를 누른 채 유지할 때의 반복 이동 간격
    private const float KeyRepeatDelay = 0.35f;
    private const float KeyRepeatInterval = 0.2f;
    private int repeatDirection;
    private double nextKeyMoveAt;

    // 패널과 목록의 시간 배율 독립 이동
    private const float SlideDuration = 0.18f;
    private const float RevealOffset = 24f;
    private const float ScrollTolerance = 0.5f;
    private Coroutine reveal;
    private Coroutine listSlide;
    public bool IsOpen { get; private set; }


    // 메뉴의 전체 표정으로 카드 목록 구성
    public bool Initialize(Sprite[] expressions, Action<int> onSelected)
    {
        // 패널 배치와 공용 메뉴 아트 참조 확인
        if (transform is not RectTransform mount || plateSprite == null || chevronSprite == null || lockSprite == null)
        {
            Debug.LogError("ExpressionPicker의 패널 위치 또는 메뉴 아트 참조 누락", this);
            return false;
        }

        // 메뉴 배율을 따르는 패널과 독립적인 세로 스크롤 영역 생성
        this.selectExpression = onSelected;
        var surface = CreateImage("Expression Panel", mount, mount.rect.size, PanelDepth, this.plateSprite);
        surface.raycastTarget = true;
        this.panel = surface.gameObject.AddComponent<CanvasGroup>();
        CreatePlateFace(surface);

        // 기울어진 패널 평면에서 카드가 뷰포트의 실제 모서리를 따라 잘리도록 설정
        var viewport = CreateImage("Viewport", surface.rectTransform, ViewportSize, Color.white);
        viewport.raycastTarget = true;
        viewport.gameObject.AddComponent<Mask>().showMaskGraphic = false;

        var content = new GameObject("Cards", typeof(RectTransform)).GetComponent<RectTransform>();
        content.gameObject.layer = viewport.gameObject.layer;
        content.SetParent(viewport.rectTransform, false);
        content.anchorMin = content.anchorMax = content.pivot = new Vector2(0.5f, 1f);
        content.anchoredPosition = Vector2.zero;
        content.sizeDelta = new Vector2(ViewportSize.x, expressions.Length * CardStep - CardGap);

        this.scroll = viewport.gameObject.AddComponent<ScrollRect>();
        this.scroll.viewport = viewport.rectTransform;
        this.scroll.content = content;
        this.scroll.horizontal = false;
        this.scroll.movementType = ScrollRect.MovementType.Clamped;
        this.scroll.scrollSensitivity = CardStep * 0.5f;

        // 표정별 클릭 영역과 위아래 이동 입력 연결
        this.cards = new (Image, Image, Image, Image, Image, Button)[expressions.Length];

        for (int index = 0; index < expressions.Length; index++)
        {
            CreateCard(index, expressions[index]);
        }

        this.upButton = CreateArrow(-1);
        this.downButton = CreateArrow(1);
        this.scroll.onValueChanged.AddListener(_ => RefreshArrows());
        HideImmediately();
        return true;
    }


    // 열린 패널에서 W와 S를 누르거나 유지할 때 인접한 표정 선택
    private void Update()
    {
        // 닫힌 패널에서 단축키 무시 및 현재 키보드 확인
        if (!this.IsOpen || Keyboard.current is not Keyboard keyboard)
        {
            this.repeatDirection = 0;
            return;
        }

        // 한 프레임 안의 짧은 입력도 포함하고 두 키가 동시에 입력되면 이동 중단
        var upKey = keyboard.wKey;
        var downKey = keyboard.sKey;
        bool isUpActive = upKey.isPressed || upKey.wasPressedThisFrame;
        bool isDownActive = downKey.isPressed || downKey.wasPressedThisFrame;

        if (isUpActive == isDownActive)
        {
            this.repeatDirection = 0;
            return;
        }

        // 첫 입력은 즉시 적용하고 유지 입력은 현재 슬라이드가 끝날 간격으로 반복
        int direction = isUpActive ? -1 : 1;
        bool isNewPress = direction != this.repeatDirection ||
            (isUpActive ? upKey.wasPressedThisFrame : downKey.wasPressedThisFrame);
        double now = Time.unscaledTimeAsDouble;

        if (!isNewPress && now < this.nextKeyMoveAt)
        {
            return;
        }

        this.repeatDirection = direction;
        this.nextKeyMoveAt = now + (isNewPress ? KeyRepeatDelay : KeyRepeatInterval);
        SelectAdjacent(direction);
    }


    // 카드의 도형 아트와 선택 위치를 새 미리보기에 맞춤
    public void SetPreview(Image portrait, Image overlay, int selectedIndex)
    {
        // 로비 초상화에 사용한 표정의 크기와 위치 비율 재사용
        float scale = PortraitSize / portrait.rectTransform.rect.width;

        foreach (var card in this.cards)
        {
            card.Portrait.sprite = portrait.sprite;
            card.Face.rectTransform.sizeDelta = overlay.rectTransform.rect.size * scale;
            card.Face.rectTransform.anchoredPosition = overlay.rectTransform.anchoredPosition * scale;
        }

        // 저장된 표정이 처음부터 보이는 위치로 이동
        MarkSelected(selectedIndex);
        StopListSlide();
        SetScrollOffset(Mathf.Clamp(selectedIndex * CardStep, 0f, MaxScrollOffset));
    }


    // 미보유 표정 카드를 검은 실루엣과 잠금 아이콘으로 표시
    public void SetLocked(int index, bool isLocked)
    {
        // 표정을 숨긴 카드의 클릭과 키보드 선택 제외
        var card = this.cards[index];
        card.Portrait.color = isLocked ? Color.black : Color.white;
        card.Face.gameObject.SetActive(!isLocked);
        card.Lock.gameObject.SetActive(isLocked);
        card.Button.enabled = !isLocked;
    }


    // 현재 적용한 표정 카드 한 장의 사각형 테두리 강조
    public void MarkSelected(int selectedIndex)
    {
        // 도감에서 적용한 표정을 키 이동 기준과 카드 색상에 반영
        this.selectedIndex = selectedIndex;

        for (int index = 0; index < this.cards.Length; index++)
        {
            bool isSelected = index == selectedIndex;
            this.cards[index].Border.color = isSelected ? SelectedBorder : CardBorder;
            this.cards[index].Background.color = isSelected ? SelectedCream : Cream;
        }
    }


    // 표정 패널 열기 또는 닫기 연출 재생
    public void Toggle()
    {
        // 재입력 시 현재 투명도에서 새 방향으로 전환
        if (this.reveal != null)
        {
            StopCoroutine(this.reveal);
        }

        this.repeatDirection = 0;
        this.IsOpen = !this.IsOpen;
        this.panel.gameObject.SetActive(true);
        this.panel.interactable = this.IsOpen;
        this.panel.blocksRaycasts = this.IsOpen;
        this.reveal = StartCoroutine(AnimatePanel(this.IsOpen ? 1f : 0f));
    }


    // 메뉴 외부로 이동할 때 입력과 연출 즉시 정리
    public void HideImmediately()
    {
        // 비활성화된 메뉴에 이전 이동 상태가 남지 않도록 초기화
        if (this.reveal != null)
        {
            StopCoroutine(this.reveal);
            this.reveal = null;
        }

        StopListSlide();
        this.repeatDirection = 0;
        this.IsOpen = false;
        this.panel.alpha = 0f;
        this.panel.gameObject.SetActive(false);
    }


    // 카드 배경과 도형 및 표정 오버레이 생성
    private void CreateCard(int index, Sprite expression)
    {
        // 스크롤 영역 위쪽부터 일정한 간격으로 카드 배치
        var size = new Vector2(ViewportSize.x, CardHeight);
        var border = CreateImage(expression.name, this.scroll.content, size, CardBorder);
        border.rectTransform.anchorMin = border.rectTransform.anchorMax = new Vector2(0.5f, 1f);
        border.rectTransform.anchoredPosition = Vector2.down * (index * CardStep + CardHeight * 0.5f);
        var faceSize = size - Vector2.one * (CardInset * 2f);
        var background = CreateImage("Card", border.rectTransform, faceSize, Cream);

        // 장식은 클릭을 가로채지 않고 카드 배경만 입력 수신
        var button = AddButton(background);
        button.onClick.AddListener(() => this.selectExpression(index));
        var portrait = CreateImage("Shape", border.rectTransform, Vector2.one * PortraitSize, Color.white);
        var face = CreateImage("Expression", portrait.rectTransform, Vector2.one * PortraitSize, Color.white, expression);
        var lockIcon = CreateImage("Lock", portrait.rectTransform, Vector2.one * LockSize, Color.white, this.lockSprite);
        portrait.preserveAspect = face.preserveAspect = lockIcon.preserveAspect = true;
        this.cards[index] = (border, background, portrait, face, lockIcon, button);
    }


    // 목록 위아래에 세로 방향 이동 버튼 배치
    private Button CreateArrow(int direction)
    {
        // 클릭 영역 안에 회전한 도감 화살표 아이콘만 표시
        var hitArea = CreateImage(direction < 0 ? "Scroll Up" : "Scroll Down",
            (RectTransform)this.panel.transform, ArrowSize, Color.clear);
        hitArea.rectTransform.anchoredPosition = Vector2.down * (direction * ArrowOffset);
        var chevron = CreateImage("Chevron", hitArea.rectTransform, Vector2.one * ArrowIconSize, Ink, this.chevronSprite);
        chevron.rectTransform.localRotation = Quaternion.Euler(0f, 0f, -direction * 90f);
        var button = AddButton(hitArea);
        button.targetGraphic = chevron;
        button.onClick.AddListener(() => SlideList(direction));
        return button;
    }


    // 하단 명암과 경계선 없이 맞닿는 패널 전면 구성
    private void CreatePlateFace(Image background)
    {
        // 흰색 원본 스프라이트에 색상을 입혀 명암 위쪽에 외곽선 배치
        var size = background.rectTransform.sizeDelta - Vector2.up * PanelLip;
        var outline = CreateImage("Outline", background.rectTransform, size, Ink, this.plateSprite);
        outline.rectTransform.anchoredPosition = Vector2.up * (PanelLip * 0.5f);

        // 밝은 면을 아래로 겹쳐 명암과 만나는 부분의 외곽선 가림
        var faceSize = size - new Vector2(PlateInset * 2f, PlateInset - PlateSeamOverlap);
        var face = CreateImage("Face", outline.rectTransform, faceSize, Cream, this.plateSprite);
        face.rectTransform.anchoredPosition = Vector2.down * ((PlateInset + PlateSeamOverlap) * 0.5f);
    }


    // 중앙 정렬된 패널용 이미지 생성
    private Image CreateImage(string objectName, RectTransform parent, Vector2 size, Color color, Sprite sprite = null)
    {
        // 부모 기준 배치 및 공용 판 이미지의 모서리 비율 적용
        var image = new GameObject(objectName, typeof(Image)).GetComponent<Image>();
        image.gameObject.layer = parent.gameObject.layer;
        image.rectTransform.SetParent(parent, false);
        image.rectTransform.sizeDelta = size;
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;

        if (sprite == this.plateSprite)
        {
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = PlateCornerScale;
        }

        return image;
    }


    // 패널 안에서 사용하는 클릭 대상 구성
    private static Button AddButton(Image background)
    {
        // 마스크 밖 카드로 자동 포커스가 이동하는 상황 방지
        background.raycastTarget = true;
        var button = background.gameObject.AddComponent<Button>();
        button.targetGraphic = background;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        return button;
    }


    // 현재 스크롤에서 카드 한 칸 이동 시작
    private void SlideList(int direction)
    {
        // 화살표는 선택을 유지하고 현재 위치에서 목록만 이동
        float target = Mathf.Clamp(this.scroll.content.anchoredPosition.y + direction * CardStep, 0f, MaxScrollOffset);
        SlideTo(target);
    }


    // 키보드로 현재 표정 앞뒤의 보유 항목 적용 및 스크롤 이동
    private void SelectAdjacent(int direction)
    {
        // 잠긴 카드를 건너뛰고 끝에 도달하면 현재 표정 유지
        int nextIndex = this.selectedIndex + direction;

        while (nextIndex >= 0 && nextIndex < this.cards.Length && !this.cards[nextIndex].Button.enabled)
        {
            nextIndex += direction;
        }

        if (nextIndex < 0 || nextIndex >= this.cards.Length)
        {
            return;
        }

        // 같은 선택 경로로 도감에 요청하여 미리보기와 저장값 갱신
        this.selectExpression(nextIndex);

        // 스크롤이 따로 움직인 경우에도 새 선택 카드 전체가 보이는 범위로 이동
        float cardTop = nextIndex * CardStep;
        float minOffset = Mathf.Max(0f, cardTop + CardHeight - ViewportSize.y);
        float maxOffset = Mathf.Min(cardTop, MaxScrollOffset);
        float target = Mathf.Clamp(this.scroll.content.anchoredPosition.y + direction * CardStep, minOffset, maxOffset);
        SlideTo(target);
    }


    // 화살표와 키보드의 목록 이동 연출 시작
    private void SlideTo(float target)
    {
        // 이전 이동을 끊고 현재 위치에서 이어서 재생
        StopListSlide();

        if (Mathf.Abs(this.scroll.content.anchoredPosition.y - target) > ScrollTolerance)
        {
            this.listSlide = StartCoroutine(AnimateList(target));
        }
    }


    // 프레임 시간으로 카드 목록을 목표 위치까지 보간
    private IEnumerator AnimateList(float target)
    {
        // 드래그나 휠로 위치가 바뀌면 사용자 입력 우선
        float origin = this.scroll.content.anchoredPosition.y;
        float expectedOffset = origin;

        for (float elapsed = 0f; elapsed < SlideDuration;)
        {
            yield return null;

            if (Mathf.Abs(this.scroll.content.anchoredPosition.y - expectedOffset) > ScrollTolerance)
            {
                break;
            }

            elapsed += Time.unscaledDeltaTime;
            expectedOffset = Mathf.SmoothStep(origin, target, elapsed / SlideDuration);
            SetScrollOffset(expectedOffset);
        }

        this.listSlide = null;
    }


    // 패널 자체를 위아래로 이동하며 페이드 전환
    private IEnumerator AnimatePanel(float target)
    {
        // 닫기 도중 재입력에도 현재 위치에서 연출 연결
        float origin = this.panel.alpha;
        var surface = (RectTransform)this.panel.transform;
        surface.anchoredPosition = Vector2.down * ((1f - origin) * RevealOffset);

        for (float elapsed = 0f; elapsed < SlideDuration;)
        {
            yield return null;
            elapsed += Time.unscaledDeltaTime;
            this.panel.alpha = Mathf.SmoothStep(origin, target, elapsed / SlideDuration);
            surface.anchoredPosition = Vector2.down * ((1f - this.panel.alpha) * RevealOffset);
        }

        this.panel.gameObject.SetActive(this.IsOpen);
        this.reveal = null;
    }


    // 화살표 이동과 드래그 관성 중단
    private void StopListSlide()
    {
        // 진행 중인 보간을 해제하고 스크롤 속도 초기화
        if (this.listSlide != null)
        {
            StopCoroutine(this.listSlide);
            this.listSlide = null;
        }

        this.scroll.StopMovement();
    }


    // 카드 목록의 세로 위치와 화살표 상태 갱신
    private void SetScrollOffset(float offset)
    {
        // 정규화된 위치 계산에 필요한 활성 레이아웃과 독립적으로 배치
        this.scroll.content.anchoredPosition = Vector2.up * offset;
        RefreshArrows();
    }


    // 목록 끝에 도달한 방향의 화살표 비활성화
    private void RefreshArrows()
    {
        // 휠과 드래그 및 화살표 이동에 동일한 경계 적용
        float offset = this.scroll.content.anchoredPosition.y;
        this.upButton.interactable = offset > ScrollTolerance;
        this.downButton.interactable = offset < MaxScrollOffset - ScrollTolerance;
    }


    // 뷰포트 아래에 가려진 목록 높이 계산
    private float MaxScrollOffset => Mathf.Max(0f, this.scroll.content.rect.height - ViewportSize.y);
}
