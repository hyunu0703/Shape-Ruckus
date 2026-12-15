using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// 대기실 캐릭터의 탄약 관리와 포인터 조준 및 피격 전달
/// </summary>
public sealed class WaitRoomPlayerShooting : NetworkBehaviour, IStateAuthorityChanged
{
    // 조준 및 발사에 필요한 캐릭터 상태와 총알 외형
    [SerializeField] private WaitRoomPlayerHealth health;
    [SerializeField] private Sprite bulletSprite;
    private Sprite triangleBulletSprite;
    private PlayerRoomState player;

    // 점사 간격과 탄약 회복 규칙
    public const int MaxAmmo = 3;
    public const int MaxSupportedAmmo = MaxAmmo + 1;
    private const int DefaultBulletsPerBurst = 5;
    private const double BurstInterval = 0.5;
    private const double BulletInterval = 0.1;
    private const double ReloadInterval = 2.0;
    private const double AmmoProgressTolerance = 0.000001;
    private double nextBurstTime;
    private double nextReloadTime;
    private double reloadDuration = ReloadInterval;
    private float burstDamageMultiplier = 1f;
    private int attackId;
    private GoldAugmentState.AttackModifiers burstGoldModifiers;
    private int burstBulletCount;
    private int burstBaseBulletCount;
    private int burstBaseDamage;
    private int burstFlatDamage;
    private bool burstIsTwin;
    private PlayerRoomState.StartingAugment burstAugment;
    private float burstRange;
    private float burstSpeed;

    [Networked] public int AmmoCount { get; private set; }

    // 봇의 마스터 승계에 사용하는 발사 순번과 충전 시각
    [Networked] private int BotAttackId { get; set; }
    [Networked] private int BotShotId { get; set; }
    [Networked] private double BotNextReloadTime { get; set; }
    private QuickMatchBotBrain botBrain;
    private NetworkBehaviourId botBurstTarget;
    private double CombatClock => this.botBrain != null ? Runner.SimulationTime : Time.timeAsDouble;
    internal int AmmoCapacity => this.player != null && this.player.HasDiamondAugment(DiamondAugmentCatalog.Id.SingleRound)
        ? 1 : this.player != null && this.player.HasGoldAugment(GoldAugmentCatalog.Id.ReserveMagazine) ? MaxSupportedAmmo : MaxAmmo;
    // 현재 충전 중인 한 칸의 완료 비율
    public float ReloadProgress => AmmoCount < AmmoCapacity
        ? Mathf.Clamp01((float)(1.0 - (this.nextReloadTime - CombatClock) / this.reloadDuration))
        : 0f;

    // 승인된 명중 결과를 전달할 발사자의 체력 소유자
    internal WaitRoomPlayerHealth CombatHealth => this.health;

    public bool HasLocalControl => Object != null && Object.IsValid && Object.HasStateAuthority && this.player.IsLocalHuman;

    // 총알 이동 및 피해 규칙
    private const float DefaultBulletSpeed = 14f;
    private const float DefaultBulletRange = 7f;
    private const float DefaultBulletSize = 0.20f;
    private const int DefaultBulletDamage = 100;
    private const float BulletLengthToWidth = 1.5f;
    private const float TriangleAttackDisplayDuration = 0.15f;

    // 선택한 직업의 사거리를 조준과 발사에 공통 적용
    internal float AttackRange
    {
        get
        {
            float range = this.player.SelectedStartingAugment.Range;
            float bonus = this.player.HasGoldAugment(GoldAugmentCatalog.Id.LongRange) ? GoldAugmentCatalog.RangeBonus : 0f;
            return (range > 0f ? range : DefaultBulletRange) + bonus;
        }
    }

    // 클릭 시 고정한 조준 방향과 예약된 점사
    private Vector2 burstDirection;
    private int remainingBurstBullets;
    private double nextBulletTime;

    // 공격 가능 시점 직전 입력 한 번의 짧은 보관
    private const double AttackInputBufferDuration = 0.15;
    private Vector2 bufferedShotDirection;
    private double bufferedShotExpiresAt;

    // 총알 상태와 반복 판정용 버퍼
    private readonly List<Bullet> bullets = new();
    private readonly List<WaitRoomPlayerHealth> targets = new(SharedSession.MaxPlayers);
    private readonly List<ExperienceBox> experienceBoxes = new();
    private int shotId;

    // 점사마다 반복 생성과 파괴를 피하기 위해 반납한 총알 표시 객체 재사용
    private readonly Stack<Transform> bulletVisualPool = new();

    // 로컬 조준과 화면 UI 판정용 참조
    private Camera aimCamera;
    private EventSystem eventSystem;
    private PointerEventData pointer;
    private readonly List<RaycastResult> uiHits = new();
    private WaitRoomTouchControls touchControls;
    private Vector2 requestedTouchShot;

    // 로컬 탄환 경로 미리보기
    private static readonly Color AimColor = new Color(0.82f, 0.84f, 0.87f, 0.48f);
    private const int AimSortingOrder = -1;
    private readonly List<SpriteRenderer> aimPreviews = new();
    private Sprite aimSprite;

    internal bool CanAim => enabled && HasLocalControl && this.health.IsInWaitRoom &&
        !this.health.IsDead && !this.health.IsStunned && !this.player.BlocksCombatInput &&
        SharedSession.Instance is { IsBusy: false, IsSceneLoading: false };

    /// <summary>
    /// 한 발의 이동 상태와 각 클라이언트의 표시 객체
    /// </summary>
    private struct Bullet
    {
        // 발사자 내 식별자와 발사 시 피해, 크기 및 직선 궤적
        public int Id;
        public int AttackId;
        public int Damage;
        public NetworkBehaviourId FocusTarget;
        public float FocusBonus;
        public Vector2 Position;
        public Vector2 Direction;
        public float Speed;
        public float Size;
        public bool UsesTriangle;
        public float RemainingDistance;
        public int FireTick;
        public double FireTime;
        public Vector2 Origin;
        public float Range;
        public Transform Visual;
    }


    // 발사에 필요한 프리팹 참조 검증
    private void Awake()
    {
        // 프리팹의 봇 조준 입력 참조 확보
        TryGetComponent(out this.botBrain);

        // 공격력 계산과 발사에 필요한 참조 누락 시 발사 입력과 원격 총알 생성 중단
        if (!TryGetComponent(out this.player) || this.health == null || this.bulletSprite == null)
        {
            Debug.LogError("WaitRoomPlayerShooting의 플레이어 상태, 체력 또는 스프라이트 참조 누락", this);
            enabled = false;
        }
    }


