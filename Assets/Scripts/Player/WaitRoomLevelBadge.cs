using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 플레이어 체력바 옆의 레벨 숫자와 원형 경험치 진행률 표시
/// </summary>
internal sealed class WaitRoomLevelBadge
{
    // 월드 공간 배지 크기와 체력바 위 표시 순서
    private const float WorldSize = 0.6f;
    private const float CanvasScale = 0.005625f;
    private const float CanvasSize = WorldSize / CanvasScale;
    private const float LevelFontSize = 57.2f;
    private const float RingInset = CanvasSize * 0.09f;
    private const int SortingOrder = 5;
    private static readonly Color DiscColor = new(0.025f, 0.04f, 0.065f);
    private static readonly Color ProgressColor = new(1f, 0.81f, 0.32f);

    // 표시 위치와 진행률을 갱신할 배지 객체
    private readonly RectTransform root;
    private readonly TextMeshProUGUI levelLabel;
    private readonly Image progressGauge;
    private readonly CanvasGroup opacityGroup;
    private int displayedLevel;
    private int confirmedLevel;

    // 레벨업 숫자의 확대 비율과 게이지 보간 상태
    private const float RiseFraction = 0.25f;
    private const float PeakScale = 1.35f;
    private float displayedProgress;
    private float? levelUpFillStart;


