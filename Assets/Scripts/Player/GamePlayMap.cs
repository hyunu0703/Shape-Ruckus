using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 게임 맵의 시작과 부활 지점 및 사각형 경계와 바위 충돌과 수풀 영역 제공
/// </summary>
public sealed class GamePlayMap : MonoBehaviour
{
    // 그리드에 배치된 시작점과 부활점
    [SerializeField] private Transform[] startPoints;
    [SerializeField] private Transform[] respawnPoints;

    // 부활 직후 공격받지 않도록 적과 확보할 거리
    private const float SafeRespawnDistance = 10f;

    // 맵 경계와 이동 및 탄환을 막는 바위
    [SerializeField] private float mapSize = 48f;
    [SerializeField] private BoxCollider2D[] rocks;
    private const float ContactMargin = 0.01f;

    // 빠른 매칭 봇이 함께 사용할 정적 이동 격자
    private GamePlayBotNavigation botNavigation;

    internal float HalfSize => this.mapSize * 0.5f;
    internal BoxCollider2D[] Rocks => this.rocks;
    internal int StartCount => this.startPoints.Length;
    internal int RespawnCount => this.respawnPoints.Length;


    // 씬에 저장된 필수 배치와 충돌 참조 확인
    private void Awake()
    {
        // 누락된 지점으로 플레이어가 생성되지 않도록 설정 오류 기록
        if (this.mapSize <= 0f || this.startPoints == null || this.startPoints.Length < SharedSession.MaxPlayers ||
            this.respawnPoints == null || this.respawnPoints.Length == 0 || this.rocks == null ||
            System.Array.Exists(this.startPoints, point => point == null) ||
            System.Array.Exists(this.respawnPoints, point => point == null) ||
            System.Array.Exists(this.rocks, rock => rock == null))
        {
            Debug.LogError($"GamePlayMap의 맵 크기 또는 시작점 {SharedSession.MaxPlayers}곳 이상, 부활점, 바위 참조 오류", this);
            enabled = false;
            return;
        }

        // 수풀 묶음에 대기실과 공유하는 은신 영역 연결
        Transform bushRoot = transform.Find("Bushes");

        if (bushRoot == null)
        {
            Debug.LogError("GamePlayMap의 Bushes 수풀 묶음 누락", this);
            enabled = false;
            return;
        }

        if (!bushRoot.TryGetComponent(out PlayerBushArea bushArea))
        {
            bushRoot.gameObject.AddComponent<PlayerBushArea>();
        }

        // 생성 좌표는 유지하고 게임 카메라에 표시되는 사각형과 번호만 숨김
        HidePointRenderers(this.startPoints);
        HidePointRenderers(this.respawnPoints);
    }


    // 시작과 부활 지점의 실제 렌더링만 중단
    private static void HidePointRenderers(Transform[] points)
    {
        // Transform과 참조 연결을 유지해 생성 및 부활 로직에 계속 사용
        foreach (Transform point in points)
        {
            foreach (Renderer renderer in point.GetComponentsInChildren<Renderer>(true))
            {
                renderer.enabled = false;
            }
        }
    }


#if UNITY_EDITOR
    // 플레이 중에도 Scene 뷰에서만 생성 위치와 번호 표시
    private void OnDrawGizmos()
    {
        // 편집 모드에서는 기존 스프라이트를 사용하고 플레이 중에는 기즈모로 대체
        if (!Application.isPlaying)
        {
            return;
        }

        DrawPointGizmos(this.startPoints, new Color(0.88f, 0.23f, 0.56f), "");
        DrawPointGizmos(this.respawnPoints, new Color(0.12f, 0.79f, 0.86f), "R");
    }


    // Scene 편집 카메라에만 지점 사각형과 번호 표시
    private static void DrawPointGizmos(Transform[] points, Color color, string prefix)
    {
        // Game 뷰의 기즈모 옵션과 무관하게 Scene 뷰에만 표시
        if (points == null || Camera.current == null || Camera.current.cameraType != CameraType.SceneView)
        {
            return;
        }

        Gizmos.color = color;

        for (int index = 0; index < points.Length; index++)
        {
            if (points[index] == null)
            {
                continue;
            }

            Gizmos.DrawWireCube(points[index].position, Vector3.one);
            UnityEditor.Handles.Label(points[index].position, $"{prefix}{index + 1:00}");
        }
    }
#endif


    // 입장 순서에 대응하는 시작 위치 제공
    internal Vector2 GetStartPosition(int index)
    {
        // 호출자가 계산한 참가자 순서를 씬 시작 지점에 대응
        return this.startPoints[index % this.startPoints.Length].position;
    }


