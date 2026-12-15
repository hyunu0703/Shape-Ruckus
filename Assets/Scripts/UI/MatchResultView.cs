using System.Collections.Generic;
using Fusion;
using TMPro;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.UI;

/// <summary>
/// 확정된 경기 결과의 시상대와 순위표 및 로비 복귀 버튼 표시
/// </summary>
public sealed class MatchResultView : MonoBehaviour
{
    // 결과창을 올릴 Canvas와 글자 표시 에셋
    [SerializeField] private RectTransform canvas;
    [SerializeField] private TMP_FontAsset font;
    [SerializeField] private TMP_FontAsset numberFont;

    // 시상대 캐릭터 이미지를 제공하는 도감
    [SerializeField] private CharacterCatalog catalog;

    // 크림 플레이트 스타일의 결과창 아트
    [SerializeField] private Sprite tablePlate;
    [SerializeField] private Sprite podiumPlate;
    [SerializeField] private Sprite fill;
    [SerializeField] private Sprite localRow;
    [SerializeField] private Sprite lobbyButton;
    [SerializeField] private Sprite[] rankMedals;

    // 결과창 공통 색상과 Linear 색 공간에서 시안의 60% 어둡기로 보이는 배경 농도
    private static readonly Color BackdropColor = new(0f, 0f, 0f, 0.87f);
    private static readonly Color InkColor = new Color32(23, 73, 58, 255);
    private static readonly Color HeaderColor = new Color32(93, 128, 114, 255);
    private static readonly Color StripeColor = new Color32(231, 239, 207, 255);
    private static readonly Color LocalColor = new Color32(255, 203, 76, 255);
    private static readonly Color[] RankColors =
    {
        new Color32(255, 203, 76, 255), new Color32(227, 232, 239, 255), new Color32(237, 163, 106, 255)
    };

    // 모든 좌표의 기준이 되는 화면 크기와 비율 보정 대상
    private static readonly Vector2 ReferenceSize = new(1280f, 720f);
    private RectTransform content;

    // 1위를 가운데에 둔 시상대의 왼쪽 위치와 높이 및 캐릭터 크기
    private const int PodiumCount = 3;
    private const float PodiumWidth = 152f;
    private const float PodiumBottom = 556f;
    private const float PlateDepth = 9f;
    private static readonly float[] PodiumLefts = { 208f, 48f, 368f };
    private static readonly float[] PodiumHeights = { 310f, 250f, 220f };
    private static readonly float[] CharacterSizes = { 108f, 92f, 92f };

    // 4위부터 표시하는 순위표의 행과 열 중심
    private const float TableLeft = 574f;
    private const float TableWidth = 640f;
    private const float RowTop = 120f;
    private const float RowHeight = 59f;
    private const float RankX = 618f;
    private const float NicknameX = 802f;
    private const float KillX = 962f;
    private const float DeathX = 1054f;
    private const float ScoreX = 1145f;
    private const float MinimumFontSize = 12f;
    private static readonly Vector2 NicknameSize = new(264f, 40f);
    private static readonly Vector2 CountSize = new(80f, 40f);
    private static readonly Vector2 ScoreSize = new(90f, 40f);

    // 눌림 크기 효과와 함께 적용할 버튼 색상
    private const float HoverBrightness = 0.94f;
    private const float PressedBrightness = 0.78f;


