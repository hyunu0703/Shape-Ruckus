using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 로컬 플레이어의 증강 선택창 표시와 카드 선택 및 리롤 연출
/// </summary>
internal sealed class AugmentSelectionView
{
    // 참고 이미지 기준 카드 비율과 행 배치 및 색상
    private static readonly Vector2 ReferenceSize = new Vector2(1018f, 529f);
    private const float LayoutScale = 0.8f;
    private const float StartingCardSizeMultiplier = 1.32f;
    private const int CardWidth = 249;
    private const int CardHeight = 343;
    private const float CornerRadius = 43f;
    private const float RowLeft = 107f;
    private const float RowWidth = 819f;
    private const float RowCenterY = 255.5f;
    private const float CardGap = 36f;
    private const float RerollButtonSize = 32f;
    private const float RerollButtonGap = 9f;
    private const float CandidateFontSize = 45f;
    private const float CandidateMinimumFontSize = 27f;
    private const float CandidateMargin = 21f;
    private static readonly Color BackdropColor = new Color32(0, 0, 0, 153);
    private static readonly Color CardColor = new Color32(238, 238, 238, 255);
    private static readonly Color HighlightColor = new Color32(228, 228, 228, 255);
    private static readonly Color PressedColor = new Color32(215, 215, 215, 255);
    private static Sprite roundedCardSprite;

    // 증강 카드 등장과 선택 눌림
    private const float EntranceDuration = 0.25f;
    private const float SelectionPressDuration = 0.06f;
    private const float SelectionReleaseDuration = 0.10f;
    private const float SelectionPressedScale = 0.92f;
    private const float SelectionReleaseScale = 1.04f;

    // 리롤 버튼 눌림과 카드 회전 및 착지
    private const float ButtonPressDuration = 0.05f;
    private const float ButtonPressedScale = 0.85f;
    private const float FlipDuration = 0.20f;
    private const float FlipDegrees = 180f;
    private const float RevealDegrees = 90f;
    private const float LandingDuration = 0.10f;
    private const float LandingScale = 1.04f;

    // 생성한 표시 요소와 현재 연결된 선택 요청
    private readonly GameObject overlay;
    private readonly RectTransform[] cards;
    private readonly RectTransform[] rerollButtons;
    private readonly TextMeshProUGUI[] candidateLabels;
    private PlayerRoomState player;
    private int displayedLevel;

    // 대기실과 연출 코루틴 수명 연결
    private readonly MonoBehaviour animationHost;
    private Coroutine cardAnimation;


