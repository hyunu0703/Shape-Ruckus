using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.SceneManagement;

/// <summary>
/// 대기실 캐릭터의 탄약 관리와 포인터 조준 및 피격 전달, 같은 틱의 이동이 끝난 위치에서 발사하도록 이동보다 늦게 실행
/// </summary>
[DefaultExecutionOrder(1)]
public sealed class WaitRoomPlayerShooting : NetworkBehaviour, IStateAuthorityChanged, IBeforeUpdate
{
    // 조준 및 발사에 필요한 캐릭터 상태와 총알 외형
    [SerializeField] private WaitRoomPlayerHealth health;
    [SerializeField] private Sprite bulletSprite;
    private Sprite triangleBulletSprite;
    private PlayerRoomState player;

    // 점사 간격과 탄약 회복 규칙
    public const int MaxAmmo = 3;
    private const double BurstInterval = 0.5;
    private const double BulletInterval = 0.1;
    private const double ReloadInterval = 2.0;
    private const double AmmoProgressTolerance = 0.000001;
    private double nextBurstTime;
    private double nextReloadTime;
    private double reloadDuration = ReloadInterval;
    private int attackId;

    // 공격 시작 시 고정한 피해와 탄환 능력치
    private float burstBonus;
    private int burstBulletCount;
    private int burstBaseDamage;
    private PlayerRoomState.CharacterShape burstShape;
    private float burstRange;
    private float burstSpeed;
    private float burstSize;
    private bool burstPierces;

    [Networked] public int AmmoCount { get; private set; }

    // 봇의 마스터 승계에 사용하는 발사 순번과 충전 시각
    [Networked] private int BotAttackId { get; set; }
    [Networked] private int BotShotId { get; set; }
    [Networked] private double BotNextReloadTime { get; set; }
    private QuickMatchBotBrain botBrain;
    private NetworkBehaviourId botBurstTarget;

    // 사람과 봇의 점사와 장전에 공통으로 적용하는 네트워크 틱 시각
    private double CombatClock => Runner.SimulationTime;
    internal int AmmoCapacity => this.player != null && this.player.HasAugment(AugmentCatalog.Id.OneShot) ? 1 : MaxAmmo;
    // 현재 충전 중인 한 칸의 완료 비율
    public float ReloadProgress => AmmoCount < AmmoCapacity
        ? Mathf.Clamp01((float)(1.0 - (this.nextReloadTime - CombatClock) / this.reloadDuration))
        : 0f;

    // 승인된 명중 결과를 전달할 발사자의 체력 소유자
    internal WaitRoomPlayerHealth CombatHealth => this.health;

    public bool HasLocalControl => Object != null && Object.IsValid && Object.HasStateAuthority && this.player.IsLocalHuman;

    // 이 화면이 해당 캐릭터의 발사와 명중을 확정하는지 여부
    private bool IsShooter => this.botBrain != null ? Object.HasStateAuthority : HasLocalControl;

    // 총알 표시 규칙
    private const float BulletLengthToWidth = 1.5f;
    private const float TriangleAttackDisplayDuration = 0.15f;

    // 원격 탄환의 도착 지연 보상 한도와 로컬 피격 후보
    private const int MaxBulletLeadTicks = 2;
    private WaitRoomPlayerHealth localTarget;

    // 선택한 도형의 사거리를 조준과 발사에 공통 적용
    internal float AttackRange => this.player.SelectedShape.Range +
        (this.player.HasAugment(AugmentCatalog.Id.LongRange) ? AugmentCatalog.LongRangeBonus : 0f);

    // 거대한 탄환을 조준 표시와 명중 판정에 공통 적용
    private float BulletSize => this.player.SelectedShape.BulletSize *
        (this.player.HasAugment(AugmentCatalog.Id.GiantBullet) ? AugmentCatalog.GiantBulletScale : 1f);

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
        public float Bonus;
        public bool Pierces;
        public List<NetworkBehaviourId> PiercedTargets;
        public Vector2 Position;
        public Vector2 Direction;
        public float Speed;
        public float Size;
        public bool UsesTriangle;
        public float RemainingDistance;
        public int FireTick;
        public double VisualStartTime;
        public bool CheckedLocalHit;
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
        // 이전 경기의 공격과 재장전 대기 폐기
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


