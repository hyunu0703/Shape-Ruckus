using UnityEngine;

/// <summary>
/// 도감에서 선택한 도형과 표정을 전투 캐릭터의 몸체에 표시
/// </summary>
public sealed class PlayerShapeView : MonoBehaviour
{
    // 도형과 표정 이미지의 원본 도감 프리팹
    [SerializeField] private CharacterCatalog catalog;
    internal int ExpressionCount => this.catalog.ExpressionCount;

    // 피격 범위를 겸하는 몸체와 그 위의 표정
    [SerializeField] private SpriteRenderer body;
    [SerializeField] private SpriteRenderer expression;


    // 외형 표시에 필요한 프리팹 참조 확인
    private void Awake()
    {
        // 참조 누락 시 표정 갱신 중단
        if (this.catalog == null || this.body == null || this.expression == null)
        {
            Debug.LogError("PlayerShapeView의 도감, 몸체 또는 표정 참조 누락", this);
            enabled = false;
        }
    }


    // 메인 메뉴에서 저장한 도형과 표정 순서 조회
    internal bool TryGetSavedSelection(out int shapeIndex, out int expressionIndex)
    {
        // 저장 형식을 소유한 도감에 해석 위임
        return this.catalog.TryGetSavedSelection(out shapeIndex, out expressionIndex);
    }


    // 동기화된 도형과 표정을 몸체와 얼굴에 적용
    internal void Show(int shapeIndex, int expressionIndex)
    {
        // 몸체 표시 크기를 유지한 채 이미지와 도형별 얼굴 위치 교체
        this.body.sprite = this.catalog.GetShapeSprite(shapeIndex);
        this.expression.sprite = this.catalog.GetExpressionSprite(expressionIndex);
        Vector3 position = this.expression.transform.localPosition;
        Vector2 offset = this.catalog.GetExpressionOffset(shapeIndex) * this.body.size;
        this.expression.transform.localPosition = new Vector3(offset.x, offset.y, position.z);
    }


    // 몸체의 사망과 은신 및 투명도 표시를 표정에 반영
    private void LateUpdate()
    {
        // 이동 컴포넌트가 이번 프레임에 확정한 몸체 상태 사용
        this.expression.enabled = this.body.enabled;
        Color color = this.expression.color;
        color.a = this.body.color.a;
        this.expression.color = color;
    }
}
