using Fusion;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// WaitRoom 로컬 입력 처리와 사각형 캐릭터 위치 동기화
/// </summary>
public sealed class WaitRoomPlayerMovement : NetworkBehaviour
{
    // 이동 속도와 닉네임을 표시하는 플레이어 상태와 분리된 외형
    [Min(0f)]
    [SerializeField] private float moveSpeed = 4f;
    [SerializeField] private SpriteRenderer appearance;

    // 방에 속한 플레이어 위치와 로컬 및 원격 렌더링 보간 참조
    [Networked]
    private Vector2 Position { get; set; }
    private Vector2 previousTickPosition;
    private PropertyReader<Vector2> positionReader;
    private SharedSession session;
    private Vector2 moveInput;


    // 외형에 필요한 프리팹 참조 확인
    private void Awake()
    {
        // 외형을 표시할 컴포넌트가 누락된 프리팹의 설정 오류 기록
        if (this.appearance == null)
        {
            Debug.LogError("WaitRoomPlayerMovement의 SpriteRenderer 참조 누락", this);
        }
    }


    // 현재 방의 스폰 위치에서 네트워크 좌표 초기화
    public override void Spawned()
    {
        // 현재 세션과 스냅샷 속성 읽기 참조 보관
        this.session = SharedSession.Instance;
        this.positionReader = GetPropertyReader<Vector2>(nameof(Position));

        // 로컬 권한만 SharedSession이 정한 스폰 위치 기록
        if (Object.HasStateAuthority)
        {
            Position = transform.position;
        }

        // 첫 화면에서 원점으로 보간되지 않도록 현재 스폰 좌표 저장
        this.previousTickPosition = Position;
    }


    // Unity 입력 프레임에서 로컬 WASD 방향을 읽어 틱에 전달
    private void Update()
    {
        // 다른 참가자와 비활성 입력에서 이전 방향이 남지 않도록 초기화
        Keyboard keyboard = Keyboard.current;

        if (!CanMove() || keyboard == null)
        {
            this.moveInput = Vector2.zero;
            return;
        }

        // 반대 키 입력은 상쇄하고 대각선에서도 같은 속도 유지
        var direction = new Vector2(
            (keyboard.dKey.isPressed ? 1 : 0) - (keyboard.aKey.isPressed ? 1 : 0),
            (keyboard.wKey.isPressed ? 1 : 0) - (keyboard.sKey.isPressed ? 1 : 0));
        this.moveInput = Vector2.ClampMagnitude(direction, 1f);
    }


    // 입력 프레임에서 보관한 방향으로 Fusion 틱의 방 좌표 이동
    public override void FixedUpdateNetwork()
    {
        // 원격 참가자의 표시 좌표는 수신 스냅샷만 사용
        if (!Object.HasStateAuthority)
        {
            return;
        }

        // 정지한 틱에도 보간 시작점을 갱신해 마지막 이동 구간 반복 방지
        this.previousTickPosition = Position;

        if (CanMove())
        {
            Position += this.moveInput * (this.moveSpeed * Runner.DeltaTime);
        }
    }


    // 현재 WaitRoom과 로컬 상태 권한을 확인
    private bool CanMove()
    {
        // 스폰 완료 전에 Runner와 네트워크 속성 접근 차단
        return Object != null && Object.IsValid && Object.HasStateAuthority &&
            Runner.LocalPlayer == Object.StateAuthority && this.session != null &&
            this.session.CurrentScreen == SharedSession.Screen.Room && !this.session.IsBusy &&
            !this.session.IsSceneLoading;
    }


    // 렌더 프레임마다 로컬 틱 또는 원격 스냅샷 사이 위치 표시
    public override void Render()
    {
        // WaitRoom을 벗어날 때 게임 씬에 대기실 외형이 남지 않도록 숨김
        if (this.appearance == null)
        {
            return;
        }

        bool isInWaitRoom = this.session != null && this.session.CurrentScreen == SharedSession.Screen.Room;
        this.appearance.enabled = isInWaitRoom;

        if (!isInWaitRoom)
        {
            return;
        }

        // 로컬은 Fusion의 로컬 렌더 시간으로 이전 틱과 현재 틱 사이 보간
        Vector2 position = Position;

        if (Object.HasStateAuthority)
        {
            position = Vector2.Lerp(this.previousTickPosition, Position, Runner.LocalAlpha);
        }
        else if (TryGetSnapshotsBuffers(out var from, out var to, out float alpha))
        {
            position = Vector2.Lerp(this.positionReader.Read(from), this.positionReader.Read(to), alpha);
        }

        transform.position = new Vector3(position.x, position.y, transform.position.z);
    }
}