    // 모바일과 에디터 QA의 로컬 조작 UI 연결
    public override void Spawned()
    {
        // 소유자가 새 캐릭터의 초기 탄약 확정
        if (Object.HasStateAuthority)
        {
            AmmoCount = MaxAmmo;
        }

        // 로컬 캐릭터에 연결된 이동 입력 참조 사용
        if (enabled && HasLocalControl && WaitRoomTouchControls.UsesTouchControls)
        {
            if (this.touchControls == null)
            {
                this.touchControls = gameObject.AddComponent<WaitRoomTouchControls>();
                this.touchControls.Initialize(this, GetComponent<WaitRoomPlayerMovement>());
            }
            else
            {
                this.touchControls.enabled = true;
            }
        }
    }


    // 마스터 승계 시 이어갈 탄약 상태와 새로 판단할 공격 준비
    public void StateAuthorityChanged()
    {
        // 봇 권한 전환에서 이전 소유자가 발사한 탄환의 중복 판정 방지
        if (this.botBrain == null)
        {
            return;
        }

        ClearBullets();
        this.remainingBurstBullets = 0;
        this.botBrain.ClearDecision();

        if (Object.HasStateAuthority)
        {
            // 이미 사용한 명중 순번과 재장전 시각 복원
            this.attackId = BotAttackId;
            this.shotId = BotShotId;
            this.nextReloadTime = BotNextReloadTime;
            this.nextBurstTime = CombatClock + BurstInterval;
            this.nextBulletTime = 0;
        }
    }


    // 경기 경계에서 탄환과 탄약 및 공격 예약 초기화
    internal void ResetForMatch()
    {
        // 이전 직업의 공격과 재장전 대기 폐기
        ClearBullets();
        ClearAimInput();

        // 새 전투 공간의 활성 카메라로 조준 참조 갱신
        this.aimCamera = null;
        this.remainingBurstBullets = 0;
        this.nextBurstTime = 0;
        this.nextBulletTime = 0;
        SetReloadTime(CombatClock + ReloadInterval);
        AmmoCount = MaxAmmo;
    }


    // 총알 이동과 로컬 공격 입력 및 범위 표시
    private void LateUpdate()
    {
        // 대기실을 떠날 때 남은 총알 제거와 예약된 점사 취소
        if (!this.health.IsInWaitRoom)
        {
            ClearBullets();
            this.remainingBurstBullets = 0;
            ClearAimInput();
            return;
        }

        // 각 캐릭터의 상태 권한만 해당 캐릭터의 발사와 명중 처리
        bool isShooter = this.botBrain != null ? Object.HasStateAuthority : HasLocalControl;
        AdvanceBullets(isShooter);

        if (isShooter)
        {
            double now = CombatClock;
            ReloadAmmo(now);

            if (this.health.IsDead || this.health.IsStunned)
            {
                // 사망 전에 예약된 점사만 취소
                this.remainingBurstBullets = 0;
                ClearAimInput();
                return;
            }

            // 포인터와 봇 조준의 입력 경계를 분리하고 공통 점사 실행
            if (this.botBrain != null)
            {
                UpdateBotFire(now);
            }
            else
            {
                AdvanceBurst(now);
                UpdateLocalAim(now);
                ConsumeBufferedShot(now);
            }
        }
        else
        {
            this.remainingBurstBullets = 0;
            ClearAimInput();
        }
    }


    // 기존 점사의 유효성 확인 후 새 공격 요청 처리
    private void UpdateBotFire(double now)
    {
        // 이미 탄약을 지불한 예약탄은 현재 행동과 남은 탄약에 관계없이 처리
        if (this.remainingBurstBullets > 0)
        {
            if (Runner.TryFindBehaviour(this.botBurstTarget, out NetworkBehaviour burstTarget) &&
                this.botBrain.CanContinueBurst(burstTarget, this.burstDirection, this.burstRange))
            {
                AdvanceBurst(now);
            }
            else
            {
                this.remainingBurstBullets = 0;
            }
        }

        // 새 점사만 현재 목표와 입력 잠금 및 탄약 조건 적용
        if (this.remainingBurstBullets == 0 && AmmoCount > 0 && !this.player.BlocksCombatInput &&
            this.botBrain.TryGetAimDirection(out Vector2 direction, out NetworkBehaviour target))
        {
            this.botBurstTarget = target.Id;
            TryStartBurst(now, direction);
        }
    }


    // 사용한 탄약의 순차 회복
    private void ReloadAmmo(double now)
    {
        // 충전 도중 증강을 선택해도 기존 진행 비율을 보존하며 남은 시간 변환
        double duration = ReloadInterval / (this.player.SilverAugments.GetReloadSpeedMultiplier() +
            this.player.GoldAugments.GetReloadBonus(Runner.SimulationTime) + this.player.DiamondAugments.GetReloadBonus()) / this.health.SilverReloadMultiplier;

        if (duration != this.reloadDuration)
        {
            double remainingFraction = System.Math.Clamp((this.nextReloadTime - now) / this.reloadDuration, 0.0, 1.0);
            SetReloadTime(now + duration * remainingFraction);
            this.reloadDuration = duration;
        }

        // 프레임 사이에 지난 충전 시간까지 반영하고 최대 탄약 유지
        while (AmmoCount < AmmoCapacity && now >= this.nextReloadTime)
        {
            AmmoCount++;
            SetReloadTime(this.nextReloadTime + this.reloadDuration);
        }
    }


    // 탄약 회복 시각 저장과 봇의 권한 승계용 복제
    private void SetReloadTime(double time)
    {
        // 봇은 공유 시뮬레이션 시간으로 다음 충전 시각 유지
        this.nextReloadTime = time;

        if (this.botBrain != null)
        {
            BotNextReloadTime = time;
        }
    }


    // 예비 탄창 선택 시 기존 충전 상태를 유지하며 새 한 칸 지급
    internal void AddCapacityAmmo()
    {
        // 게임 규칙의 상태 권한에서만 탄약 변경
        if (Object != null && Object.IsValid && Object.HasStateAuthority)
        {
            AmmoCount = Mathf.Min(AmmoCapacity, AmmoCount + 1);
        }
    }


    // 단발 집중 선택 시 현재 탄약을 새 최대치로 제한
    internal void ClampAmmoCapacity()
    {
        // 추가 탄약 생성 없이 기존 보유량만 상한에 맞게 조정
        if (Object != null && Object.IsValid && Object.HasStateAuthority)
        {
            AmmoCount = Mathf.Min(AmmoCount, AmmoCapacity);
        }
    }