    // 확정 결과를 한 번 생성하고 복귀 입력을 호출자에 연결
    internal void Show(RoomGameState room, PlayerRef localPlayer, UnityAction onReturn)
    {
        // 중복 생성과 참조가 빠진 결과창 차단
        if (this.content != null || !HasReferences())
        {
            return;
        }

        // 동점 순위는 공유하고 게임 중 순위표처럼 사람을 AI보다 먼저 표시
        var results = new List<MatchResult>(room.ResultCount);

        for (int index = 0; index < room.ResultCount; index++)
        {
            results.Add(room.Results[index]);
        }

        results.Sort((left, right) => left.Score != right.Score ? right.Score.CompareTo(left.Score) :
            (left.Player == PlayerRef.None) != (right.Player == PlayerRef.None) ?
                (left.Player == PlayerRef.None).CompareTo(right.Player == PlayerRef.None) :
            left.Player != right.Player ? left.Player.RawEncoded.CompareTo(right.Player.RawEncoded) :
            string.CompareOrdinal(left.Nickname.ToString(), right.Nickname.ToString()));

        // 전체 화면 배경으로 뒤쪽 입력을 막고 기준 크기의 배치 영역 생성
        Image backdrop = GamePlayHud.CreateImage(this.canvas, "MatchResults", null, Vector2.zero, Vector2.zero, Vector2.zero);
        backdrop.rectTransform.anchorMax = Vector2.one;
        backdrop.color = BackdropColor;
        backdrop.raycastTarget = true;
        this.content = (RectTransform)new GameObject("Content", typeof(RectTransform)).transform;
        this.content.SetParent(backdrop.transform, false);
        this.content.sizeDelta = ReferenceSize;
        FitContent();

        // 상위 세 명은 시상대에 두고 나머지는 표에 표시
        if (results.Count > PodiumCount)
        {
            CreateTable();
        }

        int rank = 0;

        for (int index = 0; index < results.Count; index++)
        {
            if (index == 0 || results[index].Score != results[index - 1].Score)
            {
                rank = index + 1;
            }

            bool isLocal = results[index].Player != PlayerRef.None && results[index].Player == localPlayer;

            if (index < PodiumCount)
            {
                CreatePodium(index, rank, results[index], isLocal);
            }
            else
            {
                CreateRow(index - PodiumCount, rank, results[index], isLocal);
            }
        }

        CreateLobbyButton(onReturn);
    }


    // 결과창 생성에 필요한 참조 확인
    private bool HasReferences()
    {
        // 누락된 에셋으로 일부만 보이는 결과창 생성 방지
        if (this.canvas != null && this.font != null && this.numberFont != null &&
            this.catalog != null && this.tablePlate != null && this.podiumPlate != null && this.fill != null &&
            this.localRow != null && this.lobbyButton != null && this.rankMedals != null &&
            this.rankMedals.Length == PodiumCount && System.Array.IndexOf(this.rankMedals, null) < 0)
        {
            return true;
        }

        Debug.LogError("MatchResultView의 Canvas, 폰트, 도감 또는 아트 참조 누락", this);
        return false;
    }


    // 화면 크기 변경 시 결과창 크기 재계산
    private void OnRectTransformDimensionsChange()
    {
        // 결과 표시 전의 Canvas 변경 제외
        if (this.content != null)
        {
            FitContent();
        }
    }


    // 가로로 긴 화면에서도 버튼까지 보이도록 전체 배치 축소
    private void FitContent()
    {
        // 너비 기준 Canvas에서 부족해진 높이만 비율로 보정
        float scale = Mathf.Min(1f, this.canvas.rect.height / ReferenceSize.y);
        this.content.localScale = new Vector3(scale, scale, 1f);
    }


