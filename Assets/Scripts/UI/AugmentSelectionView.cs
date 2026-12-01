using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 로컬 플레이어의 증강 선택창 표시와 카드 클릭 전달
/// </summary>
internal sealed class AugmentSelectionView
{
    // 참고 이미지 기준 카드 비율과 행 배치 및 색상
    private static readonly Vector2 ReferenceSize = new Vector2(1018f, 529f);
    private const float LayoutScale = 0.8f;
    private const int CardWidth = 249;
    private const int CardHeight = 343;
    private const float CornerRadius = 43f;
    private const float RowLeft = 107f;
    private const float RowWidth = 819f;
    private const float RowCenterY = 255.5f;
    private const float CardGap = 36f;
    private static readonly Color BackdropColor = new Color32(0, 0, 0, 153);
    private static readonly Color CardColor = new Color32(238, 238, 238, 255);
    private static readonly Color HighlightColor = new Color32(228, 228, 228, 255);
    private static readonly Color PressedColor = new Color32(215, 215, 215, 255);
    private static Sprite roundedCardSprite;

    // 생성한 표시 요소와 현재 연결된 선택 요청
    private readonly GameObject overlay;
    private readonly RectTransform[] cards;
    private PlayerRoomState player;
    private int displayedLevel;


    // 대기실 Canvas에 전체 화면 증강 선택창 구성
    internal AugmentSelectionView(Transform canvas)
    {
        // 전체 화면 배경에서 기존 UI와 월드로 넘어가는 포인터 입력 차단
        var backdrop = new GameObject("Augment Selection", typeof(Image)).GetComponent<Image>();
        this.overlay = backdrop.gameObject;
        this.overlay.SetActive(false);
        backdrop.transform.SetParent(canvas, false);
        SetAnchors(backdrop.rectTransform, Vector2.zero, Vector2.one);
        backdrop.color = BackdropColor;

        // 서로 다른 화면 비율에서도 참고 이미지의 카드 비율 유지
        var row = new GameObject("Cards", typeof(RectTransform), typeof(AspectRatioFitter)).GetComponent<AspectRatioFitter>();
        row.transform.SetParent(backdrop.transform, false);
        row.aspectRatio = ReferenceSize.x / ReferenceSize.y;
        row.aspectMode = AspectRatioFitter.AspectMode.FitInParent;
        row.transform.localScale = new Vector3(LayoutScale, LayoutScale, 1f);
        this.cards = new RectTransform[PlayerRoomState.GetAugmentOptionCount(1)];

        for (int index = 0; index < this.cards.Length; index++)
        {
            this.cards[index] = CreateCard(row.transform, index + 1);
        }
    }


    // 대기실 세션의 로컬 플레이어에 선택창 연결
    internal void Bind(PlayerRoomState player)
    {
        // 같은 플레이어의 일반 대기실 갱신에서 중복 구독 방지
        if (this.player == player)
        {
            return;
        }

        if (this.player != null)
        {
            this.player.AugmentSelectionChanged -= Refresh;
        }

        this.player = player;

        if (this.player != null)
        {
            this.player.AugmentSelectionChanged += Refresh;
        }

        Refresh();
    }


    // 현재 선택 대기 레벨에 맞춰 카드 수와 창 표시 갱신
    private void Refresh()
    {
        // 연결 해제 또는 선택 완료 상태에서는 창 숨김
        int level = this.player != null ? this.player.GetPendingAugmentLevel() : 0;

        if (level == this.displayedLevel)
        {
            return;
        }

        this.displayedLevel = level;

        if (level == 0)
        {
            this.overlay.SetActive(false);
            return;
        }

        // 배경 메뉴에 남은 키보드 선택을 해제한 뒤 현재 레벨의 카드 배치
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }

