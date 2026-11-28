using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 로딩 중 회전하는 부분 원형 링을 uGUI 그래픽으로 표시
/// </summary>
public sealed class LoadingRingGraphic : MaskableGraphic
{
    // 원호 길이와 두께 및 메시 분할 수
    private const float ArcDegrees = 270f;
    private const float InnerRadiusRatio = 0.78f;
    private const int SegmentCount = 36;


    // 정사각형 표시 영역 안에 균일한 두께의 원호 메시 생성
    protected override void OnPopulateMesh(VertexHelper mesh)
    {
        // 현재 사각형의 중심과 짧은 변을 기준으로 안쪽과 바깥쪽 원 반지름 계산
        mesh.Clear();
        Rect rect = GetPixelAdjustedRect();
        float outerRadius = Mathf.Min(rect.width, rect.height) * 0.5f;
        float innerRadius = outerRadius * InnerRadiusRatio;
        Vector2 center = rect.center;

        // 원호의 각 지점에 같은 방향의 바깥 정점과 안쪽 정점 추가
        for (int segment = 0; segment <= SegmentCount; segment++)
        {
            float radians = ArcDegrees * Mathf.Deg2Rad * segment / SegmentCount;
            var direction = new Vector2(Mathf.Cos(radians), Mathf.Sin(radians));
            mesh.AddVert(center + direction * outerRadius, color, Vector2.zero);
            mesh.AddVert(center + direction * innerRadius, color, Vector2.zero);
        }

        // 인접한 정점을 삼각형 두 개로 이어 빈 구간이 있는 링 완성
        for (int segment = 0; segment < SegmentCount; segment++)
        {
            int vertex = segment * 2;
            mesh.AddTriangle(vertex, vertex + 1, vertex + 2);
            mesh.AddTriangle(vertex + 2, vertex + 1, vertex + 3);
        }
    }
}