    // 대기실 Canvas에 전체 화면 증강 선택창 구성
    internal AugmentSelectionView(Transform canvas, MonoBehaviour animationHost, TMP_FontAsset font)
    {
        // 증강 카드 연출을 대기실 컴포넌트에서 실행
        this.animationHost = animationHost;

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
        this.rerollButtons = new RectTransform[this.cards.Length];
        this.candidateLabels = new TextMeshProUGUI[this.cards.Length];

        for (int index = 0; index < this.cards.Length; index++)
        {
            this.cards[index] = CreateCard(row.transform, index + 1);
            this.candidateLabels[index] = CreateCandidateLabel(this.cards[index], font);
            this.rerollButtons[index] = CreateRerollButton(row.transform, index + 1);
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

        // 같은 선택 레벨의 새 플레이어로 교체되는 경우에도 카드 갱신
        this.displayedLevel = -1;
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

        // 이전 선택창의 연출 중단 후 새 레벨 표시
        if (this.cardAnimation != null)
        {
            this.animationHost.StopCoroutine(this.cardAnimation);
            this.cardAnimation = null;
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

        LayoutCards(level);
        this.overlay.transform.SetAsLastSibling();
        this.overlay.SetActive(true);
        this.cardAnimation = this.animationHost.StartCoroutine(AnimateEntrance(level));
    }


    // 카드 수에 맞춰 행 넓이 안에서 동일한 비율로 카드 배치
    private void LayoutCards(int level)
    {
        // 시작 직업 카드만 확대하고 기존 세로 비율과 카드 간격 유지
        int optionCount = PlayerRoomState.GetAugmentOptionCount(level);
        bool hasReroll = PlayerRoomState.HasAugmentReroll(level);
        float width = (RowWidth - CardGap * (optionCount - 1)) / optionCount;
        width *= level == 1 ? StartingCardSizeMultiplier : 1f;
        float rowWidth = width * optionCount + CardGap * (optionCount - 1);
        float rowLeft = RowLeft + (RowWidth - rowWidth) * 0.5f;
        float height = width * CardHeight / CardWidth;
        float bottom = (RowCenterY - height * 0.5f) / ReferenceSize.y;
        float top = (RowCenterY + height * 0.5f) / ReferenceSize.y;
        float rerollHalfWidth = RerollButtonSize * 0.5f / ReferenceSize.x;
        float rerollTop = bottom - RerollButtonGap / ReferenceSize.y;
        float rerollBottom = rerollTop - RerollButtonSize / ReferenceSize.y;

        for (int index = 0; index < this.cards.Length; index++)
        {
            RectTransform card = this.cards[index];
            bool isVisible = index < optionCount;
            bool showsReroll = isVisible && hasReroll;
            TextMeshProUGUI label = this.candidateLabels[index];
            RectTransform rerollButton = this.rerollButtons[index];

            if (isVisible)
            {
                float left = rowLeft + index * (width + CardGap);
                SetAnchors(card, new Vector2(left / ReferenceSize.x, bottom),
                    new Vector2((left + width) / ReferenceSize.x, top));
                card.localRotation = Quaternion.identity;
                card.localScale = Vector3.one;
                label.rectTransform.localScale = Vector3.one;

                // 카드 가운데 바로 아래에 행 비율과 함께 크기가 바뀌는 사각 버튼 배치
                if (showsReroll)
                {
                    float center = (left + width * 0.5f) / ReferenceSize.x;
                    SetAnchors(rerollButton, new Vector2(center - rerollHalfWidth, rerollBottom),
                        new Vector2(center + rerollHalfWidth, rerollTop));
                    rerollButton.localScale = Vector3.one;
                    SetCandidateLabel(label, this.player.GetAugmentOption(level, index + 1));
                }
                else
                {
                    // 전투 원본의 직종 이름과 기본 능력치를 카드에 표시
                    var augment = PlayerRoomState.GetStartingAugment(index + 1);

                    // 직종별 성장 방향을 짧은 키워드로 표시
                    string growthKeywords = index switch
                    {
                        0 => "체력 특화 · 한방 데미지",
                        1 => "공수 균형 · 근접 화력",
                        2 => "중거리 특화 · 연속 화력",
                        3 => "장거리 특화 · 단발 화력",
                        _ => string.Empty
                    };
                    label.SetText($"{augment.Name}\n\n<size=50%>체력 [ {augment.Health} ]\n" +
                        $"공격력 ({augment.Damage} x {augment.BulletCount})\n사거리 {augment.Range:0.##}</size>\n\n" +
                        $"<size=45%>{growthKeywords}</size>");
                }
            }

            // 다시 연결된 화면에서도 소모된 카드의 버튼 숨김
            label.gameObject.SetActive(isVisible);
            rerollButton.gameObject.SetActive(showsReroll && !this.player.HasRerolledAugment(level, index + 1));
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


    // 카드에서 현재 후보를 구분하는 텍스트 생성
    private static TextMeshProUGUI CreateCandidateLabel(RectTransform card, TMP_FontAsset font)
    {
        // 카드 클릭은 배경의 버튼에서 처리
        var label = new GameObject("증강 이름", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.transform.SetParent(card, false);
        SetAnchors(label.rectTransform, Vector2.zero, Vector2.one);
        label.font = font;
        label.fontSize = CandidateFontSize;
        label.enableAutoSizing = true;
        label.fontSizeMin = CandidateMinimumFontSize;
        label.fontSizeMax = CandidateFontSize;
        label.margin = Vector4.one * CandidateMargin;
        label.alignment = TextAlignmentOptions.Center;
        label.color = Color.black;
        label.raycastTarget = false;
        return label;
    }


    // 카드 아래에 리롤 클릭을 받을 Unity 기본 사각 이미지 생성
    private RectTransform CreateRerollButton(Transform row, int option)
    {
        // 카드와 별도 버튼으로 두어 리롤 클릭이 선택으로 처리되는 상황 방지
        var square = new GameObject($"증강 {option} 리롤", typeof(Image), typeof(Button));
        square.transform.SetParent(row, false);
        var image = square.GetComponent<Image>();
        var button = square.GetComponent<Button>();
        button.targetGraphic = image;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() => RerollCard(option));
        return image.rectTransform;
    }


    // 카드와 리롤 버튼을 화면 중앙에서 각 카드 자리로 이동
    private IEnumerator AnimateEntrance(int level)
    {
        int optionCount = PlayerRoomState.GetAugmentOptionCount(level);
        var row = (RectTransform)this.cards[0].parent;
        var center = new Vector2(0.5f, 0.5f);

        // 화면 비율에 맞춘 현재 행 크기로 중앙과 카드 자리 사이의 거리 계산
        for (float elapsed = 0f; elapsed < EntranceDuration; elapsed += Time.unscaledDeltaTime)
        {
            float progress = Mathf.SmoothStep(0f, 1f, elapsed / EntranceDuration);
            var scale = new Vector3(progress, progress, 1f);

            for (int index = 0; index < optionCount; index++)
            {
                RectTransform card = this.cards[index];
                RectTransform rerollButton = this.rerollButtons[index];
                Vector2 cardCenter = (card.anchorMin + card.anchorMax) * 0.5f;
                Vector2 offset = Vector2.Scale(center - cardCenter, row.rect.size) * (1f - progress);
                card.anchoredPosition = offset;
                card.localScale = scale;
                rerollButton.anchoredPosition = offset;
                rerollButton.localScale = scale;
            }

            yield return null;
        }

        // 최종 배치와 크기를 정확히 복구한 뒤 입력 허용
        for (int index = 0; index < optionCount; index++)
        {
            this.cards[index].anchoredPosition = Vector2.zero;
            this.cards[index].localScale = Vector3.one;
            this.rerollButtons[index].anchoredPosition = Vector2.zero;
            this.rerollButtons[index].localScale = Vector3.one;
        }

        this.cardAnimation = null;
    }


    // 카드 클릭을 눌림 연출 뒤 플레이어의 선택 확정 요청으로 전달
    private void SelectCard(int option)
    {
        // 다른 카드 연출이 끝난 뒤에만 선택 시작
        if (this.player != null && this.cardAnimation == null)
        {
            this.cardAnimation = this.animationHost.StartCoroutine(AnimateSelection(this.displayedLevel, option));
        }
    }


    // 선택한 카드의 눌림과 반동을 표시한 뒤 현재 증강 확정
    private IEnumerator AnimateSelection(int level, int option)
    {
        RectTransform card = this.cards[option - 1];
        float elapsed = 0f;

        // 원래 크기에서 눌린 크기까지 축소
        for (; elapsed < SelectionPressDuration; elapsed += Time.unscaledDeltaTime)
        {
            float scale = Mathf.SmoothStep(1f, SelectionPressedScale, elapsed / SelectionPressDuration);
            card.localScale = new Vector3(scale, scale, 1f);
            yield return null;
        }

        // 눌린 크기에서 기본 크기보다 조금 크게 반동
        elapsed -= SelectionPressDuration;

        for (; elapsed < SelectionReleaseDuration; elapsed += Time.unscaledDeltaTime)
        {
            float scale = Mathf.SmoothStep(SelectionPressedScale, SelectionReleaseScale,
                elapsed / SelectionReleaseDuration);
            card.localScale = new Vector3(scale, scale, 1f);
            yield return null;
        }

        card.localScale = new Vector3(SelectionReleaseScale, SelectionReleaseScale, 1f);
        yield return null;

        // 확정으로 다음 선택창이 즉시 열릴 수 있어 연출 상태를 먼저 정리
        card.localScale = Vector3.one;
        this.cardAnimation = null;

        if (this.player != null)
        {
            this.player.TrySelectAugment(level, option);
        }
    }


    // 플레이어가 확정한 리롤 결과를 해당 카드의 연출에 전달
    private void RerollCard(int option)
    {
        // 연출 중 중복 요청과 교체할 수 없는 카드 클릭 무시
        if (this.cardAnimation != null || this.player == null ||
            !this.player.TryRerollAugment(this.displayedLevel, option, out int candidate))
        {
            return;
        }

        // 사용한 버튼과 교체 후보를 같은 연출에 전달
        int index = option - 1;
        this.cardAnimation = this.animationHost.StartCoroutine(AnimateReroll(
            this.cards[index], this.candidateLabels[index], this.rerollButtons[index], candidate));
    }


    // 사용한 리롤 버튼의 눌림과 해당 카드의 제자리 회전 및 착지 연출
    private IEnumerator AnimateReroll(RectTransform card, TextMeshProUGUI label, RectTransform rerollButton, int candidate)
    {
        // 클릭한 버튼을 즉시 눌린 크기로 줄이고 소모 표시
        float elapsed = 0f;

        for (; elapsed < ButtonPressDuration; elapsed += Time.unscaledDeltaTime)
        {
            float buttonScale = Mathf.Lerp(ButtonPressedScale, 0f, elapsed / ButtonPressDuration);
            rerollButton.localScale = new Vector3(buttonScale, buttonScale, 1f);
            yield return null;
        }

        rerollButton.gameObject.SetActive(false);

        // 프레임 초과분을 다음 구간에 반영하고 카드 중심에서 회전
        elapsed -= ButtonPressDuration;
        bool showsReplacement = false;

        for (; elapsed < FlipDuration; elapsed += Time.unscaledDeltaTime)
        {
            float angle = elapsed / FlipDuration * FlipDegrees;
            card.localRotation = Quaternion.Euler(0f, angle, 0f);

            // 옆면을 지난 카드에 새 후보를 표시하고 뒤집힌 글자 방향 보정
            if (!showsReplacement && angle >= RevealDegrees)
            {
                SetCandidateLabel(label, candidate);
                label.rectTransform.localScale = new Vector3(-1f, 1f, 1f);
                showsReplacement = true;
            }

            yield return null;
        }

        // 프레임 지연으로 공개 구간을 건너뛴 경우에도 교체 후보 표시
        if (!showsReplacement)
        {
            SetCandidateLabel(label, candidate);
        }

        // 앞면 방향 복구 후 기본 크기에서 살짝 커졌다 돌아오는 착지
        card.localRotation = Quaternion.identity;
        label.rectTransform.localScale = Vector3.one;
        elapsed -= FlipDuration;

        for (; elapsed < LandingDuration; elapsed += Time.unscaledDeltaTime)
        {
            float progress = elapsed / LandingDuration;
            float scale = Mathf.Lerp(1f, LandingScale, Mathf.Sin(progress * Mathf.PI));
            card.localScale = new Vector3(scale, scale, 1f);
            yield return null;
        }

        // 기본 크기 복구 후 카드 클릭 재허용
        card.localScale = Vector3.one;
        this.cardAnimation = null;
    }


    // 실버와 골드 카드에 등급과 이름 및 실제 효과 표시
    private static void SetCandidateLabel(TextMeshProUGUI label, int candidate)
    {
        // 전투 규칙과 같은 카탈로그 원본에서 이름과 수치 설명 조회
        bool isGold = GoldAugmentCatalog.IsValid(candidate);
        bool isDiamond = DiamondAugmentCatalog.IsValid(candidate);
        var definition = isDiamond ? DiamondAugmentCatalog.Get(candidate) :
            isGold ? GoldAugmentCatalog.Get(candidate) : SilverAugmentCatalog.Get(candidate);
        string grade = isDiamond ? "<color=#006B9E>다이아</color>" :
            isGold ? "<color=#956500>골드</color>" : "<color=#666666>실버</color>";
        label.SetText($"<size=60%>{grade}</size>\n\n{definition.Name}\n\n<size=50%>{definition.Description}</size>");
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