    // 정수와 소수 칸의 장전 보상을 기존 충전 시간에 반영
    internal void RestoreAmmo(float amount)
    {
        // 완충 상태에서는 추가 보상을 저장하지 않도록 차단
        if (amount <= 0f || Object == null || !Object.IsValid || !Object.HasStateAuthority || this.health.IsDead)
        {
            return;
        }

        double now = CombatClock;
        ReloadAmmo(now);

        if (AmmoCount >= AmmoCapacity)
        {
            return;
        }

        // 정수 보상은 즉시 확정하고 소수 진행률만 다음 충전 시각으로 변환
        double progress = System.Math.Clamp(1.0 - (this.nextReloadTime - now) / this.reloadDuration, 0.0, 1.0);
        double total = progress + System.Math.Min(amount, AmmoCapacity);
        int gained = (int)System.Math.Floor(total + AmmoProgressTolerance);
        AmmoCount = Mathf.Min(AmmoCapacity, AmmoCount + gained);
        double remainingProgress = System.Math.Clamp(total - gained, 0.0, 1.0);
        SetReloadTime(now + this.reloadDuration * (1.0 - remainingProgress));
    }


    // 승인된 세 번째 명중의 대상에게 둔화 요청
    internal void RequestPursuitSlow(NetworkBehaviourId target, int damageWindow)
    {
        // 발신자의 상태 권한에서만 둔화 RPC 생성
        if (Object.HasStateAuthority && Runner.TryFindBehaviour(target, out WaitRoomPlayerHealth receiver))
        {
            RPC_PursuitSlow(target, damageWindow, receiver.RpcRecipient);
        }
    }


    // 둔화 명중 결과를 대상 상태 권한으로 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_PursuitSlow(NetworkBehaviourId targetId, int damageWindow, [RpcTarget] PlayerRef recipient)
    {
        // 실제 증강 보유와 이전 생명 구간의 늦은 상태 효과 차단
        if (this.health.IsInWaitRoom && this.player.HasGoldAugment(GoldAugmentCatalog.Id.RelentlessPursuit) &&
            Runner.TryFindBehaviour(targetId, out WaitRoomPlayerHealth target) && target != this.health)
        {
            target.ApplyPursuitSlow(damageWindow);
        }
    }


    // 터치 제스처의 확정 방향을 다음 발사 처리에 전달
    internal void RequestTouchShot(Vector2 direction)
    {
        // 이전 입력의 반복 발사를 막기 위한 한 프레임 요청 보관
        this.requestedTouchShot = direction;
    }


