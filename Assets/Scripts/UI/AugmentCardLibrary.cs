using System;
using TMPro;
using UnityEngine;

/// <summary>
/// 증강 카드 컨셉별 이미지와 강조 색상 및 공용 글꼴 보관
/// </summary>
[CreateAssetMenu(fileName = "AugmentCardLibrary", menuName = "Shape Ruckus/Augment Card Library")]
public sealed class AugmentCardLibrary : ScriptableObject
{
    // 이름판과 설명판의 글꼴
    [SerializeField] private TMP_FontAsset nameFont;
    [SerializeField] private Material nameMaterial;
    [SerializeField] private TMP_FontAsset descriptionFont;
    [SerializeField] private Material descriptionMaterial;

    // 컨셉별 카드 디자인
    [SerializeField] private Design[] designs;

    internal TMP_FontAsset NameFont => this.nameFont;
    internal Material NameMaterial => this.nameMaterial;
    internal TMP_FontAsset DescriptionFont => this.descriptionFont;
    internal Material DescriptionMaterial => this.descriptionMaterial;

    /// <summary>
    /// 컨셉 한 개의 글자 없는 카드 이미지와 핵심 효과 색상
    /// </summary>
    [Serializable]
    internal struct Design
    {
        // 카탈로그와 연결할 컨셉 및 표시 자료
        [SerializeField] private AugmentCatalog.CardTheme theme;
        [SerializeField] private Sprite sprite;
        [SerializeField] private Color emphasisColor;

        internal AugmentCatalog.CardTheme Theme => this.theme;
        internal Sprite Sprite => this.sprite;
        internal Color EmphasisColor => this.emphasisColor;
    }


    // 선택창 생성 전에 글꼴과 모든 컨셉의 이미지 등록 확인
    internal bool Validate()
    {
        bool isValid = true;

        if (this.nameFont == null || this.nameMaterial == null ||
            this.descriptionFont == null || this.descriptionMaterial == null)
        {
            Debug.LogError("증강 카드 글꼴 또는 글자 재질 참조 누락", this);
            isValid = false;
        }

        // 카탈로그에 추가한 컨셉의 등록 누락을 카드 표시 전에 보고
        foreach (AugmentCatalog.CardTheme theme in Enum.GetValues(typeof(AugmentCatalog.CardTheme)))
        {
            if (!TryGetDesign(theme, out Design design) || design.Sprite == null)
            {
                Debug.LogError($"증강 카드 디자인 누락: {theme}", this);
                isValid = false;
            }
        }

        return isValid;
    }


    // 카탈로그 컨셉에 등록된 카드 디자인 조회
    internal bool TryGetDesign(AugmentCatalog.CardTheme theme, out Design design)
    {
        // 적은 고정 목록의 순차 검색
        foreach (Design candidate in this.designs)
        {
            if (candidate.Theme == theme)
            {
                design = candidate;
                return true;
            }
        }

        design = default;
        return false;
    }
}
