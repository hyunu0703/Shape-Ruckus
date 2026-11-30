using System.Collections.Generic;
using Fusion;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;

/// <summary>
/// 대기실 캐릭터의 탄약 관리와 포인터 조준 및 피격 전달
/// </summary>
public sealed class WaitRoomPlayerShooting : NetworkBehaviour
{
    // 조준 및 발사에 필요한 캐릭터 상태와 총알 외형
    [SerializeField] private WaitRoomPlayerHealth health;
    [SerializeField] private Sprite bulletSprite;

    // 점사 간격과 탄약 회복 규칙
    public const int MaxAmmo = 3;
    private const int BulletsPerBurst = 5;
    private const double BurstInterval = 0.5;
    private const double BulletInterval = 0.1;
    private const double ReloadInterval = 2.0;
    private double nextBurstTime;
    private double nextReloadTime;

    public int AmmoCount { get; private set; } = MaxAmmo;
    // 현재 충전 중인 한 칸의 완료 비율
    public float ReloadProgress => AmmoCount < MaxAmmo
        ? Mathf.Clamp01((float)(1.0 - (this.nextReloadTime - Time.timeAsDouble) / ReloadInterval))
        : 0f;

    public bool HasLocalControl => Object != null && Object.IsValid && Object.HasStateAuthority &&
        Object.StateAuthority == Runner.LocalPlayer;

    // 총알 이동 및 피해 규칙
    private const float BulletSpeed = 14f;
    private const float BulletRange = 14f;
    private const float BulletSize = 0.16f;
    private const int BulletDamage = 100;

    // 클릭 시 고정한 조준 방향과 예약된 점사
    private Vector2 burstDirection;
    private int remainingBurstBullets;
    private double nextBulletTime;

    // 총알 상태와 반복 판정용 버퍼
    private readonly List<Bullet> bullets = new();
    private readonly List<WaitRoomPlayerHealth> targets = new(SharedSession.MaxPlayers);
    private readonly List<ExperienceBox> experienceBoxes = new();
    private int shotId;

    // 로컬 조준과 화면 UI 판정용 참조
    private Camera aimCamera;
    private EventSystem eventSystem;
    private PointerEventData pointer;
    private readonly List<RaycastResult> uiHits = new();

    /// <summary>
    /// 한 발의 이동 상태와 각 클라이언트의 표시 객체
    /// </summary>
    private struct Bullet
    {
        // 발사자 내 식별자와 직선 궤적
        public int Id;
        public Vector2 Position;
        public Vector2 Direction;
        public float RemainingDistance;
        public int LastTick;
        public Transform Visual;
    }


    // 발사에 필요한 프리팹 참조 검증
    private void Awake()
    {
        // 누락 시 발사 입력과 원격 총알 생성 중단
        if (this.health == null || this.bulletSprite == null)
        {
            Debug.LogError("WaitRoomPlayerShooting의 체력 또는 스프라이트 참조 누락", this);
            enabled = false;
        }
    }


    // 총알 이동과 로컬 클릭 처리
    private void LateUpdate()
    {
        // 대기실을 떠날 때 남은 총알 제거와 예약된 점사 취소
        if (!this.health.IsInWaitRoom)
        {
            ClearBullets();
            this.remainingBurstBullets = 0;
            return;
        }

        // 각 캐릭터의 상태 권한만 해당 캐릭터의 발사와 명중 처리
        bool isShooter = HasLocalControl;
        AdvanceBullets(isShooter);

        if (isShooter)
        {
            double now = Time.timeAsDouble;
            ReloadAmmo(now);

            if (this.health.IsDead)
            {
                // 사망 전에 예약된 점사만 취소
                this.remainingBurstBullets = 0;
                return;
            }

            AdvanceBurst(now);
            TryStartBurst(now);
        }
        else
        {
            this.remainingBurstBullets = 0;
        }
    }


    // 사용한 탄약의 순차 회복
    private void ReloadAmmo(double now)
    {
        // 프레임 사이에 지난 충전 시간까지 반영하고 최대 탄약 유지
        while (AmmoCount < MaxAmmo && now >= this.nextReloadTime)
        {
            AmmoCount++;
            this.nextReloadTime += ReloadInterval;
        }
    }