    // 순위에 맞는 높이의 시상대와 캐릭터 및 기록 생성
    private void CreatePodium(int index, int rank, MatchResult result, bool isLocal)
    {
        // 표시 순서에 따른 단상과 공유 순위에 따른 메달 색상 배치
        float height = PodiumHeights[index];
        float top = PodiumBottom - height;
        float center = PodiumLefts[index] + PodiumWidth * 0.5f;
        CreateSliced("Podium", this.podiumPlate, center, top + (height + PlateDepth) * 0.5f,
            new Vector2(PodiumWidth, height + PlateDepth), Color.white);
        CreateSliced("RankStrip", this.fill, center, top + 27f, new Vector2(136f, 38f), RankColors[rank - 1]);
        CreateImage("RankMedal", this.rankMedals[rank - 1], center, top + 29f, new Vector2(45.6f, 49.4f));

        // 경기에서 사용한 도형과 표정을 도감의 얼굴 위치에 맞춰 표시
        float size = CharacterSizes[index];
        Image body = CreateImage("Character", this.catalog.GetShapeSprite(result.ShapeIndex), center,
            top - size * 0.5f, Vector2.one * size);
        GamePlayHud.CreateImage(body.transform, "Expression", this.catalog.GetExpressionSprite(result.ExpressionIndex),
            Vector2.one * 0.5f, this.catalog.GetExpressionOffset(result.ShapeIndex) * size, Vector2.one * size);

        // 시상대에 오른 로컬 플레이어의 닉네임 강조
        if (isLocal)
        {
            CreateSliced("LocalHighlight", this.fill, center, top + 77f, new Vector2(136f, 32f), LocalColor);
        }

        CreateLabel("Nickname", result.Nickname.ToString(), this.font, 21f, center, top + 77f, new Vector2(128f, 32f));
        CreateLabel("Score", result.Score.ToString(), this.numberFont, 31f, center, top + 111f, new Vector2(132f, 40f));
        CreateSliced("Stats", this.fill, center, top + 156f, new Vector2(124f, 36f), StripeColor);
        CreateLabel("KillHeader", "킬", this.font, 15f, center - 47f, top + 156f, new Vector2(24f, 30f));
        CreateLabel("Kills", result.Kills.ToString(), this.numberFont, 19f, center - 23f, top + 156f, new Vector2(28f, 30f));
        CreateLabel("DeathHeader", "데스", this.font, 15f, center + 10f, top + 156f, new Vector2(36f, 30f));
        CreateLabel("Deaths", result.Deaths.ToString(), this.numberFont, 19f, center + 41f, top + 156f, new Vector2(28f, 30f));
    }


    // 순위표 판과 열 제목 생성
    private void CreateTable()
    {
        // 최대 참가자 수의 나머지 행이 들어가는 고정 크기 사용
        CreateSliced("Table", this.tablePlate, 894f, 316.5f, new Vector2(676f, 497f), Color.white);
        const float headerY = 102f;
        const float headerFontSize = 18f;
        CreateLabel("RankHeader", "순위", this.font, headerFontSize, RankX, headerY, CountSize).color = HeaderColor;
        CreateLabel("NicknameHeader", "닉네임", this.font, headerFontSize, NicknameX, headerY, NicknameSize,
            TextAlignmentOptions.Left).color = HeaderColor;
        CreateLabel("KillHeader", "킬", this.font, headerFontSize, KillX, headerY, CountSize).color = HeaderColor;
        CreateLabel("DeathHeader", "데스", this.font, headerFontSize, DeathX, headerY, CountSize).color = HeaderColor;
        CreateLabel("ScoreHeader", "점수", this.font, headerFontSize, ScoreX, headerY, ScoreSize,
            TextAlignmentOptions.Right).color = HeaderColor;
    }


    // 한 참가자의 순위와 닉네임 및 전투 기록 행 생성
    private void CreateRow(int row, int rank, MatchResult result, bool isLocal)
    {
        // 로컬 플레이어는 노란 줄로 강조하고 나머지는 한 줄씩 교차 색상 적용
        float y = RowTop + (row + 0.5f) * RowHeight;
        float center = TableLeft + TableWidth * 0.5f;

        if (isLocal)
        {
            CreateSliced("LocalRow", this.localRow, center, y, new Vector2(TableWidth + 4f, RowHeight + 2f), Color.white);
        }
        else if (row % 2 == 0)
        {
            CreateSliced("RowStripe", this.fill, center, y, new Vector2(TableWidth, RowHeight - 2f), StripeColor);
        }

        CreateLabel("Rank", rank.ToString(), this.numberFont, 24f, RankX, y, CountSize);
        CreateLabel("Nickname", result.Nickname.ToString(), this.font, 22f, NicknameX, y, NicknameSize, TextAlignmentOptions.Left);
        CreateLabel("Kills", result.Kills.ToString(), this.numberFont, 23f, KillX, y, CountSize);
        CreateLabel("Deaths", result.Deaths.ToString(), this.numberFont, 23f, DeathX, y, CountSize);
        CreateLabel("Score", result.Score.ToString(), this.numberFont, 24f, ScoreX, y, ScoreSize, TextAlignmentOptions.Right);
    }


