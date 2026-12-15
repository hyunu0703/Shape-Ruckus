using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 박스 재생성과 사망 드랍 및 경험치 수명과 획득 관리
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

    // 사망 드랍 구분과 공통 경험치 수명
    [SerializeField] private bool isDeathDrop;
    private const float Lifetime = 20f;
    private const float BlinkDuration = 3f;
    private const float BlinkPeriod = 1f;
    [Networked]
    private TickTimer LifetimeTimer { get; set; }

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
    internal bool IsAvailable => isActiveAndEnabled && Object != null && Object.IsValid;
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

        if (!IsAvailable || IsBroken || this.isDeathDrop)
        {
            return false;
        }

        bounds = this.boxAppearance.bounds;
        return true;
    }


    // 봇이 이동으로 획득할 수 있는 현재 경험치 위치 조회
    internal bool TryGetExperiencePosition(out Vector2 position)
    {
        // 떨어지는 중이거나 이미 획득 및 만료된 드랍 제외
        position = default;

        if (!IsAvailable || !IsBroken || Collector != default || LifetimeTimer.Expired(Runner) || !DropTimer.Expired(Runner))
        {
            return false;
        }

        position = (Vector2)transform.position + GetDropOffset();
        return true;
    }


    // 박스 상태 권한에서 탄환 피해와 드랍 위치 확정
    internal void ApplyDamage(int damage)
    {
        // 여러 참가자가 같은 시점에 맞혀도 최초 파괴 한 번만 드랍 확정
        if (!IsAvailable || !Object.HasStateAuthority || IsBroken || this.isDeathDrop || damage <= 0)
        {
            return;
        }

        int appliedDamage = Mathf.Min(damage, MaxHealth - DamageTaken);
        DamageTaken += appliedDamage;

        if (IsBroken)
        {
            BeginDrop();
            RespawnTimer = TickTimer.CreateFromSeconds(Runner, this.respawnDelay);
        }

        // 체력 스냅샷 사이에 여러 번 맞아도 각 피해 숫자를 참가자 전원에게 전달
        RPC_ShowDamage(appliedDamage);
    }


    // 생성 직전 사망 드랍의 상태 초기화
    internal void InitializeDeathDrop()
    {
        // 부활과 독립된 경험치 객체의 파괴 상태와 수명 설정
        DamageTaken = MaxHealth;
        BeginDrop();
    }


    // 상태 권한에서 랜덤 목적지와 만료 시각 확정
    private void BeginDrop()
    {
        // 모든 참가자에게 동일한 360도 드랍 궤적과 수명 전달
        float angle = UnityEngine.Random.Range(0f, FullTurnDegrees) * Mathf.Deg2Rad;
        DropOffset = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * this.dropDistance;
        DropTimer = TickTimer.CreateFromSeconds(Runner, this.dropDuration);
        LifetimeTimer = TickTimer.CreateFromSeconds(Runner, Lifetime);
    }


    // 상태 권한이 확정한 실제 피해 수치를 로컬 HUD에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ShowDamage(int damage)
    {
        // 접속 중인 참가자의 표시만 갱신하고 체력은 복제 상태에서 조회
        DamageDisplayed?.Invoke(damage);
    }


    // 경험치 만료와 획득 처리 및 상자 재생성
    public override void FixedUpdateNetwork()
    {
        // 박스의 현재 상태 권한만 드랍 획득과 재생성을 확정
        if (!enabled || !Object.HasStateAuthority || !IsBroken)
        {
            return;
        }

        // 사망 드랍은 미획득 만료 또는 획득 이동 종료 시 네트워크에서 제거
        if (this.isDeathDrop && ((LifetimeTimer.Expired(Runner) && Collector == default) ||
            (Collector != default && PickupTimer.Expired(Runner))))
        {
            Runner.Despawn(Object);
            return;
        }

        // 상자 경험치를 획득하거나 20초가 지난 뒤에만 재생성 허용
        if (!this.isDeathDrop && RespawnTimer.Expired(Runner) && !PickupTimer.IsRunning &&
            (Collector != default || LifetimeTimer.Expired(Runner)))
        {
            ResetBox();
            return;
        }

        if (Collector == default && !LifetimeTimer.Expired(Runner))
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
        LifetimeTimer = TickTimer.None;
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
            // 서로 다른 대기실과 경기 맵의 경험치 교차 획득 차단
            bool isGameBox = gameObject.scene.path == "Assets/Scenes/GamePlay.unity";

            if (candidate == null || candidate.GetComponent<PlayerRoomState>().IsInGame != isGameBox || !candidate.TryGetPickupBounds(out Vector2 center, out Vector2 extents))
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
            target.HasStateAuthority && target.TryGetComponent(out PlayerRoomState player) &&
            player.IsInGame == (gameObject.scene.path == "Assets/Scenes/GamePlay.unity"))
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
        float remaining = LifetimeTimer.RemainingTime(Runner) ?? 0f;
        // 마지막 3초 동안 매초 반 초씩 숨기는 1초 주기 점멸
        bool isVisible = remaining > BlinkDuration ||
            Mathf.Repeat(BlinkDuration - remaining, BlinkPeriod) >= BlinkPeriod * 0.5f;
        this.experienceAppearance.enabled = isBroken && !isClaimed && remaining > 0f && isVisible;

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
