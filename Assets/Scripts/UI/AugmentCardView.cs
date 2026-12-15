using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 증강 카드 한 장의 컨셉 이미지와 이름 및 설명 표시
/// </summary>
internal sealed class AugmentCardView
{
    // 모든 카드 이미지가 공유하는 원본 배치이며 왼쪽 아래가 원점
    internal static readonly Vector2 TemplateSize = new Vector2(498f, 686f);
    private static readonly Rect ArtArea = new Rect(-71f, -62f, 640f, 840f);
    internal static float ArtTopOverflow => ArtArea.yMax - TemplateSize.y;
    private static readonly Rect NameArea = new Rect(74f, 244f, 350f, 82f);
    private static readonly Rect DescriptionArea = new Rect(62f, 68f, 374f, 148f);

    // 이름과 설명의 자동 글자 크기 범위 및 핵심 효과 확대
    private const float NameFontSize = 38f;
    private const float DescriptionFontSize = 24f;
    private const float MinimumFontSize = 10f;
    private const float DescriptionLineSpacing = 12f;
    private const int EmphasisSizePercent = 115;
    private static readonly Color DescriptionColor = new Color32(43, 33, 68, 255);

    // 카드 이미지에 곱하는 버튼 상태 색상
    private static readonly Color HighlightColor = new Color32(235, 235, 235, 255);
    private static readonly Color PressedColor = new Color32(205, 205, 205, 255);

    // 현재 후보를 표시하는 요소
    private readonly AugmentCardLibrary library;
    private readonly Image art;
    private readonly TextMeshProUGUI nameLabel;
    private readonly TextMeshProUGUI descriptionLabel;

    // 선택창이 배치하고 연출하는 카드 영역과 앞면
    internal RectTransform Root { get; }
    internal RectTransform Face { get; }


    // 카드 전체를 선택 버튼으로 구성하고 이미지와 글자 생성
    internal AugmentCardView(Transform row, string objectName, AugmentCardLibrary library, Action onSelected)
    {
        this.library = library;

        // 카드 밖 장식을 제외한 몸체 영역에서만 클릭 수신
        var card = new GameObject(objectName, typeof(Image), typeof(Button));
        card.transform.SetParent(row, false);
        var hitArea = card.GetComponent<Image>();
        hitArea.color = Color.clear;
        Root = hitArea.rectTransform;

        // 리롤 회전 시 이미지와 글자를 함께 뒤집는 앞면
        Face = (RectTransform)new GameObject("앞면", typeof(RectTransform)).transform;
        Place(Face, Root, new Rect(Vector2.zero, TemplateSize));
        this.art = new GameObject("카드 이미지", typeof(Image)).GetComponent<Image>();
        Place(this.art.rectTransform, Face, ArtArea);
        this.art.raycastTarget = false;

        // 이름판과 설명판 위치에 후보별 문구 표시
        this.nameLabel = CreateLabel("증강 이름", NameArea, library.NameFont, NameFontSize, Color.white);
        this.nameLabel.fontSharedMaterial = library.NameMaterial;
        this.descriptionLabel = CreateLabel("증강 설명", DescriptionArea, library.DescriptionFont,
            DescriptionFontSize, DescriptionColor);
        this.descriptionLabel.fontSharedMaterial = library.DescriptionMaterial;
        this.descriptionLabel.lineSpacing = DescriptionLineSpacing;

        // 설명의 핵심 효과에 이름 글꼴을 태그로 사용하기 위한 등록
        MaterialReferenceManager.AddFontAsset(library.NameFont);

        // 카드 이미지의 명암으로 버튼 상태 표시
        var button = card.GetComponent<Button>();
        button.targetGraphic = this.art;
        button.navigation = new Navigation { mode = Navigation.Mode.None };
        ColorBlock colors = button.colors;
        colors.highlightedColor = HighlightColor;
        colors.pressedColor = PressedColor;
        button.colors = colors;
        button.onClick.AddListener(() => onSelected());
    }


    // 후보 증강의 컨셉 이미지와 이름 및 설명 표시
    internal void Show(int candidate)
    {
        // 등장 규칙과 같은 카탈로그 원본에서 문구와 컨셉 조회
        AugmentCatalog.Definition definition = AugmentCatalog.Get(candidate);

        if (!this.library.TryGetDesign(definition.Theme, out AugmentCardLibrary.Design design))
        {
            throw new InvalidOperationException($"증강 카드 디자인 누락: {definition.Theme}");
        }

        this.art.sprite = design.Sprite;
        this.nameLabel.SetText(definition.Name);

        // 굵게 표시한 핵심 효과에 컨셉 색상과 이름 글꼴 적용
        string color = ColorUtility.ToHtmlStringRGB(design.EmphasisColor);
        string description = definition.Description
            .Replace("<b>", $"<font=\"{this.library.NameFont.name}\"><size={EmphasisSizePercent}%><color=#{color}>")
            .Replace("</b>", "</color></size></font>");
        this.descriptionLabel.SetText(description);
    }


    // 지정한 카드 영역 안에서 크기가 자동 조절되는 글자 생성
    private TextMeshProUGUI CreateLabel(string objectName, Rect area, TMP_FontAsset font, float fontSize, Color color)
    {
        var label = new GameObject(objectName, typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        Place(label.rectTransform, Face, area);
        label.font = font;
        label.enableAutoSizing = true;
        label.fontSizeMin = MinimumFontSize;
        label.fontSizeMax = fontSize;

        // 카탈로그의 줄바꿈을 유지하고 긴 문구는 글자 크기로 조절
        label.textWrappingMode = TextWrappingModes.NoWrap;
        label.alignment = TextAlignmentOptions.Center;
        label.color = color;
        label.raycastTarget = false;
        return label;
    }


    // 카드 크기가 바뀌어도 원본 비율 위치 유지
    private static void Place(RectTransform rect, RectTransform parent, Rect area)
    {
        rect.SetParent(parent, false);
        rect.anchorMin = area.min / TemplateSize;
        rect.anchorMax = area.max / TemplateSize;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
    }
}
