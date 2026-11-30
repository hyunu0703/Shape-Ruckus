using System;
using Fusion;
using UnityEngine;

/// <summary>
/// 박스 체력과 재생성 관리 및 파괴 시 드랍되는 경험치 표시
/// </summary>
public sealed class ExperienceBox : NetworkBehaviour
{
    // 박스와 경험치 외형 및 드랍과 재생성 설정
    [SerializeField] private SpriteRenderer boxAppearance;
    [SerializeField] private SpriteRenderer experienceAppearance;
    [Min(0.01f)]
    [SerializeField] private float dropDistance = 1.25f;
    [Min(0.01f)]
    [SerializeField] private float dropDuration = 0.3f;
    [Min(0.01f)]
    [SerializeField] private float respawnDelay = 5f;

    // 상태 권한이 확정한 피해량과 드랍 궤적 및 재생성 시각
    internal const int MaxHealth = 500;
    private const float FullTurnDegrees = 360f;
    [Networked]
    private int DamageTaken { get; set; }
    [Networked]
    private Vector2 DropOffset { get; set; }
    [Networked]
    private TickTimer DropTimer { get; set; }
    [Networked]
    private TickTimer RespawnTimer { get; set; }
    private bool IsBroken => DamageTaken >= MaxHealth;

    // HUD가 읽는 복제 체력과 각 클라이언트의 확정 피해 통지
    internal bool IsAvailable => enabled && Object != null && Object.IsValid;
    internal int CurrentHealth => IsAvailable ? MaxHealth - DamageTaken : 0;
    internal event Action<int> DamageDisplayed;


    // 씬에 연결된 박스와 경험치 외형 검증
    private void Awake()
    {
        // 두 외형을 독립적으로 전환할 수 없으면 피해 처리와 표시 중단
        if (this.boxAppearance == null || this.experienceAppearance == null ||
            this.boxAppearance == this.experienceAppearance || this.experienceAppearance.transform == transform ||
            this.dropDistance <= 0f || this.dropDuration <= 0f || this.respawnDelay <= 0f)
        {
            Debug.LogError("ExperienceBox의 외형 참조 또는 드랍 설정 오류", this);
            enabled = false;
        }
    }


    // 사격 판정에 파괴 전 박스의 월드 범위 제공
    internal bool TryGetHitBounds(out Bounds bounds)
    {
        // 스폰이 완료되고 아직 체력이 남은 박스만 명중 후보에 포함
        bounds = default;

        if (!IsAvailable || IsBroken)
        {
            return false;
        }

        bounds = this.boxAppearance.bounds;
        return true;
    }


    // 박스 상태 권한에서 탄환 피해와 드랍 위치 확정
    internal void ApplyDamage(int damage)
    {
        // 여러 참가자가 같은 시점에 맞혀도 최초 파괴 한 번만 드랍 확정
        if (!IsAvailable || !Object.HasStateAuthority || IsBroken || damage <= 0)
        {
            return;
        }

        int appliedDamage = Mathf.Min(damage, MaxHealth - DamageTaken);
        DamageTaken += appliedDamage;

        if (IsBroken)
        {
            // 박스 중심에서 설정 거리만큼 떨어진 목적지를 전체 원에서 균등하게 선택
            float angle = UnityEngine.Random.Range(0f, FullTurnDegrees) * Mathf.Deg2Rad;
            DropOffset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * this.dropDistance;
            DropTimer = TickTimer.CreateFromSeconds(Runner, this.dropDuration);
            RespawnTimer = TickTimer.CreateFromSeconds(Runner, this.respawnDelay);
        }

        // 체력 스냅샷 사이에 여러 번 맞아도 각 피해 숫자를 참가자 전원에게 전달
        RPC_ShowDamage(appliedDamage);
    }


    // 상태 권한이 확정한 실제 피해 수치를 로컬 HUD에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ShowDamage(int damage)
    {
        // 접속 중인 참가자의 표시만 갱신하고 체력은 복제 상태에서 조회
        DamageDisplayed?.Invoke(damage);
    }


    // 파괴 시점으로부터 설정 시간이 지나면 같은 자리에서 박스 재생성
    public override void FixedUpdateNetwork()
    {
        // 현재 상태 권한만 타이머 만료와 박스 체력 초기화 확정
        if (!enabled || !Object.HasStateAuthority || !IsBroken || !RespawnTimer.Expired(Runner))
        {
            return;
        }

        // 이전 경험치를 숨기고 새 박스의 피해와 드랍 상태 초기화
        DamageTaken = 0;
        DropOffset = Vector2.zero;
        DropTimer = TickTimer.None;
        RespawnTimer = TickTimer.None;
    }


    // 파괴 전후 외형 전환과 경험치 위치 표시
    public override void Render()
    {
        // 스냅샷에 있는 파괴 상태와 목적지를 모든 참가자의 화면에 반영
        if (!enabled)
        {
            return;
        }

        bool isBroken = IsBroken;
        this.boxAppearance.enabled = !isBroken;
        this.experienceAppearance.enabled = isBroken;

        if (isBroken)
        {
            // 박스 중심에서 목적지까지 이동한 뒤 같은 위치에 정착
            float remaining = DropTimer.RemainingTime(Runner) ?? 0f;
            float progress = Mathf.Clamp01(1f - remaining / this.dropDuration);
            this.experienceAppearance.transform.position = transform.position +
                (Vector3)(DropOffset * Mathf.SmoothStep(0f, 1f, progress));
        }
    }
}
