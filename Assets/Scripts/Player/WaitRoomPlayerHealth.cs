using Fusion;
using UnityEngine;

/// <summary>
/// 대기실 플레이어의 체력 소유와 피격 범위 제공
/// </summary>
public sealed class WaitRoomPlayerHealth : NetworkBehaviour
{
    // 최대 체력과 피격 범위의 기준 스프라이트
    [Min(1)]
    [SerializeField] private int maxHealth = 100;
    [SerializeField] private SpriteRenderer appearance;

    // 현재 체력과 대기실 참가 상태
    [Networked]
    public int CurrentHealth { get; private set; }
    private SharedSession session;

    public bool IsInWaitRoom => Object != null && Object.IsValid && this.session != null &&
        this.session.CurrentScreen == SharedSession.Screen.Room;
    public float HealthFraction => Mathf.Clamp01((float)CurrentHealth / this.maxHealth);


    // 피격 범위 참조 검증
    private void Awake()
    {
        // 외형과 동일한 피격 범위에 필요한 참조 누락 기록
        if (this.appearance == null)
        {
            Debug.LogError("WaitRoomPlayerHealth의 SpriteRenderer 참조 누락", this);
        }
    }


    // 입장 시 체력 초기화
    public override void Spawned()
    {
        // 체력은 캐릭터의 상태 권한에서만 초기화
        this.session = SharedSession.Instance;

        if (Object.HasStateAuthority)
        {
            CurrentHealth = this.maxHealth;
        }
    }


    // 외형 기준의 현재 피격 범위 조회
    public bool TryGetHitBounds(out Bounds bounds)
    {
        // 씬 이동 중 표시에서 빠진 캐릭터 제외
        if (!IsInWaitRoom || this.appearance == null)
        {
            bounds = default;
            return false;
        }

        // 렌더링된 상대 위치와 같은 범위 반환
        bounds = this.appearance.bounds;
        return true;
    }


    // 피격 결과를 현재 체력에 반영
    public void ApplyDamage(int damage)
    {
        // 대기실에 있는 대상의 상태 소유자만 체력 변경
        if (!IsInWaitRoom || !Object.HasStateAuthority || damage <= 0)
        {
            return;
        }

        // 0 미만으로 내려가지 않도록 제한 후 복제
        CurrentHealth = Mathf.Max(0, CurrentHealth - damage);
    }
}