    // 좌클릭 지점을 월드 좌표로 변환해 점사 시작
    private void TryStartBurst(double now)
    {
        // 탄약 부족과 진행 중인 점사 및 입력 잠금 중 클릭 제외
        Mouse mouse = Mouse.current;
        SharedSession session = SharedSession.Instance;

        if (mouse == null || !mouse.leftButton.wasPressedThisFrame || AmmoCount == 0 || this.remainingBurstBullets > 0 ||
            now < this.nextBurstTime || now < this.nextBulletTime ||
            session.IsBusy || session.IsSceneLoading)
        {
            return;
        }

        // 방 설정 UI로 향한 클릭은 발사로 전달하지 않음
        Vector2 screenPosition = mouse.position.ReadValue();

        if (IsOverUi(screenPosition))
        {
            return;
        }

        if (this.aimCamera == null)
        {
            this.aimCamera = Camera.main;

            if (this.aimCamera == null)
            {
                Debug.LogError("WaitRoomPlayerShooting의 조준 카메라 참조 누락", this);
                return;
            }
        }

        // 카메라 추적과 같은 XY 평면 위의 캐릭터 좌표에서 조준
        Vector3 origin = transform.position;
        var plane = new Plane(Vector3.forward, origin);
        Ray aim = this.aimCamera.ScreenPointToRay(screenPosition);

        if (!plane.Raycast(aim, out float distance))
        {
            return;
        }

        Vector2 direction = ((Vector2)(aim.GetPoint(distance) - origin)).normalized;

        if (direction == Vector2.zero)
        {
            return;
        }

        // 가득 찬 상태에서 첫 탄약 사용 시 충전 시작
        if (AmmoCount == MaxAmmo)
        {
            this.nextReloadTime = now + ReloadInterval;
        }

        // 점사 전체에 탄약 한 칸을 사용하고 첫 발 즉시 발사
        AmmoCount--;
        this.nextBurstTime = now + BurstInterval;
        this.burstDirection = direction;
        this.remainingBurstBullets = BulletsPerBurst;
        this.nextBulletTime = now;
        AdvanceBurst(now);
    }


    // 다음 발의 예약 시간에 점사 진행
    private void AdvanceBurst(double now)
    {
        // 늦은 프레임에서 점사에 남은 예약탄만 따라잡아 발사
        while (this.remainingBurstBullets > 0 && now >= this.nextBulletTime)
        {
            // 실제 프레임 시각 대신 기존 예약 시각 기준으로 다음 발 계산
            this.remainingBurstBullets--;
            this.nextBulletTime += BulletInterval;
            RPC_Fire(++this.shotId, Runner.Tick.Raw, transform.position, this.burstDirection);
        }
    }


    // 클릭 프레임의 UI 가림 여부 확인
    private bool IsOverUi(Vector2 screenPosition)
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


    // 발사자가 계산한 궤적을 각 화면에 생성
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_Fire(int id, int fireTick, Vector3 origin, Vector2 direction)
    {
        // 씬 이동 후 도착한 발사 이벤트 제외
        if (!enabled || !this.health.IsInWaitRoom)
        {
            return;
        }

        // 발사자 아래에 표시 수명을 묶되 월드 좌표로 궤적 갱신
        var visual = new GameObject("Bullet");
        visual.transform.SetParent(transform, false);
        visual.transform.position = origin;
        visual.transform.localScale = new Vector3(BulletSize, BulletSize, 1f);
        var sprite = visual.AddComponent<SpriteRenderer>();
        sprite.sprite = this.bulletSprite;
        sprite.color = new Color(1f, 0.78f, 0.27f);
        sprite.sortingOrder = 1;

        this.bullets.Add(new Bullet
        {
            Id = id,
            Position = origin,
            Direction = direction,
            RemainingDistance = BulletRange,
            LastTick = fireTick,
            Visual = visual.transform
        });
    }


    // 모든 총알의 표시를 이동하고 발사 화면에서만 선분 명중 검사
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

        // 같은 틱의 중복 판정 방지와 제거 순서 유지를 위한 역순 처리
        int currentTick = Runner.Tick.Raw;