    // 캐릭터를 따라가는 배경과 링 및 레벨 숫자 구성
    internal WaitRoomLevelBadge(Transform parent, TMP_Text healthLabel, Sprite discSprite)
    {
        // 기존 체력바 위쪽 렌더 순서에 월드 공간 캔버스 배치
        var canvasObject = new GameObject("Level Badge", typeof(RectTransform), typeof(Canvas));
        root = (RectTransform)canvasObject.transform;
        root.SetParent(parent, false);
        root.sizeDelta = Vector2.one * CanvasSize;
        root.localScale = Vector3.one * CanvasScale;
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        opacityGroup = canvasObject.AddComponent<CanvasGroup>();
        canvas.renderMode = RenderMode.WorldSpace;
        canvas.sortingOrder = SortingOrder;

        // 경험치가 비어 있을 때 보이는 어두운 원형 배경
        CreateDisc("Level Disc", discSprite, DiscColor);

        // 바깥 원을 12시 방향부터 시계 방향으로 채움
        progressGauge = CreateDisc("Level Progress", discSprite, ProgressColor);
        progressGauge.type = Image.Type.Filled;
        progressGauge.fillMethod = Image.FillMethod.Radial360;
        progressGauge.fillOrigin = (int)Image.Origin360.Top;
        progressGauge.fillClockwise = true;
        SetProgress(0f);

        // 안쪽 원으로 중앙을 덮어 경험치 진행률을 테두리에만 표시
        Image interior = CreateDisc("Level Interior", discSprite, DiscColor);
        interior.rectTransform.offsetMin = Vector2.one * RingInset;
        interior.rectTransform.offsetMax = -Vector2.one * RingInset;

        // 가운데 레벨 숫자에 체력 수치와 같은 글꼴 및 검은 외곽선 적용
        levelLabel = CreateGraphic<TextMeshProUGUI>("Level Value");
        levelLabel.font = healthLabel.font;
        levelLabel.fontSize = LevelFontSize;
        levelLabel.fontSharedMaterial = healthLabel.fontSharedMaterial;
        levelLabel.fontStyle = healthLabel.fontStyle;
        levelLabel.color = healthLabel.color;
        levelLabel.characterSpacing = healthLabel.characterSpacing;
        levelLabel.characterHorizontalScale = healthLabel.characterHorizontalScale;
        levelLabel.textWrappingMode = healthLabel.textWrappingMode;
        levelLabel.alignment = healthLabel.alignment;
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
                confirmedLevel = 0;
                levelUpFillStart = null;
                levelLabel.rectTransform.localScale = Vector3.one;
            }
        }
    }


    // 레벨 숫자와 경험치 배지 전체의 투명도 적용
    internal void SetOpacity(float alpha)
    {
        // 배경과 테두리 및 숫자에 동일한 투명도 적용
        opacityGroup.alpha = alpha;
    }


    // 레벨업 연출 표시와 숫자 확대 강도 반환
    internal float UpdateDisplay(int level, float progress, float? levelUpRemaining, Vector2 position, bool showExperience)
    {
        // 원격 플레이어의 배지는 숫자와 배경만 표시
        root.localPosition = position;
        progressGauge.enabled = showExperience;

        // 첫 표시는 최신 진행률을 사용하고 레벨 확정 뒤에는 게이지 초기화
        if (confirmedLevel != level)
        {
            SetProgress(confirmedLevel == 0 && showExperience && !levelUpRemaining.HasValue ? progress : 0f);
            confirmedLevel = level;
            levelUpFillStart = null;
        }

        // 확정 직전에는 다음 레벨 숫자를 미리 표시하고 남은 시간에 맞춰 확대 후 복귀
        float popElapsed = PlayerRoomState.LevelUpPopDuration - levelUpRemaining.GetValueOrDefault();
        bool isPopping = levelUpRemaining.HasValue && popElapsed >= 0f;
        int visibleLevel = isPopping ? level + 1 : level;

        if (displayedLevel != visibleLevel)
        {
            displayedLevel = visibleLevel;
            levelLabel.SetText("{0:0}", displayedLevel);
        }

        float popAmount = isPopping ? GetPopAmount(popElapsed) : 0f;
        levelLabel.rectTransform.localScale = Vector3.one * Mathf.Lerp(1f, PeakScale, popAmount);

        // 경험치 게이지가 있는 화면에서만 채우기 연출 적용
        if (!showExperience)
        {
            return popAmount;
        }

        if (levelUpRemaining.HasValue)
        {
            // 현재 게이지 위치에서 시작해 숫자 확대 전에 완주 후 유지
            levelUpFillStart ??= displayedProgress;
            float fillRemaining = levelUpRemaining.Value - PlayerRoomState.LevelUpHoldDuration - PlayerRoomState.LevelUpPopDuration;
            float fillProgress = 1f - Mathf.Clamp01(fillRemaining / PlayerRoomState.LevelUpFillDuration);
            SetProgress(Mathf.Lerp(levelUpFillStart.Value, 1f, fillProgress));
        }
        else
        {
            // 평상시에는 새로 획득한 경험치까지 게이지 이동
            SetProgress(Mathf.MoveTowards(displayedProgress, progress,
                Time.unscaledDeltaTime / PlayerRoomState.LevelUpFillDuration));
        }

        return popAmount;
    }


    // 레벨업 숫자에 공통으로 적용할 확대 강도 계산
    private static float GetPopAmount(float elapsed)
    {
        // 초반에 빠르게 최대 크기에 도달한 뒤 남은 시간 동안 원래 크기로 복귀
        float progress = Mathf.Clamp01(elapsed / PlayerRoomState.LevelUpPopDuration);
        float rise = Mathf.Clamp01(progress / RiseFraction);
        float fall = Mathf.Clamp01((1f - progress) / (1f - RiseFraction));
        return Mathf.Min(rise, fall);
    }


    // 바깥 테두리를 현재 진행률만큼 시계 방향으로 채움
    private void SetProgress(float progress)
    {
        // 경험치 목표가 갱신되면 현재 표시 위치에서 이어가도록 보관
        displayedProgress = progress;
        progressGauge.fillAmount = progress;
    }


    // 배지 안에서 원형 스프라이트를 한 겹 표시
    private Image CreateDisc(string graphicName, Sprite sprite, Color color)
    {
        // 배지 전체 영역을 채우는 원형 이미지 설정
        Image disc = CreateGraphic<Image>(graphicName);
        disc.sprite = sprite;
        disc.color = color;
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