    // 봇의 시야와 경로에서 같은 바위 충돌 범위 사용
    internal bool IsBotSegmentClear(Vector2 from, Vector2 to, Vector2 clearance)
    {
        // 수직과 수평 이동에도 동일한 XY 선분과 확장된 바위 범위 사용
        Vector2 delta = to - from;
        float length = delta.magnitude;
        var ray = new Ray(from, delta);

        foreach (BoxCollider2D rock in this.rocks)
        {
            Bounds bounds = rock.bounds;
            bounds.Expand((Vector3)(clearance * 2f));

            if (bounds.Contains(from) || (length > 0f && bounds.IntersectRay(ray, out float distance) && distance <= length))
            {
                return false;
            }
        }

        return true;
    }


    // 같은 크기의 봇이 공유할 바위 우회 경로 계산기 구성
    internal GamePlayBotNavigation GetBotNavigation(Vector2 bodyExtents)
    {
        // 현재 경기의 정적 맵에서 최초 경로 요청에 한 번 구성
        this.botNavigation ??= new GamePlayBotNavigation(this, bodyExtents);
        return this.botNavigation;
    }

    // 적과 안전 거리를 둔 부활 지점 중 한 곳 선택
    internal Vector2 GetRespawnPosition(List<Vector2> enemyPositions)
    {
        // 안전한 지점이 없을 때 사용할 가장 먼 지점도 함께 기록
        Vector2 farthestPoint = default;
        float farthestDistance = -1f;
        Vector2 safePoint = default;
        int safeCount = 0;

        foreach (Transform point in this.respawnPoints)
        {
            // 적이 없으면 모든 지점을 안전한 후보로 처리
            Vector2 position = point.position;
            float nearestEnemy = float.PositiveInfinity;

            foreach (Vector2 enemyPosition in enemyPositions)
            {
                nearestEnemy = Mathf.Min(nearestEnemy, (enemyPosition - position).sqrMagnitude);
            }

            if (nearestEnemy > farthestDistance)
            {
                farthestDistance = nearestEnemy;
                farthestPoint = position;
            }

            // 추가 목록 없이 안전한 후보마다 같은 선택 확률 유지
            if (nearestEnemy >= SafeRespawnDistance * SafeRespawnDistance && Random.Range(0, ++safeCount) == 0)
            {
                safePoint = position;
            }
        }

        // 부활 권한을 가진 플레이어가 선택한 위치를 기존 이동 상태로 복제
        return safeCount > 0 ? safePoint : farthestPoint;
    }


    // 플레이어 크기를 반영한 경계 제한과 바위 표면 미끄러짐 처리
    internal Vector2 ResolveMovement(Vector2 position, Vector2 displacement, Vector2 extents)
    {
        // 축별 연속 구간 검사로 빠른 이동에서도 한 칸 바위 관통 방지
        float limitX = HalfSize - extents.x;
        float limitY = HalfSize - extents.y;
        float nextX = Mathf.Clamp(position.x + displacement.x, -limitX, limitX);

        foreach (BoxCollider2D rock in this.rocks)
        {
            Bounds bounds = rock.bounds;

            if (position.y + extents.y <= bounds.min.y || position.y - extents.y >= bounds.max.y)
            {
                continue;
            }

            if (displacement.x > 0f && position.x + extents.x <= bounds.min.x + ContactMargin)
            {
                nextX = Mathf.Min(nextX, bounds.min.x - extents.x - ContactMargin);
            }
            else if (displacement.x < 0f && position.x - extents.x >= bounds.max.x - ContactMargin)
            {
                nextX = Mathf.Max(nextX, bounds.max.x + extents.x + ContactMargin);
            }
        }

        position.x = nextX;
        float nextY = Mathf.Clamp(position.y + displacement.y, -limitY, limitY);

        foreach (BoxCollider2D rock in this.rocks)
        {
            Bounds bounds = rock.bounds;

            if (position.x + extents.x <= bounds.min.x || position.x - extents.x >= bounds.max.x)
            {
                continue;
            }

            if (displacement.y > 0f && position.y + extents.y <= bounds.min.y + ContactMargin)
            {
                nextY = Mathf.Min(nextY, bounds.min.y - extents.y - ContactMargin);
            }
            else if (displacement.y < 0f && position.y - extents.y >= bounds.max.y - ContactMargin)
            {
                nextY = Mathf.Max(nextY, bounds.max.y + extents.y + ContactMargin);
            }
        }

        // 충돌 처리 결과를 네트워크 위치 소유자에게 반환
        position.y = nextY;
        return position;
    }
}
