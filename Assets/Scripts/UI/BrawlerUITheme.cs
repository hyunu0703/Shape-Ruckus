using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 씬 UI와 실행 중 생성 UI에서 공유하는 도형 브롤 테마 표현
/// </summary>
public static class BrawlerUITheme
{
    // 화면 역할별 공통 색상
    public static readonly Color Ink = new Color32(13, 23, 52, 255);
    public static readonly Color Panel = new Color32(30, 66, 132, 255);
    public static readonly Color Gold = new Color32(255, 205, 56, 255);
    public static readonly Color Cyan = new Color32(66, 223, 255, 255);
    public static readonly Color Coral = new Color32(255, 91, 111, 255);
    public static readonly Color Mint = new Color32(84, 236, 165, 255);
    private static readonly Color[] ClassColors = { Coral, Gold, Mint, new Color32(184, 132, 255, 255) };

    // Resources에서 한 번 읽어 공유하는 프레임과 캐릭터 초상
    private const string ResourcePath = "UI/Brawler/";
    private const float TextOutline = 0.15f;
    private static readonly Dictionary<string, Sprite> Sprites = new Dictionary<string, Sprite>();
    private static readonly Sprite[] Portraits = new Sprite[4];


    // 이름에 대응하는 공통 UI 스프라이트 조회
    public static Sprite GetSprite(string name)
    {
        // 실행 중 반복적인 리소스 탐색 대신 최초 로드 결과 재사용
        if (!Sprites.TryGetValue(name, out Sprite sprite))
        {
            sprite = Resources.Load<Sprite>(ResourcePath + name);

            if (sprite == null)
            {
                Debug.LogError($"도형 브롤 UI 리소스 누락: {ResourcePath}{name}");
                return null;
            }

            Sprites.Add(name, sprite);
        }

        return sprite;
    }


    // 균일한 2×2 원본 아틀라스에서 직종별 초상 조회
    public static Sprite GetPortrait(int index)
    {
        // 직종 번호가 없는 증강에는 공통 보석 문양 사용
        if (index < 0 || index >= Portraits.Length)
        {
            return GetSprite("AugmentBadge");
        }

        if (Portraits[index] == null)
        {
            Texture2D atlas = Resources.Load<Texture2D>(ResourcePath + "ClassPortraits");

            if (atlas == null)
            {
                Debug.LogError("도형 브롤 직종 초상 아틀라스 누락");
                return null;
            }

            // 이미지의 왼쪽 위부터 직종 선택 순서로 사분면 연결
            float width = atlas.width * 0.5f;
            float height = atlas.height * 0.5f;
            var rect = new Rect(index % 2 * width, (1 - index / 2) * height, width, height);
            Portraits[index] = Sprite.Create(atlas, rect, new Vector2(0.5f, 0.5f), 100f);
            Portraits[index].name = $"ClassPortrait{index + 1}";
        }

        return Portraits[index];
    }


    // 직종 초상과 동일한 순서의 강조색 조회
    public static Color GetClassColor(int index)
    {
        // 유효한 직종만 고유 색상으로 표시
        return index >= 0 && index < ClassColors.Length ? ClassColors[index] : Cyan;
    }


    // 읽기 쉬운 검은고딕 라벨과 짙은 윤곽선 적용
    public static void StyleText(TMP_Text text, TMP_FontAsset font, bool dark = false)
    {
        // 입력받은 폰트를 원본으로 사용하고 한글 합성 굵기 제거
        text.font = font;
        text.fontStyle = FontStyles.Normal;
        text.color = dark ? Ink : Color.white;
        text.outlineColor = Ink;
        text.outlineWidth = dark ? 0f : TextOutline;
        text.extraPadding = true;
    }


    // 크기 변화에도 외곽선과 입체감을 유지하는 패널 적용
    public static void StylePanel(Image image, Color color, string spriteName = "Panel")
    {
        // 9분할 프레임의 모서리 두께 보존
        image.sprite = GetSprite(spriteName);
        image.type = Image.Type.Sliced;
        image.color = color;
    }


    // 기존 클릭 이벤트와 눌림 연출을 보존한 버튼 색상 적용
    public static void StyleButton(Button button, Color color)
    {
        // PressFeedbackButton의 자식 표시 영역도 기존 Target Graphic 재사용
        if (button.targetGraphic is Image image)
        {
            StylePanel(image, Color.white, "Button");
        }

        ColorBlock colors = button.colors;
        colors.normalColor = color;
        colors.highlightedColor = Color.Lerp(color, Color.white, 0.18f);
        colors.selectedColor = colors.highlightedColor;
        colors.pressedColor = Color.Lerp(color, Ink, 0.24f);
        colors.disabledColor = new Color32(94, 111, 146, 200);
        colors.colorMultiplier = 1f;
        colors.fadeDuration = 0.08f;
        button.colors = colors;

        // 노란 주요 버튼의 어두운 글자와 보조 버튼의 흰 글자 구분
        foreach (TMP_Text label in button.GetComponentsInChildren<TMP_Text>(true))
        {
            StyleText(label, label.font, color == Gold || color == Mint);
        }
    }


    // 동적 화면에서 사용하는 장식 전용 이미지 생성
    public static Image CreateImage(Transform parent, string name, Sprite sprite, Color color,
        Vector2 min, Vector2 max)
    {
        // 클릭은 기존 카드와 버튼에서 처리하여 장식의 입력 가로채기 방지
        var image = new GameObject(name, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        image.sprite = sprite;
        image.color = color;
        image.raycastTarget = false;
        image.rectTransform.anchorMin = min;
        image.rectTransform.anchorMax = max;
        image.rectTransform.offsetMin = Vector2.zero;
        image.rectTransform.offsetMax = Vector2.zero;
        return image;
    }


    // 동적 제목과 사용 안내 라벨 생성
    public static TMP_Text CreateText(Transform parent, string name, string value, TMP_FontAsset font,
        float size, Vector2 min, Vector2 max)
    {
        // 전달받은 원본 문구를 화면 비율에 맞춘 영역에 표시
        var label = new GameObject(name, typeof(RectTransform), typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        label.transform.SetParent(parent, false);
        label.rectTransform.anchorMin = min;
        label.rectTransform.anchorMax = max;
        label.rectTransform.offsetMin = Vector2.zero;
        label.rectTransform.offsetMax = Vector2.zero;
        label.text = value;
        label.fontSize = size;
        label.enableAutoSizing = true;
        label.fontSizeMin = size * 0.65f;
        label.fontSizeMax = size;
        label.alignment = TextAlignmentOptions.Center;
        label.raycastTarget = false;
        StyleText(label, font);
        return label;
    }
}
