using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 플레이어 체력바 옆의 레벨 숫자와 원형 경험치 진행률 표시
/// </summary>
internal sealed class WaitRoomLevelBadge
{
    // 월드 공간 배지 크기와 체력바 위 표시 순서
    private const float CanvasSize = 64f;
    private const float WorldSize = 0.36f;
    private const float LevelFontSize = 28f;
    private const float InteriorInset = CanvasSize * 0.09f;
    private const int SortingOrder = 5;
    private static readonly Color DiscColor = new(0.025f, 0.04f, 0.065f);
    private static readonly Color ProgressColor = new(1f, 0.81f, 0.32f);

    // 표시 위치와 진행률을 갱신할 배지 객체
    private readonly RectTransform root;
    private readonly TextMeshProUGUI levelLabel;
    private readonly Image progressGauge;
    private int displayedLevel = -1;

    // 게이지 완주 후 숫자 확대와 복귀까지의 재생 상태
    private const float FillDuration = 0.45f;
    private const float FullHoldDuration = 0.18f;
    private const float PopDuration = 0.30f;
    private const float RiseFraction = 0.25f;
    private const float PeakScale = 1.35f;
    private double levelUpStartedAt = -1.0;
    private float fillAtStart;
    private float displayedProgress;
    private bool hasChangedNumber;


    // 캐릭터를 따라가는 배경과 링 및 레벨 숫자 구성
    internal WaitRoomLevelBadge(Transform parent, TMP_FontAsset font, Sprite discSprite)
    {
        // 기존 체력바 위쪽 렌더 순서에 월드 공간 캔버스 배치
        var canvasObject = new GameObject("Level Badge", typeof(RectTransform), typeof(Canvas));
        root = (RectTransform)canvasObject.transform;
        root.SetParent(parent, false);
        root.sizeDelta = Vector2.one * CanvasSize;
        root.localScale = Vector3.one * (WorldSize / CanvasSize);
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = SortingOrder;

        // 노란 바깥 원과 검은 안쪽 원을 겹쳐 진행률이 비어도 노란 테두리 표시
        CreateDisc("Level Border", discSprite, ProgressColor, 0f);
        CreateDisc("Level Disc", discSprite, DiscColor, InteriorInset);

        // 같은 원형 스프라이트를 uGUI의 시계 방향 채우기로 잘라 검은 원 위에 표시
        progressGauge = CreateDisc("Level Progress", discSprite, ProgressColor, InteriorInset);
        progressGauge.type = Image.Type.Filled;
        progressGauge.fillMethod = Image.FillMethod.Radial360;
        progressGauge.fillOrigin = (int)Image.Origin360.Top;
        progressGauge.fillClockwise = true;
        SetProgress(0f);

        // 가운데 숫자에 기존 대기실 글꼴 적용
        levelLabel = CreateGraphic<TextMeshProUGUI>("Level Value");
        levelLabel.font = font;
        levelLabel.fontSize = LevelFontSize;
        levelLabel.fontStyle = FontStyles.Bold;
        levelLabel.alignment = TextAlignmentOptions.Center;
        levelLabel.outlineColor = Color.black;
        levelLabel.outlineWidth = 0.25f;
        canvasObject.SetActive(false);
    }


    // 체력바 상태에 맞춰 배지 표시 전환
    internal void SetVisible(bool isVisible)
    {
        // 표시가 변경될 때만 캔버스 활성 상태 갱신
        if (root.gameObject.activeSelf != isVisible)
        {
            root.gameObject.SetActive(isVisible);

            if (!isVisible)
            {
                // 다시 표시될 때 이전 레벨업 대신 현재 스냅샷으로 초기화
                displayedLevel = -1;
                levelUpStartedAt = -1.0;
                levelLabel.rectTransform.localScale = Vector3.one;
            }
        }
    }


    // 누적 경험치에서 계산한 레벨과 진행률 표시
    internal void UpdateDisplay(int level, float progress, Vector2 position)
    {
        // 첫 스냅샷은 현재 상태로 표시하고 이후 레벨 증가부터 연출 시작
        root.localPosition = position;

        if (displayedLevel < 0)
        {
            displayedLevel = level;
            levelLabel.SetText("{0:0}", level);
        }

        if (levelUpStartedAt < 0.0 && level > displayedLevel)
        {
            fillAtStart = displayedProgress;
            hasChangedNumber = false;
            levelUpStartedAt = Time.unscaledTimeAsDouble;
        }

        if (levelUpStartedAt >= 0.0)
        {
            AnimateLevelUp(level, progress);
            return;
        }

        SetProgress(progress);
    }


    // 한 바퀴 채운 뒤 레벨 숫자를 바꾸고 크기를 원래대로 복귀
    private void AnimateLevelUp(int targetLevel, float targetProgress)
    {
        // 이전 레벨의 진행률부터 한 바퀴를 완성한 상태까지 보간
        float elapsed = (float)(Time.unscaledTimeAsDouble - levelUpStartedAt);
        SetProgress(Mathf.Lerp(fillAtStart, 1f, elapsed / FillDuration));

        float popElapsed = elapsed - FillDuration - FullHoldDuration;

        if (popElapsed < 0f)
        {
            return;
        }

        // 완주 후 새 레벨을 표시하며 빠르게 커졌다가 정상 크기로 복귀
        if (!hasChangedNumber)
        {
            displayedLevel++;
            levelLabel.SetText("{0:0}", displayedLevel);
            hasChangedNumber = true;
        }

        float popProgress = Mathf.Clamp01(popElapsed / PopDuration);
        float rise = Mathf.Clamp01(popProgress / RiseFraction);
        float fall = Mathf.Clamp01((1f - popProgress) / (1f - RiseFraction));
        levelLabel.rectTransform.localScale = Vector3.one * Mathf.Lerp(1f, PeakScale, Mathf.Min(rise, fall));

        if (popProgress >= 1f)
        {
            // 연달아 오른 레벨은 다음 프레임에 빈 게이지부터 재생
            levelUpStartedAt = -1.0;
            SetProgress(displayedLevel == targetLevel ? targetProgress : 0f);
        }
    }


    // 검은 원의 중심부터 현재 진행률만큼 시계 방향으로 채움
    private void SetProgress(float progress)
    {
        // 다음 레벨업이 현재 표시된 지점에서 이어지도록 보관
        displayedProgress = progress;
        progressGauge.fillAmount = progress;
    }


    // 배지 안에서 원형 스프라이트를 한 겹 표시
    private Image CreateDisc(string graphicName, Sprite sprite, Color color, float inset)
    {
        // 같은 크기의 중앙 기준 여백을 적용해 원의 중심 유지
        Image disc = CreateGraphic<Image>(graphicName);
        disc.sprite = sprite;
        disc.color = color;
        disc.rectTransform.offsetMin = Vector2.one * inset;
        disc.rectTransform.offsetMax = Vector2.one * -inset;
        return disc;
    }


    // 배지 영역을 채우는 텍스트 또는 그래픽 추가
    private T CreateGraphic<T>(string graphicName) where T : Graphic
    {
        // 장식용 배지에 포인터 입력이 걸리지 않도록 처리
        var graphicObject = new GameObject(graphicName, typeof(RectTransform));
        var rect = (RectTransform)graphicObject.transform;
        rect.SetParent(root, false);
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        T graphic = graphicObject.AddComponent<T>();
        graphic.raycastTarget = false;
        return graphic;
    }
}
