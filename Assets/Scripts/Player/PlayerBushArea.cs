using UnityEngine;

/// <summary>
/// 전투 씬의 수풀 은신 범위와 본인 화면의 반투명 표시 관리
/// </summary>
public sealed class PlayerBushArea : MonoBehaviour
{
    // 수풀 표시와 복구할 원래 투명도
    private SpriteRenderer[] bushes;
    private float[] bushBaseAlphas;
    private const float ConcealedBushAlphaScale = 0.45f;


    // 같은 루트 아래의 수풀 표시와 원래 투명도 확보
    private void Awake()
    {
        // 배치된 스프라이트의 실제 크기를 은신 영역으로 사용
        this.bushes = GetComponentsInChildren<SpriteRenderer>();

        if (this.bushes.Length == 0)
        {
            Debug.LogError("PlayerBushArea의 수풀 SpriteRenderer 누락", this);
            enabled = false;
            return;
        }

        this.bushBaseAlphas = new float[this.bushes.Length];

        for (int index = 0; index < this.bushes.Length; index++)
        {
            this.bushBaseAlphas[index] = this.bushes[index].color.a;
        }
    }


    // 캐릭터 중심의 수풀 진입 여부 조회
    internal bool IsInsideBush(Vector2 position)
    {
        // 2D 표시 경계만 검사해 캐릭터와 수풀의 Z 좌표 차이 제외
        if (!enabled || this.bushes == null)
        {
            return false;
        }

        foreach (SpriteRenderer bush in this.bushes)
        {
            if (ContainsBushPosition(bush, position))
            {
                return true;
            }
        }

        return false;
    }


    // 본인 은신 위치에 겹치는 수풀만 반투명으로 표시
    internal void SetLocalBushConcealment(Vector2 position, bool isConcealed)
    {
        // 초기화 실패 시 표시 변경 중단
        if (this.bushes == null || this.bushBaseAlphas == null)
        {
            return;
        }

        // 원래 투명도를 기준으로 계산해 반복 호출에 따른 누적 흐려짐 방지
        for (int index = 0; index < this.bushes.Length; index++)
        {
            SpriteRenderer bush = this.bushes[index];

            if (bush == null)
            {
                continue;
            }

            bool fadeBush = isConcealed && ContainsBushPosition(bush, position);
            Color color = bush.color;
            color.a = this.bushBaseAlphas[index] * (fadeBush ? ConcealedBushAlphaScale : 1f);
            bush.color = color;
        }
    }


    // 수풀 표시의 2D 경계 안에 있는 위치인지 판정
    private static bool ContainsBushPosition(SpriteRenderer bush, Vector2 position)
    {
        // 비활성 수풀은 은신 및 반투명 표시 대상에서 제외
        if (bush == null || !bush.gameObject.activeInHierarchy)
        {
            return false;
        }

        Bounds bounds = bush.bounds;
        return position.x >= bounds.min.x && position.x <= bounds.max.x &&
            position.y >= bounds.min.y && position.y <= bounds.max.y;
    }


    // 맵 비활성화 시 수풀의 원래 투명도 복구
    private void OnDisable()
    {
        // 플레이 종료와 맵 재활성화에 은신 표시가 남지 않도록 정리
        SetLocalBushConcealment(Vector2.zero, false);
    }


}
