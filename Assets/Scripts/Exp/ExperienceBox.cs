using System;
using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 박스 재생성과 사망 드랍 및 경험치 수명과 획득 관리, 발사자 화면의 피해와 파괴 예측 및 원격 획득 요청 처리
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

    // 재생성 횟수별 최대 체력과 드랍 경험치 개수, 마지막 단계 이후 고정
    private static readonly (int Health, int ExperienceCount)[] RespawnStages =
    {
        (1000, 1), (2000, 1), (3000, 2), (4000, 3), (5000, 3), (6000, 4)
    };
    [SerializeField] private ExperienceBox extraExperiencePrefab;
    [Networked]
    private int RespawnStage { get; set; }
    internal int MaxHealth => RespawnStages[RespawnStage].Health;

    // 상태 권한이 확정한 피해량과 드랍 순번 및 재생성 시각
    private const float FullTurnDegrees = 360f;
    [Networked]
    private int DamageTaken { get; set; }
    [Networked]
    private int DropRevision { get; set; }
    [Networked]
    private TickTimer DropTimer { get; set; }
    [Networked]
    private TickTimer RespawnTimer { get; set; }
    private bool IsBroken => DamageTaken >= MaxHealth;

    // 발사자 화면에서 확정 전에 먼저 반영하는 피해와 파괴 예측
    private const double DamagePredictionTimeout = 1.0;
    private int predictedDamageTaken;
    private double damagePredictionExpiresAt;
    private int predictedDropRevision;
    private int DisplayDamageTaken => Time.unscaledTimeAsDouble < this.damagePredictionExpiresAt
        ? Mathf.Max(DamageTaken, this.predictedDamageTaken)
        : DamageTaken;

    // 이 화면이 드랍 연출을 시작한 시각과 순번
    private int shownDropRevision;
    private double dropStartedAt;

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

    // 대기실과 경기 맵의 경험치 교차 획득을 막는 스폰 시점의 소속 맵
    private const string GamePlayScenePath = "Assets/Scenes/GamePlay.unity";
    private bool isGameBox;

    // 원격 참가자 화면의 획득 요청 응답 대기와 상태 권한의 요청 허용 거리
    private const double ClaimTimeout = 1.0;
    private const float ClaimReachTolerance = 1.0f;
    private int claimedRevision;
    private double claimStartedAt;
    private Vector2 claimOrigin;
    private SharedSession session;
    private PlayerRoomState localPlayer;
    private WaitRoomPlayerMovement localMovement;

    // HUD가 읽는 표시 체력과 각 클라이언트의 피해 통지
    internal bool IsAvailable => isActiveAndEnabled && Object != null && Object.IsValid;

    // Single 모드의 권한 None을 실제 로컬 RPC 수신자로 변환
    internal PlayerRef RpcRecipient => Runner.IsSinglePlayer ? Runner.LocalPlayer : Object.StateAuthority;
    internal int CurrentHealth => IsAvailable ? MaxHealth - DisplayDamageTaken : 0;
    internal event Action<int, int, bool> DamageDisplayed;

    // HUD가 읽는 재생성까지 남은 초, 확정 전 예측 파괴는 전체 대기 시간으로 표시
    internal int RespawnSeconds => !IsAvailable || this.isDeathDrop || DisplayDamageTaken < MaxHealth
        ? 0
        : Mathf.CeilToInt(IsBroken
            ? Mathf.Min(RespawnTimer.RemainingTime(Runner) ?? 0f, this.respawnDelay)
            : this.respawnDelay);

    // 명중 위치와 탄환 방향을 흔들림 연출에 전달하는 통지
    internal event Action<Vector2, Vector2> Impact;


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

        // 추가 경험치는 독립 수명을 가진 드랍 전용 프리팹만 허용
        if (!this.isDeathDrop && (this.extraExperiencePrefab == null || !this.extraExperiencePrefab.isDeathDrop))
        {
            Debug.LogError("ExperienceBox의 추가 경험치 프리팹 참조 오류", this);
            enabled = false;
            return;
        }

        // 원형 스프라이트의 월드 크기를 접촉 판정에 사용
        experienceRadius = this.experienceAppearance.bounds.extents.x;
    }


    // 세션 참조와 소속 맵을 확인하고 이전 수명의 로컬 예측 초기화
    public override void Spawned()
    {
        // 틱마다 씬 경로를 다시 읽지 않도록 스폰 시점에 한 번만 확인
        this.session = SharedSession.Instance;
        this.isGameBox = gameObject.scene.path == GamePlayScenePath;

        // 재사용된 객체가 이전 예측과 연출 순번을 이어받지 않도록 초기화
        this.predictedDamageTaken = 0;
        this.damagePredictionExpiresAt = 0;
        this.predictedDropRevision = 0;
        this.shownDropRevision = 0;
        this.claimedRevision = 0;
        this.localPlayer = null;
        this.localMovement = null;
    }


    // 사격 판정에 파괴 전 박스의 월드 범위 제공
    internal bool TryGetHitBounds(out Bounds bounds)
    {
        // 스폰이 완료되고 이 화면 기준으로 체력이 남은 박스만 명중 후보에 포함
        bounds = default;

        if (!IsAvailable || this.isDeathDrop || DisplayDamageTaken >= MaxHealth)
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


    // 원격 발사자 화면에서 확정 전 피해 숫자와 명중 및 파괴 연출을 먼저 표시
    internal void PreviewDamage(int shotId, int damage, Vector2 hitOffset, Vector2 direction)
    {
        // 상태 권한 화면은 즉시 확정하므로 원격 발사자 화면만 예측
        if (!IsAvailable || Object.HasStateAuthority || this.isDeathDrop || damage <= 0)
        {
            return;
        }

        // 남은 예측에 이어서 누적하고 최대 체력을 넘는 피해는 표시에서 제외
        int baseTaken = DisplayDamageTaken;

        if (baseTaken >= MaxHealth)
        {
            return;
        }

        int appliedDamage = Mathf.Min(damage, MaxHealth - baseTaken);
        this.predictedDamageTaken = baseTaken + appliedDamage;
        this.damagePredictionExpiresAt = Time.unscaledTimeAsDouble + DamagePredictionTimeout;
        DamageDisplayed?.Invoke(shotId, appliedDamage, false);
        Impact?.Invoke(hitOffset, direction);

        // 예측 파괴 시 다음 드랍 순번의 연출을 확정 전에 시작
        if (this.predictedDamageTaken >= MaxHealth)
        {
            this.predictedDropRevision = DropRevision + 1;
            this.dropStartedAt = Time.unscaledTimeAsDouble;
        }
    }


    // 박스 상태 권한에서 탄환 피해와 드랍 확정
    internal void ApplyDamage(int damage, PlayerRef attacker, int shotId, Vector2 hitOffset, Vector2 direction)
    {
        // 상태 권한만 피해 확정
        if (!IsAvailable || !Object.HasStateAuthority)
        {
            return;
        }

        // 이미 파괴된 박스에 늦게 도착한 명중은 피해 없이 발사자의 예측 숫자만 0으로 보정
        if (IsBroken || this.isDeathDrop || damage <= 0)
        {
            if (attacker != PlayerRef.None && attacker != Runner.LocalPlayer)
            {
                RPC_RejectDamage(shotId, attacker);
            }

            return;
        }

        // 여러 참가자가 같은 시점에 맞혀도 최초 파괴 한 번만 드랍 확정
        int appliedDamage = Mathf.Min(damage, MaxHealth - DamageTaken);
        DamageTaken += appliedDamage;

        if (IsBroken)
        {
            BeginDrop();
            SpawnExtraExperience();
            RespawnTimer = TickTimer.CreateFromSeconds(Runner, this.respawnDelay);
        }

        // 체력 스냅샷 사이에 여러 번 맞아도 각 피해 숫자와 명중 연출을 참가자 전원에게 전달
        RPC_ShowDamage(appliedDamage, attacker, shotId, hitOffset, direction);
    }


    // 상자 자체의 경험치 한 개를 제외한 나머지 경험치 생성
    private void SpawnExtraExperience()
    {
        // 사망 드랍과 같은 독립 객체로 생성해 구슬마다 획득과 수명을 따로 확정
        for (int index = 1; index < RespawnStages[RespawnStage].ExperienceCount; index++)
        {
            Runner.Spawn(this.extraExperiencePrefab, position: transform.position,
                onBeforeSpawned: (runner, instance) => instance.GetComponent<ExperienceBox>().InitializeDeathDrop());
        }
    }


    // 생성 직전 독립 경험치 드랍의 상태 초기화
    internal void InitializeDeathDrop()
    {
        // 부활과 독립된 경험치 객체의 파괴 상태와 수명 설정
        DamageTaken = MaxHealth;
        BeginDrop();
    }


    // 상태 권한에서 드랍 순번과 만료 시각 확정
    private void BeginDrop()
    {
        // 드랍 방향은 순번으로 계산하므로 발사자 화면의 예측 연출과 같은 목적지 사용
        DropRevision++;
        DropTimer = TickTimer.CreateFromSeconds(Runner, this.dropDuration);
        LifetimeTimer = TickTimer.CreateFromSeconds(Runner, Lifetime);
    }


    // 상태 권한이 확정한 실제 피해 수치와 명중 정보를 로컬 HUD와 흔들림 연출에 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ShowDamage(int damage, PlayerRef attacker, int shotId, Vector2 hitOffset, Vector2 direction,
        RpcInfo info = default)
    {
        // 피해를 예측한 원격 발사자 화면은 연출 중복 없이 기존 숫자만 확정값으로 보정
        if (attacker != PlayerRef.None && attacker == Runner.LocalPlayer && !info.IsInvokeLocal)
        {
            DamageDisplayed?.Invoke(shotId, damage, true);
            return;
        }

        // 다른 참가자는 확정 피해만 새 숫자로 표시하고 체력은 복제 상태에서 조회
        if (damage > 0)
        {
            DamageDisplayed?.Invoke(0, damage, false);
            Impact?.Invoke(hitOffset, direction);
        }
    }


    // 이미 파괴된 박스를 맞힌 발사자에게만 예측 숫자 보정 요청
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_RejectDamage(int shotId, [RpcTarget] PlayerRef attacker)
    {
        // 기존 숫자를 실제 피해인 0으로 변경
        DamageDisplayed?.Invoke(shotId, 0, true);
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


    // 이전 드랍을 지우고 원래 자리에서 다음 단계의 박스 체력으로 복구
    private void ResetBox()
    {
        // 재생성마다 체력과 드랍 개수를 한 단계 강화하고 마지막 단계에서 고정
        RespawnStage = Mathf.Min(RespawnStage + 1, RespawnStages.Length - 1);

        // 이전 경험치를 숨기고 새 박스의 피해와 드랍 상태 초기화하며 다음 드랍 순번은 유지
        LifetimeTimer = TickTimer.None;
        DamageTaken = 0;
        DropTimer = TickTimer.None;
        RespawnTimer = TickTimer.None;
        Collector = default;
        PickupOrigin = Vector2.zero;
    }


    // 상태 권한 화면에서 위치가 최신인 캐릭터 중 한 명에게만 경험치 획득 확정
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
            // 원격 사람은 자기 화면에서 획득 요청을 보내므로 지연된 위치로 대신 판정하지 않음
            if (candidate == null || (!candidate.Object.HasStateAuthority && !candidate.Player.IsBot) ||
                !TryGetCollectorBounds(candidate, out Vector2 center, out Vector2 extents))
            {
                continue;
            }

            // 원에 가장 가까운 캐릭터 외곽 좌표로 접촉 판단
            Vector2 nearestPoint = GetNearestPoint(center, extents, dropPosition);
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
            GrantExperience(winner, dropPosition);
        }
    }


    // 같은 맵에 있는 살아 있는 캐릭터의 획득 범위 조회
    private bool TryGetCollectorBounds(WaitRoomPlayerMovement candidate, out Vector2 center, out Vector2 extents)
    {
        // 서로 다른 대기실과 경기 맵의 경험치 교차 획득 차단
        center = default;
        extents = default;
        return candidate.Player != null && candidate.Player.IsInGame == this.isGameBox &&
            candidate.TryGetPickupBounds(out center, out extents);
    }


    // 사각형 몸체에서 지정 좌표에 가장 가까운 외곽 좌표 계산
    private static Vector2 GetNearestPoint(Vector2 center, Vector2 extents, Vector2 point)
    {
        // 원과 사각형 접촉 판정에 사용할 좌표를 몸체 범위로 제한
        return center + new Vector2(
            Mathf.Clamp(point.x - center.x, -extents.x, extents.x),
            Mathf.Clamp(point.y - center.y, -extents.y, extents.y));
    }


    // 상태 권한에서 획득자를 확정하고 흡수 연출과 경험치 지급 요청
    private void GrantExperience(NetworkObject winner, Vector2 dropPosition)
    {
        // 첫 확정 이후의 요청과 접촉은 Collector 확인으로 차단
        Collector = winner.Id;
        PickupOrigin = dropPosition;
        PickupTimer = TickTimer.CreateFromSeconds(Runner, PickupDuration);
        RPC_GrantExperience(Collector, winner.GetComponent<WaitRoomPlayerHealth>().RpcRecipient);
    }


    // 원격 참가자가 자기 화면에서 닿은 경험치의 획득을 상태 권한에 요청
    [Rpc(RpcSources.Proxies, RpcTargets.StateAuthority, TickAligned = false)]
    private void RPC_RequestPickup(NetworkId claimant, int revision)
    {
        // 이미 먼저 획득되었거나 다른 드랍 순번에 대한 늦은 요청 무시
        if (!enabled || !IsBroken || Collector != default || revision != DropRevision || LifetimeTimer.Expired(Runner))
        {
            return;
        }

        // 요청자의 최신 수신 위치가 드랍 근처인지 확인해 지연 허용 범위를 넘은 원거리 요청 차단
        if (!Runner.TryFindObject(claimant, out NetworkObject target) ||
            !target.TryGetComponent(out WaitRoomPlayerMovement movement) ||
            !TryGetCollectorBounds(movement, out Vector2 center, out Vector2 extents))
        {
            return;
        }

        Vector2 dropPosition = (Vector2)transform.position + GetDropTarget(DropRevision);
        float reach = this.experienceRadius + ClaimReachTolerance;

        if ((dropPosition - GetNearestPoint(center, extents, dropPosition)).sqrMagnitude > reach * reach)
        {
            return;
        }

        // 먼저 도착한 요청에 지급하고 실패한 요청자는 응답 대기 만료 후 경험치 재표시
        GrantExperience(target, dropPosition);
    }


    // 중복 획득이 차단된 경험치 한 개를 획득자 상태 권한으로 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_GrantExperience(NetworkId collector, [RpcTarget] PlayerRef recipient)
    {
        // 경험치를 받은 캐릭터가 여전히 방에 있을 때만 누적 요청 전달
        if (Runner.TryFindObject(collector, out NetworkObject target) &&
            target.HasStateAuthority && target.TryGetComponent(out PlayerRoomState player) &&
            player.IsInGame == this.isGameBox)
        {
            player.AddExperience();
        }
    }


    // 상자 식별자와 드랍 순번으로 모든 화면에서 같은 드랍 목적지 계산
    private Vector2 GetDropTarget(int revision)
    {
        // 상태 권한 확정 전에도 발사자 화면이 같은 목적지를 예측하도록 난수 대신 정수 해시 사용
        uint hash = unchecked(Object.Id.Raw * 2654435761u ^ (uint)revision * 2246822519u);
        hash = unchecked((hash ^ (hash >> 15)) * 2246822519u);
        hash ^= hash >> 13;
        float angle = hash / (float)uint.MaxValue * FullTurnDegrees * Mathf.Deg2Rad;
        return new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * this.dropDistance;
    }


    // 상태 권한 판정용 네트워크 타이머 기준의 현재 드랍 위치 계산
    private Vector2 GetDropOffset()
    {
        // 상태 권한의 접촉 판정과 봇 이동에 같은 이동 곡선 사용
        float remaining = DropTimer.RemainingTime(Runner) ?? 0f;
        float progress = Mathf.Clamp01(1f - remaining / this.dropDuration);
        return GetDropTarget(DropRevision) * Mathf.SmoothStep(0f, 1f, progress);
    }


    // 이 화면에서 드랍을 처음 본 시각 기준의 표시 위치 계산
    private Vector2 GetVisualDropOffset(int revision, double now)
    {
        // 네트워크 지연만큼 연출 앞부분이 잘리지 않도록 로컬 시작 시각부터 재생
        float progress = Mathf.Clamp01((float)((now - this.dropStartedAt) / this.dropDuration));
        return GetDropTarget(revision) * Mathf.SmoothStep(0f, 1f, progress);
    }


    // 이 화면의 사람 캐릭터 이동 컴포넌트 조회
    private bool TryGetLocalMovement(out WaitRoomPlayerMovement movement)
    {
        // 세션에 등록된 로컬 플레이어가 바뀔 때만 컴포넌트를 다시 조회
        movement = null;

        if (this.session == null || !this.session.Players.TryGetValue(Runner.LocalPlayer, out PlayerRoomState player) ||
            player == null)
        {
            return false;
        }

        if (player != this.localPlayer)
        {
            this.localPlayer = player;
            player.TryGetComponent(out this.localMovement);
        }

        movement = this.localMovement;
        return movement != null && movement.Object != null && movement.Object.IsValid;
    }


    // 이 화면의 플레이어가 보이는 경험치에 닿으면 즉시 흡수 연출 후 상태 권한에 획득 요청
    private void TryRequestLocalPickup(Vector2 orbPosition, double now)
    {
        // 응답 대기 중인 같은 드랍의 중복 요청 차단
        if (this.claimedRevision == DropRevision && now < this.claimStartedAt + ClaimTimeout)
        {
            return;
        }

        if (!TryGetLocalMovement(out WaitRoomPlayerMovement movement) ||
            !TryGetCollectorBounds(movement, out Vector2 center, out Vector2 extents) ||
            (orbPosition - GetNearestPoint(center, extents, orbPosition)).sqrMagnitude > this.experienceRadius * this.experienceRadius)
        {
            return;
        }

        // 내 화면의 흡수 연출과 경험치 게이지를 먼저 반영하고 확정은 상태 권한에 위임
        this.claimedRevision = DropRevision;
        this.claimStartedAt = now;
        this.claimOrigin = orbPosition;
        this.localPlayer.PredictExperience();
        RPC_RequestPickup(movement.Object.Id, DropRevision);
    }


    // 파괴 전후 외형 전환과 경험치 위치 표시
    public override void Render()
    {
        // 확정 또는 예측 파괴 상태를 이 화면의 외형에 반영
        if (!enabled)
        {
            return;
        }

        double now = Time.unscaledTimeAsDouble;
        bool isBroken = IsBroken;
        bool isPredictedBroken = !isBroken && this.predictedDropRevision == DropRevision + 1 &&
            DisplayDamageTaken >= MaxHealth;
        this.boxAppearance.enabled = !isBroken && !isPredictedBroken;

        if (!isBroken && !isPredictedBroken)
        {
            this.experienceAppearance.enabled = false;
            return;
        }

        // 확정 드랍을 처음 본 화면은 받은 시각부터 연출하고 아직 유효한 예측으로 시작한 연출은 그대로 이어서 사용
        if (isBroken && this.shownDropRevision != DropRevision)
        {
            this.shownDropRevision = DropRevision;

            if (this.predictedDropRevision != DropRevision || now >= this.damagePredictionExpiresAt)
            {
                this.dropStartedAt = DropTimer.Expired(Runner) ? now - this.dropDuration : now;
            }
        }

        int revision = isBroken ? DropRevision : this.predictedDropRevision;
        Vector2 orbPosition = (Vector2)transform.position + GetVisualDropOffset(revision, now);

        // 확정 전 예측 드랍은 수명 타이머가 없으므로 전체 수명으로 보고 마지막 3초 동안 1초 주기 점멸
        float remaining = isBroken ? (LifetimeTimer.RemainingTime(Runner) ?? 0f) : Lifetime;
        bool isVisible = remaining > BlinkDuration ||
            Mathf.Repeat(BlinkDuration - remaining, BlinkPeriod) >= BlinkPeriod * 0.5f;

        // 내 획득 요청이 응답 대기 중이거나 승인되면 확정을 기다리지 않고 내 캐릭터 쪽으로 흡수
        bool isLocalClaim = isBroken && this.claimedRevision == DropRevision && this.localMovement != null &&
            (Collector == default ? now < this.claimStartedAt + ClaimTimeout : Collector == this.localMovement.Object.Id);

        if (isLocalClaim)
        {
            ShowPickup(this.claimOrigin, this.localMovement.transform.position, (float)(now - this.claimStartedAt));
            return;
        }

        // 다른 참가자의 획득은 상태 권한이 확정한 흡수 연출 사용
        if (isBroken && Collector != default)
        {
            float pickupRemaining = PickupTimer.RemainingTime(Runner) ?? 0f;
            this.experienceAppearance.enabled = false;

            if (pickupRemaining > 0f && Runner.TryFindObject(Collector, out NetworkObject target))
            {
                ShowPickup(PickupOrigin, target.transform.position, PickupDuration - pickupRemaining);
            }

            return;
        }

        // 아직 획득되지 않은 경험치는 드랍 위치에 표시하고 원격 화면에서는 내 캐릭터 접촉 확인
        this.experienceAppearance.enabled = remaining > 0f && isVisible;
        this.experienceAppearance.transform.position = new Vector3(orbPosition.x, orbPosition.y, transform.position.z);

        if (isBroken && !Object.HasStateAuthority && remaining > 0f)
        {
            TryRequestLocalPickup(orbPosition, now);
        }
    }


    // 경험치가 획득자 쪽으로 빨려 들어가는 흡수 연출 표시
    private void ShowPickup(Vector2 origin, Vector3 collectorPosition, float elapsed)
    {
        // 흡수 시간이 끝나면 숨기고 진행 중에는 가속 곡선으로 획득자에게 이동
        float progress = Mathf.Clamp01(elapsed / PickupDuration);
        Vector2 position = Vector2.Lerp(origin, collectorPosition, progress * progress);
        this.experienceAppearance.transform.position = new Vector3(position.x, position.y, transform.position.z);
        this.experienceAppearance.enabled = progress < 1f;
    }
}
