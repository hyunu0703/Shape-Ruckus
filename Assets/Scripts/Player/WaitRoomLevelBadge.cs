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
    private int displayedLevel = -1;

    // 게이지 완주 후 숫자 확대와 복귀까지의 재생 상태
    private const float FullFillDuration = 0.45f;
    private const float FullHoldDuration = 0.18f;
    private const float PopDuration = 0.30f;
    private const float RiseFraction = 0.25f;
    private const float PeakScale = 1.35f;
    private double levelPopStartsAt = -1.0;
    private float displayedProgress;
    private bool hasChangedNumber;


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
                displayedLevel = -1;
                levelPopStartsAt = -1.0;
                levelLabel.rectTransform.localScale = Vector3.one;
            }
        }
    }


    // 누적 경험치에서 계산한 레벨과 진행률 표시
    internal void UpdateDisplay(int level, float progress, Vector2 position, bool showExperience)
    {
        // 원격 플레이어의 배지는 숫자와 배경만 표시
        root.localPosition = position;
        progressGauge.enabled = showExperience;

        // 첫 스냅샷은 현재 레벨과 로컬 진행률을 즉시 표시

        if (displayedLevel < 0)
        {
            displayedLevel = level;
            levelLabel.SetText("{0:0}", level);
            SetProgress(showExperience ? progress : 0f);
            return;
        }

        // 완주 연출 중 들어오는 경험치는 다음 게이지 목표에 반영
        if (levelPopStartsAt >= 0.0)
        {
            AnimateLevelUp();
            return;
        }

        // 로컬 게이지만 현재 위치에서 최신 경험치 목표까지 이동
        bool isLevelUp = level > displayedLevel;

        if (showExperience)
        {
            float targetProgress = isLevelUp ? 1f : progress;
            SetProgress(Mathf.MoveTowards(displayedProgress, targetProgress, Time.unscaledDeltaTime / FullFillDuration));
        }

        // 로컬은 게이지 완주 후, 원격은 레벨 증가 감지 즉시 숫자 연출 예약
        if (isLevelUp && (!showExperience || displayedProgress >= 1f))
        {
            hasChangedNumber = false;
            levelPopStartsAt = Time.unscaledTimeAsDouble + (showExperience ? FullHoldDuration : 0f);
        }
    }


    // 새 레벨 숫자를 확대했다가 원래 크기로 복귀
    private void AnimateLevelUp()
    {
        // 예약된 숫자 연출 시점부터 경과 시간 계산
        float popElapsed = (float)(Time.unscaledTimeAsDouble - levelPopStartsAt);

        if (popElapsed < 0f)
        {
            return;
        }

        // 새 레벨을 표시하며 빠르게 커졌다가 정상 크기로 복귀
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
            // 다음 레벨의 진행률은 빈 게이지부터 채움
            levelPopStartsAt = -1.0;
            SetProgress(0f);
        }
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