        for (int index = this.bullets.Count - 1; index >= 0; index--)
        {
            Bullet bullet = this.bullets[index];
            int elapsedTicks = currentTick - bullet.LastTick;

            if (elapsedTicks <= 0)
            {
                continue;
            }

            // 수신이 늦은 원격 탄환과 낮은 프레임에서 경과한 경로 반영
            bullet.LastTick = currentTick;
            float step = Mathf.Min(BulletSpeed * Runner.DeltaTime * elapsedTicks, bullet.RemainingDistance);

            // 가장 먼저 닿은 대상에만 피해를 주고 기존 캐릭터 피격 연출 유지
            if (isShooter)
            {
                bool hitCharacter = TryFindHit(bullet, step, out WaitRoomPlayerHealth target, out float hitDistance);

                if (TryFindBoxHit(bullet, hitDistance, out ExperienceBox box))
                {
                    RPC_Hit(bullet.Id, box.Id, 0, Vector2.zero, bullet.Direction);
                    continue;
                }

                if (hitCharacter)
                {
                    Vector2 hitPoint = bullet.Position + bullet.Direction * hitDistance;
                    Vector2 hitOffset = hitPoint - (Vector2)target.transform.position;
                    target.PreviewDamage(bullet.Id, BulletDamage);
                    // 피격 가능했던 대상의 상태 버전을 명중 요청에 고정
                    RPC_Hit(bullet.Id, target.Id, target.DamageWindow, hitOffset, bullet.Direction);
                    continue;
                }
            }

            // 다음 프레임 판정 시작점과 표시 좌표 갱신
            bullet.Position += bullet.Direction * step;
            bullet.RemainingDistance -= step;

            if (bullet.RemainingDistance <= 0f)
            {
                RemoveBullet(index);
                continue;
            }

            bullet.Visual.position = new Vector3(bullet.Position.x, bullet.Position.y, transform.position.z);
            this.bullets[index] = bullet;
        }
    }


    // 이동 구간에서 외형에 먼저 닿은 다른 캐릭터 검색
    private bool TryFindHit(Bullet bullet, float step, out WaitRoomPlayerHealth target, out float closestDistance)
    {
        // 화면에 표시되는 XY 위치를 기준으로 총알 크기만큼 피격 범위 확장
        target = null;
        closestDistance = step;
        var ray = new Ray(bullet.Position, bullet.Direction);

        foreach (WaitRoomPlayerHealth candidate in this.targets)
        {
            if (candidate == null || candidate == this.health || !candidate.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            bounds.center = new Vector3(bounds.center.x, bounds.center.y, 0f);
            bounds.Expand(BulletSize);

            if (bounds.IntersectRay(ray, out float distance) && distance <= closestDistance)
            {
                closestDistance = distance;
                target = candidate;
            }
        }

        return target != null;
    }


    // 이동 구간에서 가장 먼저 닿은 경험치 박스 검색
    private bool TryFindBoxHit(Bullet bullet, float step, out ExperienceBox target)
    {
        // 대기실 피격 범위와 같은 탄환 크기로 박스 경계 확장
        target = null;
        float closestDistance = step;
        var ray = new Ray(bullet.Position, bullet.Direction);

        foreach (ExperienceBox candidate in this.experienceBoxes)
        {
            if (candidate == null || !candidate.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            bounds.center = new Vector3(bounds.center.x, bounds.center.y, 0f);
            bounds.Expand(BulletSize);

            if (bounds.IntersectRay(ray, out float distance) && distance <= closestDistance)
            {
                closestDistance = distance;
                target = candidate;
            }
        }

        return target != null;
    }


    // 각 화면의 총알을 제거하고 대상에게 피해 확정 요청
    [Rpc(RpcSources.StateAuthority, RpcTargets.All, TickAligned = false)]
    private void RPC_Hit(int id, NetworkBehaviourId targetId, int damageWindow, Vector2 hitOffset, Vector2 direction, RpcInfo info = default)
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

        // 대기실 박스와 캐릭터의 피해를 각 상태 권한에 위임
        if (!Runner.TryFindBehaviour(targetId, out NetworkBehaviour hitTarget))
        {
            return;
        }

        if (this.health.IsInWaitRoom && hitTarget is ExperienceBox box && box != null)
        {
            box.ApplyDamage(BulletDamage);
        }
        else if (hitTarget is WaitRoomPlayerHealth target && target != null && target != this.health)
        {
            // 대상의 상태 권한에서 피해와 피격 연출 승인
            PlayerRef attacker = info.IsInvokeLocal ? Runner.LocalPlayer : info.Source;
            target.ApplyDamage(Id, id, damageWindow, BulletDamage, attacker, hitOffset, direction);
        }
    }


    // 총알 표시 제거와 이동 목록 갱신
    private void RemoveBullet(int index)
    {
        // 목록에서 떼어 낸 표시 객체의 수명 종료
        Transform visual = this.bullets[index].Visual;
        this.bullets.RemoveAt(index);
        Destroy(visual.gameObject);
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
        AmmoCount = MaxAmmo;
        this.nextBurstTime = 0;
        this.nextBulletTime = 0;
        this.remainingBurstBullets = 0;
        this.nextReloadTime = 0;
    }
}