    // 눌림 효과가 있는 로비 복귀 버튼 생성
    private void CreateLobbyButton(UnityAction onReturn)
    {
        // 참조 지정 전 버튼 초기화를 막기 위해 비활성 상태로 구성
        const float buttonY = 625.5f;
        Vector2 size = new Vector2(300f, 71f);
        Image hitArea = CreateImage("LobbyButton", null, ReferenceSize.x * 0.5f, buttonY, size);
        hitArea.gameObject.SetActive(false);
        hitArea.color = Color.clear;
        hitArea.raycastTarget = true;

        // 입력 영역은 유지하고 자식 이미지와 글자만 함께 축소
        Image visual = GamePlayHud.CreateImage(hitArea.transform, "Visual", this.lobbyButton,
            Vector2.one * 0.5f, Vector2.zero, size);
        TMP_Text label = CreateLabel("Label", "로비로 돌아가기", this.numberFont, 26f, 0f, 0f, new Vector2(210f, 44f));
        label.rectTransform.SetParent(visual.transform, false);
        label.rectTransform.anchorMin = Vector2.one * 0.5f;
        label.rectTransform.anchorMax = Vector2.one * 0.5f;
        label.rectTransform.anchoredPosition = new Vector2(20f, 4f);
        label.color = Color.white;

        // 마우스를 올리거나 누르는 동안 버튼 색상도 함께 변경
        PressFeedbackButton button = hitArea.gameObject.AddComponent<PressFeedbackButton>();
        button.targetGraphic = visual;
        ColorBlock colors = button.colors;
        colors.highlightedColor = new Color(HoverBrightness, HoverBrightness, HoverBrightness);
        colors.pressedColor = new Color(PressedBrightness, PressedBrightness, PressedBrightness);
        colors.selectedColor = Color.white;
        button.colors = colors;
        button.onClick.AddListener(onReturn);
        hitArea.gameObject.SetActive(true);
    }


    // 기준 화면의 왼쪽 위에서 잰 중심 좌표에 이미지 생성
    private Image CreateImage(string objectName, Sprite sprite, float x, float y, Vector2 size)
    {
        // 아래로 증가하는 배치 좌표를 uGUI 좌표로 변환
        return GamePlayHud.CreateImage(this.content, objectName, sprite, new Vector2(0f, 1f), new Vector2(x, -y), size);
    }


    // 모서리 모양을 유지하며 크기가 바뀌는 판 이미지 생성
    private void CreateSliced(string objectName, Sprite sprite, float x, float y, Vector2 size, Color color)
    {
        // 스프라이트 테두리를 제외한 가운데만 확장
        Image image = CreateImage(objectName, sprite, x, y, size);
        image.type = Image.Type.Sliced;
        image.color = color;
    }


    // 영역을 넘는 내용은 줄이거나 말줄임하는 결과 글자 생성
    private TMP_Text CreateLabel(string objectName, string value, TMP_FontAsset labelFont, float fontSize, float x, float y,
        Vector2 size, TextAlignmentOptions alignment = TextAlignmentOptions.Center)
    {
        // 이미지와 같은 왼쪽 위 기준 중심 좌표에 배치
        TMP_Text text = new GameObject(objectName, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TMP_Text>();
        RectTransform rect = text.rectTransform;
        rect.SetParent(this.content, false);
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = rect.anchorMin;
        rect.anchoredPosition = new Vector2(x, -y);
        rect.sizeDelta = size;

        // 닉네임의 서식 태그를 해석하지 않고 그대로 표시
        text.font = labelFont;
        text.fontStyle = labelFont == this.font ? FontStyles.Bold : FontStyles.Normal;
        text.color = InkColor;
        text.alignment = alignment;
        text.richText = false;
        text.raycastTarget = false;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.overflowMode = TextOverflowModes.Ellipsis;
        text.enableAutoSizing = true;
        text.fontSizeMin = Mathf.Min(MinimumFontSize, fontSize);
        text.fontSizeMax = fontSize;
        text.text = value;
        return text;
    }
}