    // 모바일 공격 탭에서 사거리 안의 가장 가까운 피격 대상 방향 조회
    internal Vector2 FindTouchAutoAimDirection()
    {
        // 현재 세션의 플레이어, 허수아비, 경험치 상자를 기존 피격 후보 목록에 수집
        this.targets.Clear();
        this.experienceBoxes.Clear();
        Runner.GetAllBehaviours(this.targets);
        Runner.GetAllBehaviours(this.experienceBoxes);
        Vector2 origin = transform.position;
        Vector2 closestOffset = Vector2.zero;
        float range = AttackRange;
        float closestDistanceSquared = range * range;

        foreach (WaitRoomPlayerHealth candidate in this.targets)
        {
            // 자신과 현재 피격할 수 없는 캐릭터 제외
            if (candidate == null || candidate == this.health || !candidate.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            ConsiderTouchAimTarget(origin, bounds, ref closestDistanceSquared, ref closestOffset);
        }

        foreach (ExperienceBox candidate in this.experienceBoxes)
        {
            // 파괴 상태를 포함해 현재 피격할 수 없는 상자 제외
            if (candidate == null || !candidate.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            ConsiderTouchAimTarget(origin, bounds, ref closestDistanceSquared, ref closestOffset);
        }

        // 유효한 조준 방향이 없으면 발사 입력 생략
        return closestOffset.normalized;
    }


    // 모든 후보의 피격 범위 중심을 같은 기준으로 비교
    private static void ConsiderTouchAimTarget(Vector2 origin, Bounds bounds, ref float closestDistanceSquared,
        ref Vector2 closestOffset)
    {
        // 월드 XY 평면에서 사거리와 기존 최단 거리 비교
        Vector2 offset = (Vector2)bounds.center - origin;
        float distanceSquared = offset.sqrMagnitude;

        if (distanceSquared <= closestDistanceSquared && distanceSquared > 0f)
        {
            closestDistanceSquared = distanceSquared;
            closestOffset = offset;
        }
    }


    // 입력 잠금이나 상태 권한 변경 시 조준 표시 및 발사 요청 정리
    private void ClearAimInput()
    {
        // 다음 조작 프레임으로 넘어가는 입력 제거
        this.requestedTouchShot = Vector2.zero;
        this.bufferedShotDirection = Vector2.zero;
        this.bufferedShotExpiresAt = 0;
        ShowAimPreview(Vector2.zero);
    }


    // 터치 방향 또는 마우스 방향으로 공격 범위 표시와 발사 처리
    private void UpdateLocalAim(double now)
    {
        // 입력이 잠긴 동안 이전 조준 및 발사 요청 폐기
        if (!CanAim)
        {
            ClearAimInput();
            return;
        }

        // 모바일에서 터치가 생성한 브라우저 마우스 이벤트의 중복 발사 차단
        if (this.touchControls != null)
        {
            Vector2 shot = this.requestedTouchShot;
            this.requestedTouchShot = Vector2.zero;
            ShowAimPreview(this.touchControls.AimPreviewDirection);
            BufferShot(now, shot);
            return;
        }

        // PC에서 우클릭을 누르는 동안 유효한 포인터 방향 표시
        Mouse mouse = Mouse.current;
        Vector2 direction = mouse != null ? ReadPointerDirection(mouse.position.ReadValue()) : Vector2.zero;
        ShowAimPreview(mouse != null && mouse.rightButton.isPressed ? direction : Vector2.zero);

        if (mouse != null && mouse.leftButton.wasPressedThisFrame)
        {
            BufferShot(now, direction);
        }
    }


    // 유효한 공격 입력 한 번만 짧게 보관
    private void BufferShot(double now, Vector2 direction)
    {
        // 빈 방향과 탄약이 없는 입력은 지연 발사 대상으로 제외
        if (direction == Vector2.zero || AmmoCount == 0)
        {
            return;
        }

        this.bufferedShotDirection = direction;
        this.bufferedShotExpiresAt = now + AttackInputBufferDuration;
    }


    // 공격 제한이 풀린 첫 프레임에 보관한 입력 한 번 소비
    private void ConsumeBufferedShot(double now)
    {
        // 사망과 메뉴 전환 및 만료된 입력의 뒤늦은 발사 차단
        if (!CanAim || now > this.bufferedShotExpiresAt)
        {
            this.bufferedShotDirection = Vector2.zero;
            return;
        }

        if (this.bufferedShotDirection == Vector2.zero || this.remainingBurstBullets > 0 ||
            now < this.nextBurstTime || now < this.nextBulletTime)
        {
            return;
        }

        Vector2 direction = this.bufferedShotDirection;
        this.bufferedShotDirection = Vector2.zero;
        TryStartBurst(now, direction);
    }


    // PC 포인터를 캐릭터와 같은 XY 평면상의 방향으로 변환
    private Vector2 ReadPointerDirection(Vector2 screenPosition)
    {
        // 화면 밖과 방 설정 UI 위에서는 공격과 표시 제외
        if (!new Rect(0f, 0f, Screen.width, Screen.height).Contains(screenPosition) || IsOverUi(screenPosition))
        {
            return Vector2.zero;
        }

        // 비활성 카메라 및 이전 전투 공간의 캐시를 현재 활성 카메라로 교체
        Scene activeScene = SceneManager.GetActiveScene();

        if (this.aimCamera == null || !this.aimCamera.isActiveAndEnabled ||
            this.aimCamera.gameObject.scene != activeScene)
        {
            this.aimCamera = Camera.main;
        }

        if (this.aimCamera == null || !this.aimCamera.isActiveAndEnabled || this.aimCamera.gameObject.scene != activeScene)
        {
            this.aimCamera = null;
            return Vector2.zero;
        }

        // 카메라 추적과 같은 XY 평면 위의 캐릭터 좌표에서 조준
        Vector3 origin = transform.position;
        var plane = new Plane(Vector3.forward, origin);
        Ray aim = this.aimCamera.ScreenPointToRay(screenPosition);

        return plane.Raycast(aim, out float distance)
            ? ((Vector2)(aim.GetPoint(distance) - origin)).normalized
            : Vector2.zero;
    }


    // 기존 탄약과 점사 조건으로 한 번의 공격 시작
    private void TryStartBurst(double now, Vector2 direction)
    {
        // 빈 입력과 탄약 부족 및 진행 중인 점사는 발사 없이 종료
        if (direction == Vector2.zero || AmmoCount == 0 || this.health.IsStunned || this.remainingBurstBullets > 0 ||
            now < this.nextBurstTime || now < this.nextBulletTime)
        {
            return;
        }

        // 발사 시점에 모든 등급의 공격 단위 강화와 소비 여부 고정
        this.attackId++;

        if (this.botBrain != null)
        {
            BotAttackId = this.attackId;
        }

        var augment = this.player.SelectedStartingAugment;
        var diamond = this.player.DiamondAugments.BeginNormalAttack(this.attackId, AmmoCount, AmmoCapacity,
            augment.UsesTriangleBullet, Runner.SimulationTime);
        this.burstGoldModifiers = this.player.GoldAugments.BeginNormalAttack(Runner.SimulationTime);
        this.burstDamageMultiplier = this.player.SilverAugments.BeginNormalAttack(AmmoCount, AmmoCapacity, !diamond.IsFree) +
            this.burstGoldModifiers.DamageBonus + diamond.DamageBonus;
        this.burstFlatDamage = this.burstGoldModifiers.FlatDamage + diamond.FlatDamage;
        int baseDamage = augment.Damage > 0 ? augment.Damage : DefaultBulletDamage;
        this.burstBaseDamage = this.player.GetAttackDamage(baseDamage);

        // 과충전 공격은 완충 상태를 유지하며 실제 소비하는 경우에만 장전 시작
        if (AmmoCount == AmmoCapacity && !diamond.IsFree)
        {
            SetReloadTime(now + this.reloadDuration);
        }

        // 점사 전체에 탄약 한 칸을 사용하고 첫 발 즉시 발사
        if (!diamond.IsFree)
        {
            AmmoCount--;
        }

        this.nextBurstTime = now + BurstInterval;
        this.burstDirection = direction;

        // 한 번의 공격에서 발사 시점의 직업 및 투사체 능력치 보존
        this.burstAugment = augment;
        this.burstRange = AttackRange;
        this.burstSpeed = (augment.BulletSpeed > 0f ? augment.BulletSpeed : DefaultBulletSpeed) *
            this.player.SilverAugments.GetProjectileSpeedMultiplier();
        this.burstBaseBulletCount = augment.BulletCount > 0 ? augment.BulletCount : DefaultBulletsPerBurst;
        this.burstIsTwin = this.player.HasDiamondAugment(DiamondAugmentCatalog.Id.TwinProjectiles) && !augment.UsesTriangleBullet;
        this.remainingBurstBullets = this.burstBaseBulletCount * (this.burstIsTwin ? 2 : 1);
        this.burstBulletCount = this.remainingBurstBullets;
        this.nextBulletTime = now;
        AdvanceBurst(now);
    }


    // 실제 탄환 사거리와 직경으로 로컬 공격 영역 표시
    private void ShowAimPreview(Vector2 direction)
    {
        // 기존 표시를 숨겨 조준 종료와 표시 방향 수 감소에 대응
        foreach (SpriteRenderer preview in this.aimPreviews)
        {
            preview.enabled = false;
        }

        if (direction == Vector2.zero)
        {
            return;
        }

        // 산탄은 실제 탄 수만큼 표시하고 점사는 공통 경로 하나만 표시
        var augment = this.player.SelectedStartingAugment;
        int directionCount = augment.BulletSpreadAngle > 0f ? augment.BulletCount : 1;
        float range = AttackRange;
        float size = ResolveBulletSize(augment);

        while (this.aimPreviews.Count < directionCount)
        {
            this.aimPreviews.Add(CreateAimPreview());
        }

        // 직업별 탄환 모양을 시작점부터 최대 사거리까지 늘려 표시
        for (int index = 0; index < directionCount; index++)
        {
            Vector2 shotDirection = GetShotDirection(direction, directionCount, index, augment.BulletSpreadAngle);
            SpriteRenderer preview = this.aimPreviews[index];
            if (augment.UsesTriangleBullet)
            {
                SetTriangleDisplay(preview, transform.position, shotDirection, range, size);
            }
            else
            {
                preview.sprite = this.aimSprite;
                float angle = Mathf.Atan2(shotDirection.y, shotDirection.x) * Mathf.Rad2Deg;
                preview.transform.SetPositionAndRotation(transform.position + (Vector3)(shotDirection * (range * 0.5f)),
                    Quaternion.Euler(0f, 0f, angle));
                preview.transform.localScale = new Vector3(range, size, 1f);
            }

            preview.enabled = true;
        }
    }


    // 각 사거리 방향에 사용할 표시 객체 생성
    private SpriteRenderer CreateAimPreview()
    {
        // 모든 방향에 같은 런타임 스프라이트 공유
        if (this.aimSprite == null)
        {
            Texture2D texture = Texture2D.whiteTexture;
            this.aimSprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f), texture.width);
        }

        // 플레이어와 함께 정리할 자식 표시 생성
        var visual = new GameObject("Attack Range");
        visual.transform.SetParent(transform, false);
        var preview = visual.AddComponent<SpriteRenderer>();
        preview.sprite = this.aimSprite;
        preview.color = AimColor;
        preview.sortingOrder = AimSortingOrder;
        return preview;
    }