        LayoutCards(PlayerRoomState.GetAugmentOptionCount(level));
        this.overlay.transform.SetAsLastSibling();
        this.overlay.SetActive(true);
    }


    // 카드 수에 맞춰 행 넓이 안에서 동일한 비율로 카드 배치
    private void LayoutCards(int optionCount)
    {
        // 시작 카드 네 장도 참고 이미지와 동일한 세로 비율로 축소
        float width = (RowWidth - CardGap * (optionCount - 1)) / optionCount;
        float height = width * CardHeight / CardWidth;
        float bottom = (RowCenterY - height * 0.5f) / ReferenceSize.y;
        float top = (RowCenterY + height * 0.5f) / ReferenceSize.y;

        for (int index = 0; index < this.cards.Length; index++)
        {
            RectTransform card = this.cards[index];
            bool isVisible = index < optionCount;

            if (isVisible)
            {
                float left = RowLeft + index * (width + CardGap);
                SetAnchors(card, new Vector2(left / ReferenceSize.x, bottom),
                    new Vector2((left + width) / ReferenceSize.x, top));
            }

            card.gameObject.SetActive(isVisible);
        }
    }


    // 카드 전체를 선택 버튼으로 구성
    private RectTransform CreateCard(Transform row, int option)
    {
        // 빈 카드의 전체 영역을 버튼으로 사용하고 둥근 스프라이트 공유
        var card = new GameObject($"증강 {option}", typeof(Image), typeof(Button));
        card.transform.SetParent(row, false);
        var graphic = card.GetComponent<Image>();
        graphic.sprite = GetRoundedCardSprite();
        var button = card.GetComponent<Button>();
        button.targetGraphic = graphic;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        ColorBlock colors = button.colors;
        colors.normalColor = CardColor;
        colors.highlightedColor = HighlightColor;
        colors.pressedColor = PressedColor;
        button.colors = colors;

        // 카드 번호와 표시 중인 레벨을 플레이어의 선택 검증에 전달
        button.onClick.AddListener(() => SelectCard(option));
        return graphic.rectTransform;
    }


    // 현재 카드 클릭을 플레이어의 선택 확정 요청으로 전달
    private void SelectCard(int option)
    {
        // 씬 종료 또는 플레이어 연결 해제 후 클릭 무시
        if (this.player != null)
        {
            this.player.TrySelectAugment(this.displayedLevel, option);
        }
    }


    // 모든 대기실 카드가 공유하는 둥근 사각형 스프라이트 확보
    private static Sprite GetRoundedCardSprite()
    {
        // 카드마다 텍스처를 생성하지 않도록 재사용
        if (roundedCardSprite != null)
        {
            return roundedCardSprite;
        }

        // 모서리 원호까지의 거리로 경계 픽셀의 투명도 계산
        var pixels = new Color32[CardWidth * CardHeight];

        for (int y = 0; y < CardHeight; y++)
        {
            float pixelY = y + 0.5f;
            float cornerY = pixelY - Mathf.Clamp(pixelY, CornerRadius, CardHeight - CornerRadius);

            for (int x = 0; x < CardWidth; x++)
            {
                float pixelX = x + 0.5f;
                float cornerX = pixelX - Mathf.Clamp(pixelX, CornerRadius, CardWidth - CornerRadius);
                float edgeDistance = CornerRadius - Mathf.Sqrt(cornerX * cornerX + cornerY * cornerY);
                byte alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(edgeDistance + 0.5f) * byte.MaxValue);
                pixels[y * CardWidth + x] = new Color32(255, 255, 255, alpha);
            }
        }

        // 텍스처 업로드 후 CPU 쪽 텍스처 데이터 해제
        var texture = new Texture2D(CardWidth, CardHeight, TextureFormat.RGBA32, false);
        texture.wrapMode = TextureWrapMode.Clamp;
        texture.SetPixels32(pixels);
        texture.Apply(updateMipmaps: false, makeNoLongerReadable: true);
        roundedCardSprite = Sprite.Create(texture, new Rect(0f, 0f, CardWidth, CardHeight),
            new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect);
        return roundedCardSprite;
    }


    // 지정한 부모 비율 영역에 요소 배치
    private static void SetAnchors(RectTransform rect, Vector2 min, Vector2 max)
    {
        // 앵커 변경 후 이전 부모 기준 여백 제거
        rect.anchorMin = min;
        rect.anchorMax = max;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }
}
