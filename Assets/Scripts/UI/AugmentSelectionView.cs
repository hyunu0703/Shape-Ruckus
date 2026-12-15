using System.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 로컬 플레이어의 증강 카드 배치와 선택 및 리롤 연출
/// </summary>
internal sealed class AugmentSelectionView
{
    // 참고 화면 기준 행 배치와 카드 밖 장식을 고려한 간격
    private static readonly Vector2 ReferenceSize = new Vector2(1018f, 529f);
    private const float LayoutScale = 0.8f;
    private const float RowLeft = 77f;
    private const float RowWidth = 879f;
    private const float RowCenterY = 255.5f;
    private const float CardGap = 66f;
    private const float RerollButtonSize = 56f;
    private const float RerollButtonGap = 18f;
    private static readonly Color BackdropColor = new Color32(0, 0, 0, 153);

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
    private readonly AugmentCardView[] cards;
    private readonly RectTransform[] rerollButtons;
    private readonly Sprite rerollIcon;
    private PlayerRoomState player;
    private int displayedLevel;

    // 대기실과 연출 코루틴 수명 연결
    private readonly MonoBehaviour animationHost;
    private Coroutine cardAnimation;

    internal bool IsVisible => this.overlay.activeSelf;


    // 대기실 Canvas에 전체 화면 증강 선택창 구성
    internal AugmentSelectionView(Transform canvas, MonoBehaviour animationHost, AugmentCardLibrary library, Sprite rerollIcon = null)
    {
        // 리롤 버튼 생성에 사용할 아이콘 보관
        this.rerollIcon = rerollIcon;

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
        this.cards = new AugmentCardView[PlayerRoomState.AugmentOptionCount];
        this.rerollButtons = new RectTransform[this.cards.Length];

        for (int index = 0; index < this.cards.Length; index++)
        {
            // 카드 번호를 선택과 리롤 요청에 전달
            int option = index + 1;
            this.cards[index] = new AugmentCardView(row.transform, $"증강 {option}", library, () => SelectCard(option));
            this.rerollButtons[index] = CreateRerollButton(row.transform, option);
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


    // 등장 연출과 무관한 카드 행 가운데의 장식 위쪽 월드 위치 조회
    internal Vector3 GetCardsTopCenter()
    {
        // 카드 배치와 같은 기준 크기에서 카드 밖 장식 높이까지 계산
        var row = (RectTransform)this.cards[0].Root.parent;
        float width = (RowWidth - CardGap * (this.cards.Length - 1)) / this.cards.Length;
        float cardScale = width / AugmentCardView.TemplateSize.x;
        float top = RowCenterY + (AugmentCardView.TemplateSize.y * 0.5f + AugmentCardView.ArtTopOverflow) * cardScale;
        float left = RowLeft + RowWidth * 0.5f;
        return row.TransformPoint(Rect.NormalizedToPoint(row.rect, new Vector2(left / ReferenceSize.x, top / ReferenceSize.y)));
    }


    // 현재 선택 대기 레벨에 맞춰 카드 후보와 창 표시 갱신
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
        this.cardAnimation = this.animationHost.StartCoroutine(AnimateEntrance());
    }


    // 행 넓이 안에서 동일한 비율로 카드와 리롤 버튼 배치
    private void LayoutCards(int level)
    {
        // 카드 이미지의 원본 비율과 카드 간격 유지
        float width = (RowWidth - CardGap * (this.cards.Length - 1)) / this.cards.Length;
        float height = width * AugmentCardView.TemplateSize.y / AugmentCardView.TemplateSize.x;
        float bottom = (RowCenterY - height * 0.5f) / ReferenceSize.y;
        float top = (RowCenterY + height * 0.5f) / ReferenceSize.y;
        float rerollHalfWidth = RerollButtonSize * 0.5f / ReferenceSize.x;
        float rerollTop = bottom - RerollButtonGap / ReferenceSize.y;
        float rerollBottom = rerollTop - RerollButtonSize / ReferenceSize.y;

        for (int index = 0; index < this.cards.Length; index++)
        {
            AugmentCardView cardView = this.cards[index];
            RectTransform card = cardView.Root;
            RectTransform rerollButton = this.rerollButtons[index];
            float left = RowLeft + index * (width + CardGap);
            SetAnchors(card, new Vector2(left / ReferenceSize.x, bottom),
                new Vector2((left + width) / ReferenceSize.x, top));
            card.localRotation = Quaternion.identity;
            card.localScale = Vector3.one;
            cardView.Face.localScale = Vector3.one;

            // 카드 가운데 바로 아래에 행 비율과 함께 크기가 바뀌는 사각 버튼 배치
            float center = (left + width * 0.5f) / ReferenceSize.x;
            SetAnchors(rerollButton, new Vector2(center - rerollHalfWidth, rerollBottom),
                new Vector2(center + rerollHalfWidth, rerollTop));
            rerollButton.localScale = Vector3.one;
            cardView.Show(this.player.GetAugmentOption(level, index + 1));

            // 이미 사용했거나 교체할 후보가 없는 카드의 버튼 숨김
            rerollButton.gameObject.SetActive(this.player.CanRerollAugment(level, index + 1));
        }
    }


    // 카드 아래에 리롤 클릭을 받을 카드 교체 아이콘 버튼 생성
    private RectTransform CreateRerollButton(Transform row, int option)
    {
        // 카드와 별도 버튼으로 두어 리롤 클릭이 선택으로 처리되는 상황 방지
        var square = new GameObject($"증강 {option} 리롤", typeof(Image), typeof(Button));
        square.transform.SetParent(row, false);
        var image = square.GetComponent<Image>();
        image.sprite = this.rerollIcon;
        var button = square.GetComponent<Button>();
        button.targetGraphic = image;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        button.onClick.AddListener(() => RerollCard(option));
        return image.rectTransform;
    }


    // 카드와 리롤 버튼을 화면 중앙에서 각 카드 자리로 이동
    private IEnumerator AnimateEntrance()
    {
        var row = (RectTransform)this.cards[0].Root.parent;
        var center = new Vector2(0.5f, 0.5f);

        // 화면 비율에 맞춘 현재 행 크기로 중앙과 카드 자리 사이의 거리 계산
        for (float elapsed = 0f; elapsed < EntranceDuration; elapsed += Time.unscaledDeltaTime)
        {
            float progress = Mathf.SmoothStep(0f, 1f, elapsed / EntranceDuration);
            var scale = new Vector3(progress, progress, 1f);

            for (int index = 0; index < this.cards.Length; index++)
            {
                RectTransform card = this.cards[index].Root;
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
        for (int index = 0; index < this.cards.Length; index++)
        {
            this.cards[index].Root.anchoredPosition = Vector2.zero;
            this.cards[index].Root.localScale = Vector3.one;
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
        RectTransform card = this.cards[option - 1].Root;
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
            this.cards[index], this.rerollButtons[index], candidate));
    }


    // 사용한 리롤 버튼의 눌림과 해당 카드의 제자리 회전 및 착지 연출
    private IEnumerator AnimateReroll(AugmentCardView cardView, RectTransform rerollButton, int candidate)
    {
        RectTransform card = cardView.Root;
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

            // 옆면을 지난 카드에 새 후보를 표시하고 뒤집힌 앞면 방향 보정
            if (!showsReplacement && angle >= RevealDegrees)
            {
                cardView.Show(candidate);
                cardView.Face.localScale = new Vector3(-1f, 1f, 1f);
                showsReplacement = true;
            }

            yield return null;
        }

        // 프레임 지연으로 공개 구간을 건너뛴 경우에도 교체 후보 표시
        if (!showsReplacement)
        {
            cardView.Show(candidate);
        }

        // 앞면 방향 복구 후 기본 크기에서 살짝 커졌다 돌아오는 착지
        card.localRotation = Quaternion.identity;
        cardView.Face.localScale = Vector3.one;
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
