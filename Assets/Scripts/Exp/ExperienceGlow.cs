using UnityEngine;

/// <summary>
/// 드랍된 경험치 뒤의 빛을 깜빡이고 경험치 표시 여부에 맞춰 전환
/// </summary>
public sealed class ExperienceGlow : MonoBehaviour
{
    // 표시 여부를 따라갈 경험치 외형과 깜빡일 빛
    [SerializeField] private SpriteRenderer experienceAppearance;
    [SerializeField] private SpriteRenderer glowAppearance;

    // 깜빡임 주기와 가장 어두울 때의 투명도 및 크기 비율
    [Min(0.1f)]
    [SerializeField] private float pulsePeriod = 1f;
    [Range(0f, 1f)]
    [SerializeField] private float minimumAlpha = 0.3f;
    [Range(0.1f, 1f)]
    [SerializeField] private float minimumScale = 0.8f;

    // 가장 밝을 때 사용할 원래 크기와 색상
    private Vector3 fullScale;
    private Color fullColor;


    // 참조 검증과 원래 크기 및 색상 보관
    private void Awake()
    {
        // 경험치 본체를 깜빡이지 않도록 서로 다른 외형만 허용
        if (this.experienceAppearance == null || this.glowAppearance == null ||
            this.experienceAppearance == this.glowAppearance || this.pulsePeriod <= 0f)
        {
            Debug.LogError("ExperienceGlow의 외형 참조 또는 깜빡임 설정 오류", this);
            enabled = false;
            return;
        }

        this.fullScale = this.glowAppearance.transform.localScale;
        this.fullColor = this.glowAppearance.color;
    }


    // 경험치 표시가 확정된 뒤 같은 프레임의 빛 갱신
    private void LateUpdate()
    {
        // 상자 파괴 전과 획득 및 만료 후에는 빛도 숨김
        bool isVisible = this.experienceAppearance.enabled;
        this.glowAppearance.enabled = isVisible;

        if (!isVisible)
        {
            return;
        }

        // 시간에 따라 부드럽게 오가는 밝기를 투명도와 크기에 함께 적용
        float brightness = 0.5f + 0.5f * Mathf.Sin(Time.time / this.pulsePeriod * Mathf.PI * 2f);
        Color color = this.fullColor;
        color.a *= Mathf.Lerp(this.minimumAlpha, 1f, brightness);
        this.glowAppearance.color = color;
        this.glowAppearance.transform.localScale = this.fullScale * Mathf.Lerp(this.minimumScale, 1f, brightness);
    }
}