    // 같은 프레임의 틱에서 소비할 마우스 공격 입력 보관
    void IBeforeUpdate.BeforeUpdate()
    {
        // 모바일에서 터치가 생성한 브라우저 마우스 이벤트의 중복 발사 차단
        if (!CanAim || this.touchControls != null)
        {
            return;
        }

        // 틱이 실행되지 않는 프레임의 짧은 클릭도 다음 틱까지 유지
        Mouse mouse = Mouse.current;

        if (mouse != null && mouse.leftButton.wasPressedThisFrame)
        {
            BufferShot(CombatClock, ReadPointerDirection(mouse.position.ReadValue()));
        }
    }


    // 네트워크 틱마다 장전과 발사 및 탄환 이동과 명중 확정
    public override void FixedUpdateNetwork()
    {
        // 각 캐릭터의 상태 권한만 해당 캐릭터의 전투 처리
        if (!enabled || !IsShooter || !this.health.IsInWaitRoom)
        {
            return;
        }

        double now = CombatClock;
        ReloadAmmo(now);

        // 포인터와 봇 조준의 입력 경계를 분리하고 공통 점사 실행
        if (this.health.IsDead || this.health.IsStunned)
        {
            // 사망 전에 예약된 점사만 취소
            this.remainingBurstBullets = 0;
        }
        else if (this.botBrain != null)
        {
            UpdateBotFire(now);
        }
        else
        {
            AdvanceBurst(now);
            ConsumeBufferedShot(now);
        }

        // 이번 틱에 발사한 탄환도 첫 구간부터 판정
        AdvanceBullets();
    }


