using System;
using Fusion;
using UnityEngine;

/// <summary>
/// 대기실 피격 대상의 체력과 회복 및 피해 통지 관리
/// </summary>
public sealed class WaitRoomPlayerHealth : NetworkBehaviour
{
    // 최대 체력과 피격 범위의 기준 스프라이트
    [Min(1)]
    [SerializeField] private int maxHealth = 1000;
    [SerializeField] private SpriteRenderer appearance;
    [SerializeField] private bool regeneratesHealth;

    // 무피격 대기와 회복 주기
    private const float RecoveryDelay = 3f;
    private const float RecoveryInterval = 0.5f;
    private const float RecoveryFraction = 0.05f;

    // 현재 체력과 대기실 참가 상태
    [Networked]
    public int CurrentHealth { get; private set; }
    [Networked]
    private TickTimer RecoveryTimer { get; set; }
    private SharedSession session;

    // 실제 피해량과 대상 기준 명중 위치 및 탄환 방향 통지
    public event Action<int, Vector2, Vector2> Hit;

    // 확정된 피해와 독립적으로 재생할 명중 위치와 방향 통지
    public event Action<Vector2, Vector2> Impact;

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


    // 무피격 대기 종료 후 체력 회복
    public override void FixedUpdateNetwork()
    {
        // 상태 소유자만 예약한 회복 틱에 체력 변경
        if (!this.regeneratesHealth || !Object.HasStateAuthority || !IsInWaitRoom || !RecoveryTimer.Expired(Runner))
        {
            return;
        }

        // 최대 체력 이내에서 회복하고 부족한 경우에만 다음 회복 예약
        int recovered = Mathf.CeilToInt(this.maxHealth * RecoveryFraction);
        CurrentHealth = Mathf.Min(this.maxHealth, CurrentHealth + recovered);
        RecoveryTimer = CurrentHealth < this.maxHealth
            ? TickTimer.CreateFromSeconds(Runner, RecoveryInterval)
            : TickTimer.None;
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


    // 발사자 화면에서 충돌한 순간에 명중 연출 표시
    public void PreviewImpact(Vector2 hitOffset, Vector2 direction)
    {
        // 피격 확인을 기다리지 않고 섬광과 파편 및 소리만 요청
        if (IsInWaitRoom)
        {
            Impact?.Invoke(hitOffset, direction);
        }
    }


    // 피격 결과를 현재 체력에 반영
    public void ApplyDamage(int damage, Vector2 hitOffset, Vector2 direction, PlayerRef attacker)
    {
        // 대기실에 있는 대상의 상태 소유자만 체력 변경
        if (!IsInWaitRoom || !Object.HasStateAuthority || damage <= 0)
        {
            return;
        }

        // 새 명중 시 무피격 대기 재시작
        if (this.regeneratesHealth)
        {
            RecoveryTimer = TickTimer.CreateFromSeconds(Runner, RecoveryDelay);
        }

        // 체력은 네트워크 속성으로 복제하고 명중 정보는 화면 연출로 전달
        int appliedDamage = Mathf.Min(CurrentHealth, damage);
        CurrentHealth -= appliedDamage;
        RPC_ShowHit(appliedDamage, hitOffset, direction, attacker);
    }


    // 피해 이벤트를 모든 관전자 화면에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ShowHit(int damage, Vector2 hitOffset, Vector2 direction, PlayerRef attacker)
    {
        // 방을 떠난 클라이언트의 표시 갱신 제외
        if (!IsInWaitRoom)
        {
            return;
        }

        // 피해 숫자와 몸체 반응은 항상 확정 결과로 표시
        Hit?.Invoke(damage, hitOffset, direction);

        // 충돌을 이미 표시한 발사자에게 같은 섬광과 파편 및 소리 재생 생략
        if (Runner.LocalPlayer != attacker)
        {
            Impact?.Invoke(hitOffset, direction);
        }
    }
}