    // 발사와 사거리 표시에서 같은 탄환 방향 계산
    private static Vector2 GetShotDirection(Vector2 direction, int bulletCount, int index, float spreadAngle)
    {
        // 조준 방향을 가운데로 두고 나머지 탄을 양쪽에 배치
        float angle = (index - (bulletCount - 1) * 0.5f) * spreadAngle;
        return Quaternion.Euler(0f, 0f, angle) * direction;
    }


    // 조준 표시와 발사에 적용할 직업별 탄환 크기 조회
    private static float ResolveBulletSize(PlayerRoomState.StartingAugment augment)
    {
        // 직업 미선택 상태의 기본 크기 적용
        return augment.BulletSize > 0f ? augment.BulletSize : DefaultBulletSize;
    }


    // 예약 시각에 점사 또는 산탄 발사
    private void AdvanceBurst(double now)
    {
        // 늦은 프레임에서 점사에 남은 예약탄만 따라잡아 발사
        while (this.remainingBurstBullets > 0 && now >= this.nextBulletTime)
        {
            // 산탄은 같은 예약 시각에 모두 발사하고 점사는 탄 간격 적용
            var augment = this.burstAugment;
            int index = this.burstBulletCount - this.remainingBurstBullets;
            bool additional = this.burstIsTwin && index % 2 == 1;
            this.remainingBurstBullets--;

            if ((augment.BulletSpreadAngle == 0f && (!this.burstIsTwin || additional)) || this.remainingBurstBullets == 0)
            {
                this.nextBulletTime += BulletInterval;
            }

            // 직업의 타격당 피해, 사거리, 속도 및 탄환 크기를 발사 이벤트에 고정
            float projectileScale = additional ? DiamondAugmentCatalog.AdditionalProjectileScale : 1f;
            int damage = Mathf.RoundToInt(this.burstBaseDamage * this.burstDamageMultiplier * projectileScale);
            float speed = this.burstSpeed;
            // 고정 추가 피해는 공격 전체 수치를 각 투사체에 정수 분배
            int extraDamage = this.burstFlatDamage / this.burstBulletCount;

            if (index < this.burstFlatDamage % this.burstBulletCount)
            {
                extraDamage++;
            }

            if (this.burstIsTwin)
            {
                // 추가 투사체의 60% 비중을 유지하면서 공격 전체 고정 추가 피해량 보존
                float pairWeight = 1f + DiamondAugmentCatalog.AdditionalProjectileScale;
                float before = index / 2 * pairWeight + (additional ? 1f : 0f);
                float totalWeight = this.burstBaseBulletCount * pairWeight;
                extraDamage = Mathf.RoundToInt(this.burstFlatDamage * (before + projectileScale) / totalWeight) -
                    Mathf.RoundToInt(this.burstFlatDamage * before / totalWeight);
            }

            damage += extraDamage;
            int directionIndex = this.burstIsTwin ? index / 2 : index;
            Vector2 direction = GetShotDirection(this.burstDirection, this.burstBaseBulletCount, directionIndex, augment.BulletSpreadAngle);
            int id = ++this.shotId;

            if (this.botBrain != null)
            {
                BotShotId = id;
            }

            Vector3 origin = transform.position;
            float range = this.burstRange;
            float size = ResolveBulletSize(augment);

            if (augment.UsesTriangleBullet)
            {
                // 표시를 요청한 프레임에 한 번만 삼각형 범위 판정
                RPC_ShowTriangleAttack(origin, direction, range, size);
                this.targets.Clear();
                this.experienceBoxes.Clear();
                Runner.GetAllBehaviours(this.targets);
                Runner.GetAllBehaviours(this.experienceBoxes);
                TryApplyHit(new Bullet
                {
                    Id = id,
                    AttackId = this.attackId,
                    Damage = damage,
                    FocusTarget = this.burstGoldModifiers.FocusTarget,
                    FocusBonus = this.burstGoldModifiers.FocusBonus,
                    Position = origin,
                    Direction = direction,
                    Size = size,
                    UsesTriangle = true,
                    RemainingDistance = range
                }, range);
            }
            else
            {
                RPC_Fire(id, this.attackId, Runner.Tick.Raw, damage, range, speed, size, origin, direction,
                    this.burstGoldModifiers.FocusTarget, this.burstGoldModifiers.FocusBonus);
            }
        }
    }


    // 클릭 프레임의 UI 가림 여부 확인
    internal bool IsOverUi(Vector2 screenPosition)
    {
        // UI가 없는 씬에서는 월드 입력 허용
        EventSystem current = EventSystem.current;

        if (current == null)
        {
            return false;
        }

        // 현재 이벤트 시스템 기준으로 클릭 지점 직접 검사
        if (this.eventSystem != current)
        {
            this.eventSystem = current;
            this.pointer = new PointerEventData(current);
        }

        this.pointer.position = screenPosition;
        current.RaycastAll(this.pointer, this.uiHits);
        return this.uiHits.Count != 0;
    }


    // 발사자가 계산한 크기와 궤적으로 각 화면에 탄환 생성
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_Fire(int id, int attackId, int fireTick, int damage, float range, float speed, float size, Vector3 origin,
        Vector2 direction, NetworkBehaviourId focusTarget, float focusBonus)
    {
        // 씬 이동 후 도착한 발사 이벤트 제외
        if (!enabled || !this.health.IsInWaitRoom)
        {
            return;
        }

        // 발사자 아래의 반납된 표시를 재사용하고 캡슐의 긴 축을 발사 방향으로 회전
        Transform visual = RentBulletVisual();
        float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg - 90f;
        visual.SetPositionAndRotation(origin, Quaternion.Euler(0f, 0f, angle));
        Vector3 spriteSize = this.bulletSprite.bounds.size;
        visual.localScale = new Vector3(size / spriteSize.x, size * BulletLengthToWidth / spriteSize.y, 1f);

        // 발사 이벤트의 크기를 이동 중 명중 판정에 재사용하고 발사자 화면의 경과 시간 기준 기록
        this.bullets.Add(new Bullet
        {
            Id = id,
            AttackId = attackId,
            Damage = damage,
            FocusTarget = focusTarget,
            FocusBonus = focusBonus,
            Position = origin,
            Direction = direction,
            Speed = speed,
            Size = size,
            RemainingDistance = range,
            FireTick = fireTick,
            FireTime = Time.timeAsDouble,
            Origin = origin,
            Range = range,
            Visual = visual
        });
    }


