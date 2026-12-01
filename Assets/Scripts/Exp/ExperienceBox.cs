using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 박스 체력과 재생성 관리 및 드랍된 경험치의 획득 확정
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
    internal const int MaxHealth = 1000;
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

    // 경험치 이동 시작점과 획득자 및 재사용 후보 목록
    private const float PickupDuration = 0.18f;
    [Networked]
    private NetworkId Collector { get; set; }
    [Networked]
    private TickTimer PickupTimer { get; set; }
    [Networked]
    private Vector2 PickupOrigin { get; set; }
    private float experienceRadius;
    private readonly List<WaitRoomPlayerMovement> pickupCandidates = new(SharedSession.MaxPlayers);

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
            return;
        }

        // 원형 스프라이트의 월드 크기를 접촉 판정에 사용
        experienceRadius = this.experienceAppearance.bounds.extents.x;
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
        // 박스의 현재 상태 권한만 드랍 획득과 재생성을 확정
        if (!enabled || !Object.HasStateAuthority || !IsBroken)
        {
            return;
        }

        // 획득 직후의 짧은 이동 연출을 마친 뒤 이전 드랍 상태 초기화
        if (RespawnTimer.Expired(Runner) && !PickupTimer.IsRunning)
        {
            ResetBox();
            return;
        }

        if (Collector == default)
        {
            TryCollectExperience();
        }
        else if (PickupTimer.Expired(Runner))
        {
            PickupTimer = TickTimer.None;
        }
    }


    // 이전 드랍을 지우고 원래 자리에서 박스 체력 복구
    private void ResetBox()
    {
        // 이전 경험치를 숨기고 새 박스의 피해와 드랍 상태 초기화
        DamageTaken = 0;
        DropOffset = Vector2.zero;
        DropTimer = TickTimer.None;
        RespawnTimer = TickTimer.None;
        Collector = default;
        PickupOrigin = Vector2.zero;
    }


    // 접촉한 플레이어 중 한 명에게만 경험치 획득 확정
    private void TryCollectExperience()
    {
        // 현재 드랍 위치와 같은 Runner의 캐릭터만 접촉 판정에 사용
        Vector2 dropPosition = (Vector2)transform.position + GetDropOffset();
        this.pickupCandidates.Clear();
        Runner.GetAllBehaviours(this.pickupCandidates);
        float closestDistance = float.PositiveInfinity;
        NetworkObject winner = null;

        foreach (WaitRoomPlayerMovement candidate in this.pickupCandidates)
        {
            if (candidate == null || !candidate.TryGetPickupBounds(out Vector2 center, out Vector2 extents))
            {
                continue;
            }

            // 원에 가장 가까운 캐릭터 외곽 좌표로 접촉 판단
            Vector2 nearestPoint = center + new Vector2(
                Mathf.Clamp(dropPosition.x - center.x, -extents.x, extents.x),
                Mathf.Clamp(dropPosition.y - center.y, -extents.y, extents.y));
            float distance = (dropPosition - center).sqrMagnitude;

            if ((dropPosition - nearestPoint).sqrMagnitude <= this.experienceRadius * this.experienceRadius &&
                (distance < closestDistance ||
                 (distance == closestDistance && candidate.Object.Id.Raw < winner.Id.Raw)))
            {
                winner = candidate.Object;
                closestDistance = distance;
            }
        }

        // 같은 네트워크 틱에 여러 명이 닿으면 중심이 가까운 한 명에게 지급
        if (winner != null)
        {
            Collector = winner.Id;
            PickupOrigin = dropPosition;
            PickupTimer = TickTimer.CreateFromSeconds(Runner, PickupDuration);
            RPC_GrantExperience(Collector);
        }
    }


    // 중복 획득이 차단된 경험치 한 개를 획득자 상태 권한으로 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_GrantExperience(NetworkId collector)
    {
        // 경험치를 받은 캐릭터가 여전히 방에 있을 때만 누적 요청 전달
        if (Runner.TryFindObject(collector, out NetworkObject target) &&
            target.HasStateAuthority && target.TryGetComponent(out PlayerRoomState player))
        {
            player.AddExperience();
        }
    }


    // 네트워크 타이머 기준의 현재 경험치 드랍 위치 계산
    private Vector2 GetDropOffset()
    {
        // 위치 표시와 접촉 판정에 같은 이동 곡선 사용
        float remaining = DropTimer.RemainingTime(Runner) ?? 0f;
        float progress = Mathf.Clamp01(1f - remaining / this.dropDuration);
        return DropOffset * Mathf.SmoothStep(0f, 1f, progress);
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
        bool isClaimed = Collector != default;
        float pickupRemaining = PickupTimer.RemainingTime(Runner) ?? 0f;
        this.experienceAppearance.enabled = isBroken && !isClaimed;

        if (!isBroken)
        {
            return;
        }

        // 다른 클라이언트에서도 정지된 드랍을 즉시 숨기고 획득자 쪽으로 같은 원 이동
        if (isClaimed)
        {
            if (pickupRemaining > 0f && Runner.TryFindObject(Collector, out NetworkObject target))
            {
                float progress = 1f - Mathf.Clamp01(pickupRemaining / PickupDuration);
                Vector2 position = Vector2.Lerp(PickupOrigin, target.transform.position, progress * progress);
                this.experienceAppearance.transform.position = new Vector3(position.x, position.y, transform.position.z);
                this.experienceAppearance.enabled = true;
            }

            return;
        }

        // 아직 획득되지 않은 경험치는 드랍 목적지에 유지
        this.experienceAppearance.transform.position = transform.position + (Vector3)GetDropOffset();
    }
}