    // 렌더 프레임마다 틱 사이의 탄환 위치 표시
    public override void Render()
    {
        // 표시할 탄환이 없는 캐릭터 제외
        if (!enabled || this.bullets.Count == 0)
        {
            return;
        }

        // 발사자는 판정 틱 기준으로 표시하고 원격 탄환은 수신 지연을 일부 보상
        bool isShooter = IsShooter;
        double renderTick = Runner.Tick.Raw + (double)Runner.LocalAlpha;
        double now = Time.unscaledTimeAsDouble;

        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            Bullet bullet = this.bullets[index];
            double elapsed = isShooter ? (renderTick - bullet.FireTick) * Runner.DeltaTime : now - bullet.VisualStartTime;
            float distance = Mathf.Clamp((float)elapsed * bullet.Speed, 0f, bullet.Range);

            // 사거리 끝과 겹친 프레임까지 본인 화면의 피격 여부 확인
            if (!isShooter && !bullet.CheckedLocalHit && this.localTarget != null)
            {
                CheckLocalImpact(ref bullet, distance);
                this.bullets[index] = bullet;
            }

            // 발사자의 탄환 수명은 틱 판정이 결정하고 원격 화면은 표시 거리로 만료
            if (!isShooter && distance >= bullet.Range)
            {
                RemoveBullet(index);
                continue;
            }

            SetBulletVisualPosition(bullet, distance);
        }
    }


    // 캐릭터와 카메라 이동이 끝난 뒤 로컬 공격 범위 표시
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

        // 입력이 잠긴 동안 이전 조준 및 발사 요청 폐기
        if (!CanAim)
        {
            ClearAimInput();
            return;
        }

        ShowAimPreview(ReadAimPreviewDirection());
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
        double duration = ReloadInterval * this.player.Augments.GetReloadTimeMultiplier();

        if (duration != this.reloadDuration)
        {
            double remainingFraction = System.Math.Clamp((this.nextReloadTime - now) / this.reloadDuration, 0.0, 1.0);
            SetReloadTime(now + duration * remainingFraction);
            this.reloadDuration = duration;
        }

        // 틱 사이에 지난 충전 시간까지 반영하고 최대 탄약 유지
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


    // 일격필살 선택 시 현재 탄약을 새 최대치로 제한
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


    // 터치 제스처의 확정 방향을 다음 틱의 발사 처리에 전달
    internal void RequestTouchShot(Vector2 direction)
    {
        // 마우스와 같은 입력 보관 시간과 탄약 조건 적용
        BufferShot(CombatClock, direction);
    }


    // 모바일 공격 탭에서 사거리 안의 가장 가까운 피격 대상 방향 조회
    internal Vector2 FindTouchAutoAimDirection()
    {
        // 현재 세션의 플레이어, 허수아비, 경험치 상자를 기존 피격 후보 목록에 수집
        CollectHitCandidates();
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
        this.bufferedShotDirection = Vector2.zero;
        this.bufferedShotExpiresAt = 0;
        ShowAimPreview(Vector2.zero);
    }


    // 공격 범위를 표시할 터치 방향 또는 마우스 방향 조회
    private Vector2 ReadAimPreviewDirection()
    {
        // 모바일은 공격 손잡이를 끄는 동안의 방향 사용
        if (this.touchControls != null)
        {
            return this.touchControls.AimPreviewDirection;
        }

        // PC에서 우클릭을 누르는 동안 유효한 포인터 방향 표시
        Mouse mouse = Mouse.current;
        return mouse != null && mouse.rightButton.isPressed
            ? ReadPointerDirection(mouse.position.ReadValue())
            : Vector2.zero;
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


    // 공격 제한이 풀린 첫 틱에 보관한 입력 한 번 소비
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

        // 발사 시점의 공격 단위 강화와 소비 여부 고정
        this.attackId++;

        if (this.botBrain != null)
        {
            BotAttackId = this.attackId;
        }

        var shape = this.player.SelectedShape;
        this.burstShape = shape;
        this.burstBulletCount = shape.BulletCount + (this.player.HasAugment(AugmentCatalog.Id.FourthBullet) ? 1 : 0);

        // 약화된 공격력을 기준으로 공격 전체의 피해 보너스 계산
        this.burstBaseDamage = Mathf.RoundToInt(this.player.GetAttackDamage(shape.Damage) * this.health.AttackDamageMultiplier);
        this.burstBonus = this.player.Augments.BeginNormalAttack(AmmoCount, AmmoCapacity,
            this.burstBaseDamage * shape.BulletCount, Runner.SimulationTime);

        // 완충 상태의 첫 소비부터 다음 한 칸의 충전 시작
        if (AmmoCount == AmmoCapacity)
        {
            SetReloadTime(now + this.reloadDuration);
        }

        // 점사 전체에 탄약 한 칸을 사용하고 첫 발 즉시 발사
        AmmoCount--;

        this.nextBurstTime = now + BurstInterval;
        this.burstDirection = direction;

        // 한 번의 공격에서 발사 시점의 투사체 능력치 보존
        this.burstRange = AttackRange;
        this.burstSpeed = shape.BulletSpeed *
            (this.player.HasAugment(AugmentCatalog.Id.SwiftBullet) ? 1f + AugmentCatalog.SwiftBulletSpeed : 1f);
        this.burstSize = BulletSize;
        this.burstPierces = this.player.HasAugment(AugmentCatalog.Id.PiercingBullet);
        this.remainingBurstBullets = this.burstBulletCount;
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
        var shape = this.player.SelectedShape;
        int directionCount = shape.BulletSpreadAngle > 0f ? shape.BulletCount : 1;
        float range = AttackRange;
        float size = BulletSize;

        while (this.aimPreviews.Count < directionCount)
        {
            this.aimPreviews.Add(CreateAimPreview());
        }

        // 도형별 탄환 모양을 시작점부터 최대 사거리까지 늘려 표시
        for (int index = 0; index < directionCount; index++)
        {
            Vector2 shotDirection = GetShotDirection(direction, directionCount, index, shape.BulletSpreadAngle);
            SpriteRenderer preview = this.aimPreviews[index];
            if (shape.UsesTriangleBullet)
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


    // 예약 시각에 점사 또는 산탄 발사
    private void AdvanceBurst(double now)
    {
        // 화면 보간과 무관한 이번 틱의 확정 위치에서 발사
        Vector2 muzzle = this.health.CombatPosition;
        var origin = new Vector3(muzzle.x, muzzle.y, transform.position.z);

        // 건너뛴 틱이 있어도 점사에 남은 예약탄만 따라잡아 발사
        while (this.remainingBurstBullets > 0 && now >= this.nextBulletTime)
        {
            // 산탄은 같은 예약 시각에 모두 발사하고 점사는 탄 간격 적용
            var shape = this.burstShape;
            int index = this.burstBulletCount - this.remainingBurstBullets;
            this.remainingBurstBullets--;

            if (shape.BulletSpreadAngle == 0f || this.remainingBurstBullets == 0)
            {
                this.nextBulletTime += BulletInterval;
            }

            // 도형의 타격당 기본 피해를 고정하고 네 번째 탄환만 낮은 피해 적용
            float projectileScale = index >= shape.BulletCount ? AugmentCatalog.FourthBulletScale : 1f;
            int damage = Mathf.RoundToInt(this.burstBaseDamage * projectileScale);
            float speed = this.burstSpeed;
            Vector2 direction = GetShotDirection(this.burstDirection, this.burstBulletCount, index, shape.BulletSpreadAngle);
            int id = ++this.shotId;

            if (this.botBrain != null)
            {
                BotShotId = id;
            }

            float range = this.burstRange;
            float size = this.burstSize;

            if (shape.UsesTriangleBullet)
            {
                // 표시를 요청한 틱에 한 번만 삼각형 범위 판정
                RPC_ShowTriangleAttack(origin, direction, range, size);
                CollectHitCandidates();
                var attack = new Bullet
                {
                    Id = id,
                    AttackId = this.attackId,
                    Damage = damage,
                    Bonus = this.burstBonus,
                    Position = origin,
                    Direction = direction,
                    Size = size,
                    UsesTriangle = true,
                    RemainingDistance = range
                };
                TryApplyHit(ref attack, range);
            }
            else
            {
                RPC_Fire(id, this.attackId, Runner.Tick.Raw, damage, this.burstBonus, range, speed, size, origin, direction,
                    this.burstPierces);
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
    private void RPC_Fire(int id, int attackId, int fireTick, int damage, float bonus, float range, float speed, float size,
        Vector3 origin, Vector2 direction, bool pierces)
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

        // 원격 발사에서만 같은 Runner의 로컬 사람을 피격 후보로 보관
        if (!IsShooter && (this.localTarget == null || this.localTarget.Object == null || !this.localTarget.Object.IsValid) &&
            Runner.TryGetPlayerObject(Runner.LocalPlayer, out NetworkObject local))
        {
            local.TryGetComponent(out this.localTarget);
        }

        // 두 화면의 틱 차이가 커도 탄환이 한 번에 사거리를 건너뛰지 않도록 제한
        int leadTicks = Mathf.Clamp(Runner.Tick.Raw - fireTick, 0, MaxBulletLeadTicks);
        this.bullets.Add(new Bullet
        {
            Id = id,
            AttackId = attackId,
            Damage = damage,
            Bonus = bonus,
            Pierces = pierces,
            Position = origin,
            Direction = direction,
            Speed = speed,
            Size = size,
            RemainingDistance = range,
            FireTick = fireTick,
            VisualStartTime = Time.unscaledTimeAsDouble - leadTicks * Runner.DeltaTime,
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


    // 발사 화면의 틱마다 탄환을 이동하고 탄환 모양에 따른 명중 검사
    private void AdvanceBullets()
    {
        // 진행 중인 로컬 총알이 있을 때만 같은 Runner의 후보 조회
        if (this.bullets.Count == 0)
        {
            return;
        }

        CollectHitCandidates();

        // 정지 시 RPC가 목록에서 제거하므로 제거 순서 유지를 위한 역순 처리
        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            Bullet bullet = this.bullets[index];

            // 다음 틱까지 화면에 그릴 구간을 먼저 판정해 표시가 장애물과 대상을 앞지르는 현상 방지
            float elapsed = (Runner.Tick.Raw - bullet.FireTick + 1) * Runner.DeltaTime;
            float traveled = Mathf.Min(elapsed * bullet.Speed, bullet.Range);
            float step = traveled >= bullet.Range
                ? bullet.RemainingDistance
                : traveled - (bullet.Range - bullet.RemainingDistance);

            // 건너뛴 틱이 있어도 지난 경로 전체를 판정하고 관통하지 않는 명중에서 이동 종료
            if (TryApplyHit(ref bullet, step))
            {
                RPC_StopBullet(bullet.Id);
                continue;
            }

            // 다음 틱 판정 시작점 갱신과 사거리 끝 도달 시 제거
            bullet.Position += bullet.Direction * step;
            bullet.RemainingDistance -= step;

            if (bullet.RemainingDistance <= 0f)
            {
                RemoveBullet(index);
                continue;
            }

            this.bullets[index] = bullet;
        }
    }


    // 같은 Runner의 캐릭터와 경험치 상자를 명중 후보 목록에 수집
    private void CollectHitCandidates()
    {
        // 이전 조회 결과를 지우고 할당 없이 기존 목록 재사용
        this.targets.Clear();
        this.experienceBoxes.Clear();
        Runner.GetAllBehaviours(this.targets);
        Runner.GetAllBehaviours(this.experienceBoxes);
    }


    // 발사 지점에서 이동 거리만큼 떨어진 월드 좌표에 총알 표시
    private void SetBulletVisualPosition(Bullet bullet, float distance)
    {
        // 판정 좌표와 같은 직선 궤적을 발사자 깊이에 배치
        Vector2 position = bullet.Origin + bullet.Direction * distance;
        bullet.Visual.position = new Vector3(position.x, position.y, transform.position.z);
    }


    // 원격 탄환이 본인과 처음 겹친 프레임에만 실제 명중 순서와 대조
    private void CheckLocalImpact(ref Bullet bullet, float distance)
    {
        // 지나간 탄환 뒤로 걸어 들어온 경우를 제외하기 위해 이번 구간만 검사
        float previous = bullet.Range - bullet.RemainingDistance;
        bullet.RemainingDistance = bullet.Range - distance;
        bullet.Position = bullet.Origin + bullet.Direction * previous;

        if (!this.localTarget.TryGetHitBounds(out Bounds bounds) ||
            !TryGetHitDistance(bullet, bounds, distance - previous, out _))
        {
            return;
        }

        // 발사점부터 본인까지 바위와 상자 및 다른 캐릭터가 먼저 맞으면 예측 생략
        bullet.CheckedLocalHit = true;
        bullet.Position = bullet.Origin;
        CollectHitCandidates();
        ClipAtRock(bullet, ref distance);

        if (!TryFindHit(bullet, distance, out WaitRoomPlayerHealth target, out float hitDistance) ||
            target != this.localTarget || TryFindBoxHit(bullet, hitDistance, out _, out _))
        {
            return;
        }

        // 확정 요청을 보내지 않고 기존 피해 계산식으로 로컬 HUD만 갱신
        int amount = target.PreviewIncomingDamage(bullet.Damage, bullet.Bonus, this.health);
        target.PreviewIncomingHit(Id, bullet.Id, amount);
    }


    // 실제 명중과 로컬 피격 예측에 같은 바위 차단 거리 적용
    private static bool ClipAtRock(Bullet bullet, ref float maxDistance)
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

        return hitRock;
    }


    // 이동 구간의 대상에 피해를 전달하고 탄환이 멈췄는지 반환
    private bool TryApplyHit(ref Bullet bullet, float maxDistance)
    {
        // 가장 가까운 장애물까지만 명중 판정
        bool hitRock = ClipAtRock(bullet, ref maxDistance);

        while (true)
        {
            // 바위보다 가까운 캐릭터와 경험치 상자만 비교
            bool hitCharacter = TryFindHit(bullet, maxDistance, out WaitRoomPlayerHealth target, out float hitDistance);

            if (TryFindBoxHit(bullet, hitDistance, out ExperienceBox box, out float boxDistance))
            {
                ApplyBoxHit(bullet, box, boxDistance);
                return true;
            }

            if (!hitCharacter)
            {
                return hitRock;
            }

            ApplyCharacterHit(bullet, target, hitDistance);

            if (!bullet.Pierces)
            {
                return true;
            }

            // 이미 맞은 적을 제외하고 같은 이동 구간의 다음 대상 계속 검사
            bullet.PiercedTargets ??= new List<NetworkBehaviourId>();
            bullet.PiercedTargets.Add(target.Id);
        }
    }


    // 상자 전용 보너스를 포함한 피해 예측과 확정 요청
    private void ApplyBoxHit(Bullet bullet, ExperienceBox box, float distance)
    {
        // 캐릭터와 같은 기준으로 상자 중심에서 명중 지점까지의 거리 계산
        Vector2 hitOffset = bullet.Position + bullet.Direction * distance - (Vector2)box.transform.position;
        float bonus = this.player.LimitDamageBonus(bullet.Bonus + this.player.Augments.GetBoxBonus());
        int damage = Mathf.RoundToInt(bullet.Damage * (1f + bonus));

        // 사람 발사자 화면에서 상자 피해 숫자와 명중 연출 및 파괴를 확정 전에 먼저 표시
        if (this.botBrain == null)
        {
            box.PreviewDamage(bullet.Id, damage, hitOffset, bullet.Direction);
        }

        RPC_Hit(bullet.Id, bullet.AttackId, box.Id, 0, damage, 0f, hitOffset, bullet.Direction, Vector2.zero, box.RpcRecipient);
    }


    // 관통 순서와 약점 보너스를 반영한 캐릭터 피해 예측과 확정 요청
    private void ApplyCharacterHit(Bullet bullet, WaitRoomPlayerHealth target, float distance)
    {
        // 대상의 상태 버전 및 이 화면에 보인 대상 위치를 사용한 명중 정보 구성
        Vector2 hitPoint = bullet.Position + bullet.Direction * distance;
        Vector2 targetViewPosition = target.transform.position;
        Vector2 hitOffset = hitPoint - targetViewPosition;
        int damage = bullet.PiercedTargets != null
            ? Mathf.RoundToInt(bullet.Damage * AugmentCatalog.PiercingScale) : bullet.Damage;
        float bonus = bullet.Bonus + this.player.Augments.ConsumeFocusBonus(target.Id, bullet.AttackId, Runner.SimulationTime);

        // 사람의 예측 표시에는 해당 사람의 탄환만 사용
        if (this.botBrain == null)
        {
            target.PreviewDamage(bullet.Id, target.PreviewIncomingDamage(damage, bonus, this.health), hitOffset, bullet.Direction);
        }

        RPC_Hit(bullet.Id, bullet.AttackId, target.Id, target.DamageWindow, damage, bonus, hitOffset, bullet.Direction,
            targetViewPosition, target.RpcRecipient);
    }


    // 공격 범위와 겹치는 가장 가까운 다른 캐릭터 검색
    private bool TryFindHit(Bullet bullet, float step, out WaitRoomPlayerHealth target, out float closestDistance)
    {
        // 캐릭터 사이에서 가장 짧은 접촉 거리 선택
        target = null;
        closestDistance = step;

        foreach (WaitRoomPlayerHealth candidate in this.targets)
        {
            if (candidate == null || candidate == this.health ||
                (bullet.PiercedTargets != null && bullet.PiercedTargets.Contains(candidate.Id)) ||
                !candidate.TryGetHitBounds(out Bounds bounds))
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


    // 장애물이나 대상에 닿아 멈춘 총알을 모든 화면에서 제거
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_StopBullet(int id)
    {
        // 다른 대상에서 멈춘 탄환의 잘못된 로컬 예측 회수
        if (this.localTarget != null)
        {
            this.localTarget.ClearIncomingHit(Id, id);
        }

        // 원격 화면에서 사거리 끝에 도달해 이미 사라진 총알은 무시
        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            if (this.bullets[index].Id == id)
            {
                RemoveBullet(index);
                break;
            }
        }
    }


    // 피해를 확정할 대상의 상태 권한에만 명중 정보 전달
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_Hit(int id, int attackId, NetworkBehaviourId targetId, int damageWindow, int damage, float bonus,
        Vector2 hitOffset, Vector2 direction, Vector2 targetViewPosition, [RpcTarget] PlayerRef recipient, RpcInfo info = default)
    {
        // 전투 중인 발신자의 피해만 박스와 캐릭터의 상태 권한에 위임
        if (!this.health.IsInWaitRoom || !Runner.TryFindBehaviour(targetId, out NetworkBehaviour hitTarget))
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
            target.ApplyDamage(Id, id, damageWindow, damage, attacker, hitOffset, direction, attackId, bonus,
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