    // 반납된 총알 표시를 꺼내거나 처음 한 번만 생성
    private Transform RentBulletVisual()
    {
        // 이전 총알의 표시 객체를 다시 활성화해 GC 할당 없이 사용
        if (this.bulletVisualPool.Count > 0)
        {
            Transform pooled = this.bulletVisualPool.Pop();
            pooled.gameObject.SetActive(true);
            return pooled;
        }

        // 발사자 아래에 표시 수명을 묶고 고정 외형은 생성 시 한 번만 설정
        var visual = new GameObject("Bullet");
        visual.transform.SetParent(transform, false);
        var sprite = visual.AddComponent<SpriteRenderer>();
        sprite.sprite = this.bulletSprite;
        sprite.color = new Color(1f, 0.78f, 0.27f);
        sprite.sortingOrder = 1;
        return visual.transform;
    }


    // 공격 위치의 삼각형을 각 화면에 잠깐 표시
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_ShowTriangleAttack(Vector3 origin, Vector2 direction, float range, float size)
    {
        // 대기실을 떠난 뒤 수신한 공격 표시 제외
        if (!enabled || !this.health.IsInWaitRoom)
        {
            return;
        }

        // 플레이어가 이동해도 공격이 발생한 월드 좌표에 표시 유지
        var visual = new GameObject("Triangle Attack");
        var renderer = visual.AddComponent<SpriteRenderer>();
        renderer.color = new Color(1f, 0.78f, 0.27f);
        renderer.sortingOrder = 1;
        SetTriangleDisplay(renderer, origin, direction, range, size);
        Destroy(visual, TriangleAttackDisplayDuration);
    }


    // 조준 미리보기와 공격 표시의 삼각형 배치 공유
    private void SetTriangleDisplay(SpriteRenderer renderer, Vector3 origin, Vector2 direction, float range, float size)
    {
        // 발사점에 꼭짓점을 두고 최대 사거리에 넓은 변 배치
        renderer.sprite = GetTriangleBulletSprite();
        Vector3 spriteSize = renderer.sprite.bounds.size;
        float angle = Mathf.Atan2(direction.y, direction.x) * Mathf.Rad2Deg + 90f;
        renderer.transform.SetPositionAndRotation(origin + (Vector3)(direction * (range * 0.5f)),
            Quaternion.Euler(0f, 0f, angle));
        renderer.transform.localScale = new Vector3(size / spriteSize.x, range / spriteSize.y, 1f);
    }


    // 위쪽 꼭짓점이 뾰족한 탄환 스프라이트 재사용
    private Sprite GetTriangleBulletSprite()
    {
        // 첫 삼각형 표시 시 흰색 텍스처의 표시 영역을 삼각형으로 제한
        if (this.triangleBulletSprite == null)
        {
            Texture2D texture = Texture2D.whiteTexture;
            this.triangleBulletSprite = Sprite.Create(texture, new Rect(0f, 0f, texture.width, texture.height),
                new Vector2(0.5f, 0.5f));
            this.triangleBulletSprite.OverrideGeometry(
                new[] { new Vector2(0f, 0f), new Vector2(texture.width * 0.5f, texture.height), new Vector2(texture.width, 0f) },
                new ushort[] { 0, 1, 2 });
        }

        return this.triangleBulletSprite;
    }


