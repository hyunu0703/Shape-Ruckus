using UnityEngine;

/// <summary>
/// 게임 맵의 시작과 부활 지점 및 사각형 경계와 바위 충돌과 수풀 영역 제공
/// </summary>
public sealed class GamePlayMap : MonoBehaviour
{
    // 그리드에 배치된 시작점과 부활점
    [SerializeField] private Transform[] startPoints;
    [SerializeField] private Transform[] respawnPoints;

    // 맵 경계와 이동 및 탄환을 막는 바위
    [SerializeField] private float mapSize = 64f;
    [SerializeField] private BoxCollider2D[] rocks;
    private const float ContactMargin = 0.01f;

    internal float HalfSize => this.mapSize * 0.5f;
    internal BoxCollider2D[] Rocks => this.rocks;
    internal int StartCount => this.startPoints.Length;
    internal int RespawnCount => this.respawnPoints.Length;


    // 씬에 저장된 필수 배치와 충돌 참조 확인
    private void Awake()
    {
        // 누락된 지점으로 플레이어가 생성되지 않도록 설정 오류 기록
        if (this.mapSize <= 0f || this.startPoints == null || this.startPoints.Length != 15 ||
            this.respawnPoints == null || this.respawnPoints.Length != 15 || this.rocks == null ||
            System.Array.Exists(this.startPoints, point => point == null) ||
            System.Array.Exists(this.respawnPoints, point => point == null) ||
            System.Array.Exists(this.rocks, rock => rock == null))
        {
            Debug.LogError("GamePlayMap의 맵 크기 또는 시작점 15곳, 부활점 15곳, 바위 참조 오류", this);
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


    // 확정된 AI 슬롯의 시작 지점에 정지 캐릭터 표시
    internal void ShowQuickMatchBots(int botSlots, SpriteRenderer appearance)
    {
        // 기존 캐릭터 스프라이트 참조 확인
        if (appearance == null || appearance.sprite == null)
        {
            Debug.LogError("빠른 매칭 AI 표시용 플레이어 스프라이트 누락", this);
            return;
        }

        // AI 전투 기능 없이 시작 위치에 외형만 생성
        int botNumber = 0;

        for (int slot = 0; slot < SharedSession.MaxPlayers; slot++)
        {
            if ((botSlots & (1 << slot)) == 0)
            {
                continue;
            }

            var bot = new GameObject($"AI {++botNumber:00}");
            bot.transform.SetParent(transform, true);
            bot.transform.position = GetStartPosition(slot);
            bot.transform.localScale = appearance.transform.localScale;
            var sprite = bot.AddComponent<SpriteRenderer>();
            sprite.sprite = appearance.sprite;
            sprite.sortingLayerID = appearance.sortingLayerID;
            sprite.sortingOrder = appearance.sortingOrder;
            sprite.color = new Color(0.65f, 0.75f, 0.9f);
        }
    }


    // 이미지에 배치된 부활 지점 중 한 곳 선택
    internal Vector2 GetRespawnPosition()
    {
        // 부활 권한을 가진 플레이어가 선택한 위치를 기존 이동 상태로 복제
        return this.respawnPoints[Random.Range(0, this.respawnPoints.Length)].position;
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