    // 모든 총알의 표시를 이동하고 발사 화면에서만 탄환 모양에 따른 명중 검사
    private void AdvanceBullets(bool isShooter)
    {
        // 진행 중인 로컬 총알이 있을 때만 같은 Runner의 후보 조회
        if (this.bullets.Count == 0)
        {
            return;
        }

        this.targets.Clear();
        this.experienceBoxes.Clear();

        // 같은 Runner의 캐릭터와 경험치 박스를 명중 후보에 포함
        if (isShooter)
        {
            Runner.GetAllBehaviours(this.targets);
            Runner.GetAllBehaviours(this.experienceBoxes);
        }

        // 명중 시 RPC가 목록에서 제거하므로 제거 순서 유지를 위한 역순 처리
        double now = Time.timeAsDouble;

        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            Bullet bullet = this.bullets[index];

            if (!isShooter)
            {
                // 원격 표시는 발사자 위치 보간과 같은 원격 렌더 시간축을 쓰고 로컬 틱보다 앞서 만료하지 않음
                float remoteDistance = Mathf.Clamp((float)(Runner.RemoteRenderTime - (double)bullet.FireTick * Runner.DeltaTime) *
                    bullet.Speed, 0f, bullet.Range);

                if (remoteDistance >= bullet.Range)
                {
                    RemoveBullet(index);
                    continue;
                }

                SetBulletVisualPosition(bullet, remoteDistance);
                continue;
            }

            // 발사자 화면은 발사 순간부터 흐른 시간으로 표시와 명중 구간을 함께 진행해 첫 프레임부터 이동
            float traveled = Mathf.Min((float)(now - bullet.FireTime) * bullet.Speed, bullet.Range);
            float step = traveled >= bullet.Range
                ? bullet.RemainingDistance
                : traveled - (bullet.Range - bullet.RemainingDistance);

            if (step > 0f)
            {
                // 낮은 프레임에서도 지난 경로 전체를 판정하고 가장 먼저 닿은 대상에만 피해 전달
                if (TryApplyHit(bullet, step))
                {
                    continue;
                }

                // 다음 프레임 판정 시작점 갱신과 사거리 끝 도달 시 제거
                bullet.Position += bullet.Direction * step;
                bullet.RemainingDistance -= step;

                if (bullet.RemainingDistance <= 0f)
                {
                    RemoveBullet(index);
                    continue;
                }

                this.bullets[index] = bullet;
            }

            SetBulletVisualPosition(bullet, traveled);
        }
    }


    // 발사 지점에서 이동 거리만큼 떨어진 월드 좌표에 총알 표시
    private void SetBulletVisualPosition(Bullet bullet, float distance)
    {
        // 판정 좌표와 같은 직선 궤적을 발사자 깊이에 배치
        Vector2 position = bullet.Origin + bullet.Direction * distance;
        bullet.Visual.position = new Vector3(position.x, position.y, transform.position.z);
    }


    // 유효 범위에 있는 가장 가까운 대상 하나에 피해 전달
    private bool TryApplyHit(Bullet bullet, float maxDistance)
    {
        // 게임 씬 바위 앞에서 명중 구간을 잘라 뒤쪽 대상 피격 차단
        GamePlayMap map = SharedSession.Instance != null ? SharedSession.Instance.CurrentMap : null;
        bool hitRock = false;

        if (map != null)
        {
            foreach (BoxCollider2D rock in map.Rocks)
            {
                if (TryGetHitDistance(bullet, rock.bounds, maxDistance, out float distance))
                {
                    maxDistance = distance;
                    hitRock = true;
                }
            }
        }

        // 바위보다 가까운 캐릭터와 경험치 상자만 비교
        bool hitCharacter = TryFindHit(bullet, maxDistance, out WaitRoomPlayerHealth target, out float hitDistance);

        if (TryFindBoxHit(bullet, hitDistance, out ExperienceBox box, out float boxDistance))
        {
            // 캐릭터와 같은 기준으로 상자 중심에서 명중 지점까지의 거리 계산
            Vector2 boxHitOffset = bullet.Position + bullet.Direction * boxDistance - (Vector2)box.transform.position;

            // 사람 발사자 화면에서 상자 피해 숫자와 명중 연출 및 파괴를 확정 전에 먼저 표시
            if (this.botBrain == null)
            {
                box.PreviewDamage(bullet.Id, bullet.Damage, boxHitOffset, bullet.Direction);
            }

            RPC_Hit(bullet.Id, bullet.AttackId, box.Id, 0, bullet.Damage, boxHitOffset, bullet.Direction, bullet.UsesTriangle,
                Vector2.zero);
            return true;
        }

        if (!hitCharacter)
        {
            if (hitRock)
            {
                RPC_Hit(bullet.Id, bullet.AttackId, default, 0, 0, Vector2.zero, bullet.Direction, bullet.UsesTriangle,
                    Vector2.zero);
            }

            return hitRock;
        }

        // 기존 피해 표시와 대상의 상태 버전 및 이 화면에 보인 대상 위치를 사용한 명중 요청
        Vector2 hitPoint = bullet.Position + bullet.Direction * hitDistance;
        Vector2 targetViewPosition = target.transform.position;
        Vector2 hitOffset = hitPoint - targetViewPosition;
        int damage = target.Id == bullet.FocusTarget ? Mathf.RoundToInt(bullet.Damage * (1f + bullet.FocusBonus)) : bullet.Damage;
        // 사람의 예측 표시에는 해당 사람의 탄환만 사용
        if (this.botBrain == null)
        {
            target.PreviewDamage(bullet.Id, target.PreviewIncomingDamage(damage, this.health), hitOffset, bullet.Direction);
        }

        RPC_Hit(bullet.Id, bullet.AttackId, target.Id, target.DamageWindow, damage, hitOffset, bullet.Direction, bullet.UsesTriangle,
            targetViewPosition);
        return true;
    }


    // 공격 범위와 겹치는 가장 가까운 다른 캐릭터 검색
    private bool TryFindHit(Bullet bullet, float step, out WaitRoomPlayerHealth target, out float closestDistance)
    {
        // 캐릭터 사이에서 가장 짧은 접촉 거리 선택
        target = null;
        closestDistance = step;

        foreach (WaitRoomPlayerHealth candidate in this.targets)
        {
            if (candidate == null || candidate == this.health || !candidate.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            if (TryGetHitDistance(bullet, bounds, closestDistance, out float distance))
            {
                closestDistance = distance;
                target = candidate;
            }
        }

        return target != null;
    }


    // 공격 범위와 겹치는 가장 가까운 경험치 박스 검색
    private bool TryFindBoxHit(Bullet bullet, float step, out ExperienceBox target, out float closestDistance)
    {
        // 캐릭터와 같은 접촉 거리 기준으로 박스 비교
        target = null;
        closestDistance = step;

        foreach (ExperienceBox candidate in this.experienceBoxes)
        {
            if (candidate == null || !candidate.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            if (TryGetHitDistance(bullet, bounds, closestDistance, out float distance))
            {
                closestDistance = distance;
                target = candidate;
            }
        }

        return target != null;
    }


    // 탄환 모양에 따라 첫 접촉 거리 계산
    private static bool TryGetHitDistance(Bullet bullet, Bounds bounds, float step, out float distance)
    {
        // 즉시 삼각형 범위와 캡슐탄 이동 구간의 검사 분기
        return bullet.UsesTriangle
            ? TryGetTriangleHitDistance(bullet, bounds, step, out distance)
            : TryGetCapsuleHitDistance(bullet, bounds, step, out distance);
    }


    // 나타난 삼각형과 대상 사각형의 겹침 검사
    private static bool TryGetTriangleHitDistance(Bullet bullet, Bounds bounds, float maxDistance, out float distance)
    {
        // 꼭짓점을 발사점에 두고 사거리 끝의 넓은 변 구성
        Vector2 forward = bullet.Direction;
        Vector2 side = new Vector2(-forward.y, forward.x);
        Vector2 front = forward * bullet.RemainingDistance;
        Vector2 halfWidth = side * (bullet.Size * 0.5f);
        Vector2 left = front + halfWidth;
        Vector2 right = front - halfWidth;
        Vector2 center = (Vector2)bounds.center - bullet.Position;
        Vector2 extents = bounds.extents;
        Vector2 flankNormal = side * (2f * bullet.RemainingDistance / bullet.Size);

        // 발사 방향의 대상 앞면 거리로 같은 범위 안의 대상 비교
        float targetNear = Vector2.Dot(forward, center) -
            (Mathf.Abs(forward.x) * extents.x + Mathf.Abs(forward.y) * extents.y);
        distance = Mathf.Max(0f, targetNear);

        // 사각형의 두 축과 삼각형 세 변의 법선 모두에서 투영 구간 확인
        return distance <= maxDistance &&
            OverlapsTriangleOnAxis(Vector2.right, left, right, center, extents) &&
            OverlapsTriangleOnAxis(Vector2.up, left, right, center, extents) &&
            OverlapsTriangleOnAxis(forward, left, right, center, extents) &&
            OverlapsTriangleOnAxis(forward - flankNormal, left, right, center, extents) &&
            OverlapsTriangleOnAxis(forward + flankNormal, left, right, center, extents);
    }


    // 한 축에서 삼각형과 대상 사각형의 투영 범위 비교
    private static bool OverlapsTriangleOnAxis(Vector2 axis, Vector2 left, Vector2 right, Vector2 center, Vector2 extents)
    {
        // 발사점은 원점이므로 꼭짓점의 투영값을 0으로 포함
        float leftProjection = Vector2.Dot(axis, left);
        float rightProjection = Vector2.Dot(axis, right);
        float triangleMin = Mathf.Min(0f, Mathf.Min(leftProjection, rightProjection));
        float triangleMax = Mathf.Max(0f, Mathf.Max(leftProjection, rightProjection));
        float targetCenter = Vector2.Dot(axis, center);
        float targetHalfWidth = Mathf.Abs(axis.x) * extents.x + Mathf.Abs(axis.y) * extents.y;
        return triangleMin <= targetCenter + targetHalfWidth && triangleMax >= targetCenter - targetHalfWidth;
    }


    // 이동하는 캡슐이 대상 사각형에 처음 닿을 때 탄환 중심의 이동 거리 계산
    private static bool TryGetCapsuleHitDistance(Bullet bullet, Bounds bounds, float step, out float distance)
    {
        // 현재 캡슐 중심선의 뒤쪽 끝에서 이동 방향으로 검사
        float radius = bullet.Size * 0.5f;
        float spineLength = bullet.Size * (BulletLengthToWidth - 1f);
        Vector2 origin = bullet.Position - bullet.Direction * (spineLength * 0.5f);
        var ray = new Ray(origin, bullet.Direction);
        Vector3 center = new Vector3(bounds.center.x, bounds.center.y, 0f);
        Vector3 size = new Vector3(bounds.size.x, bounds.size.y, 0f);

        // 반지름만큼 둥글게 확장한 대상 경계를 직사각형 두 개와 모서리 원 네 개로 검사
        float entry = float.PositiveInfinity;
        var horizontal = new Bounds(center, size + Vector3.right * bullet.Size);
        var vertical = new Bounds(center, size + Vector3.up * bullet.Size);

        if (horizontal.IntersectRay(ray, out float horizontalEntry))
        {
            entry = horizontalEntry;
        }

        if (vertical.IntersectRay(ray, out float verticalEntry))
        {
            entry = Mathf.Min(entry, verticalEntry);
        }

        Vector2 min = bounds.min;
        Vector2 max = bounds.max;

        for (int corner = 0; corner < 4; corner++)
        {
            Vector2 offset = new Vector2(corner % 2 == 0 ? min.x : max.x, corner < 2 ? min.y : max.y) - origin;
            float projection = Vector2.Dot(offset, bullet.Direction);
            float perpendicular = offset.x * bullet.Direction.y - offset.y * bullet.Direction.x;
            float halfChordSquared = radius * radius - perpendicular * perpendicular;

            if (halfChordSquared < 0f)
            {
                continue;
            }

            float halfChord = Mathf.Sqrt(halfChordSquared);

            if (projection + halfChord >= 0f)
            {
                entry = Mathf.Min(entry, Mathf.Max(0f, projection - halfChord));
            }
        }

        // 중심선 길이를 빼서 앞쪽 끝의 접촉을 탄환 중심 이동 거리로 환산
        distance = Mathf.Max(0f, entry - spineLength);
        return distance <= step;
    }


    // 각 화면의 총알을 제거하고 대상에게 피해 확정 요청
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_Hit(int id, int attackId, NetworkBehaviourId targetId, int damageWindow, int damage,
        Vector2 hitOffset, Vector2 direction, bool isArea, Vector2 targetViewPosition, RpcInfo info = default)
    {
        // 표시 수명과 피해 적용을 독립 처리해 이미 사라진 원격 총알도 판정 반영
        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            if (this.bullets[index].Id == id)
            {
                RemoveBullet(index);
                break;
            }
        }

        // 전투 중인 발신자의 피해만 박스와 캐릭터의 상태 권한에 위임
        if (!this.health.IsInWaitRoom || targetId == default || !Runner.TryFindBehaviour(targetId, out NetworkBehaviour hitTarget))
        {
            return;
        }

        // 예측 숫자를 보정할 사람 발사자 식별
        PlayerRef attacker = this.player.IsBot ? PlayerRef.None : info.IsInvokeLocal ? Runner.LocalPlayer : info.Source;

        if (hitTarget is ExperienceBox box && box != null)
        {
            box.ApplyDamage(damage, attacker, id, hitOffset, direction);
        }
        else if (hitTarget is WaitRoomPlayerHealth target && target != null && target != this.health)
        {
            // 대상의 상태 권한에서 피해와 피격 연출 승인하고 다른 화면에서 온 명중만 지연 허용 범위 검증
            Vector2? shooterView = info.IsInvokeLocal ? (Vector2?)null : targetViewPosition;
            target.ApplyDamage(Id, id, damageWindow, damage, attacker, hitOffset, direction, attackId, isArea: isArea,
                shooterViewPosition: shooterView);
        }
    }


    // 총알 표시 반납과 이동 목록 갱신
    private void RemoveBullet(int index)
    {
        // 목록에서 떼어 낸 표시 객체를 숨겨 다음 발사에서 재사용
        Transform visual = this.bullets[index].Visual;
        this.bullets.RemoveAt(index);
        visual.gameObject.SetActive(false);
        this.bulletVisualPool.Push(visual);
    }


    // 현재 발사자의 모든 진행 중 총알 제거
    private void ClearBullets()
    {
        // 씬 이동 또는 연결 종료 전에 자식 표시 정리
        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            RemoveBullet(index);
        }
    }


    // 발사자가 방에서 사라질 때 남은 표시 제거
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // 다음 스폰에 남을 발사 제한과 재사용 버퍼 초기화
        ClearBullets();
        this.targets.Clear();
        this.experienceBoxes.Clear();
        this.shotId = 0;
        this.attackId = 0;
        this.burstDamageMultiplier = 1f;
        this.reloadDuration = ReloadInterval;
        this.nextBurstTime = 0;
        this.nextBulletTime = 0;
        this.remainingBurstBullets = 0;
        this.nextReloadTime = 0;
        ClearAimInput();

        if (this.touchControls != null)
        {
            this.touchControls.enabled = false;
        }
    }


    // 플레이어 제거 시 런타임 스프라이트 반환
    private void OnDestroy()
    {
        // 자식 표시 객체와 별개인 스프라이트 리소스 정리
        Destroy(this.aimSprite);
        Destroy(this.triangleBulletSprite);
    }
}
