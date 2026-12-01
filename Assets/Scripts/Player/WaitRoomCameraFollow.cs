using Fusion;
using UnityEngine;

/// <summary>
/// 로컬 캐릭터를 추적하고 선택한 직업에 맞춰 대기실 카메라 시야 적용
/// </summary>
[RequireComponent(typeof(Camera))]
public sealed class WaitRoomCameraFollow : MonoBehaviour
{
    // 로컬 플레이어 추적 참조
    private SharedSession session;
    private NetworkObject target;
    private PlayerRoomState player;

    // 직업을 선택하기 전의 기본 시야
    private const float DefaultCameraSize = 8f;
    private Camera roomCamera;


    // 카메라와 대기실 세션 참조 확보
    private void Start()
    {
        // 카메라 참조 누락 시 추적 중단
        if (!TryGetComponent(out this.roomCamera))
        {
            Debug.LogError("대기실 추적에 필요한 Camera 컴포넌트 누락", this);
            enabled = false;
            return;
        }

        // 직업 선택 전과 씬 직접 실행 시 기본 시야 사용
        this.roomCamera.orthographicSize = DefaultCameraSize;
        this.session = SharedSession.Instance;
    }


    // Fusion이 캐릭터 좌표를 표시한 뒤 카메라 이동
    private void LateUpdate()
    {
        // 세션에 실제로 입장한 뒤 로컬 PlayerObject가 등록될 때만 대상 확정
        if (this.target == null || !this.target.IsValid)
        {
            NetworkRunner runner = this.session != null ? this.session.Runner : null;

            if (runner == null || !runner.IsRunning || !runner.TryGetPlayerObject(runner.LocalPlayer, out this.target))
            {
                this.roomCamera.orthographicSize = DefaultCameraSize;
                return;
            }

            // 새 로컬 캐릭터의 직업 선택 상태 참조 확보
            this.target.TryGetComponent(out this.player);
        }

        // 로컬 플레이어가 확정한 직업의 카메라 크기 반영
        float overrideSize = this.player != null ? this.player.SelectedStartingAugment.CameraSizeOverride : 0f;
        float cameraSize = overrideSize > 0f ? overrideSize : DefaultCameraSize;

        if (this.roomCamera.orthographicSize != cameraSize)
        {
            this.roomCamera.orthographicSize = cameraSize;
        }

        // 같은 프레임에 보간된 캐릭터 좌표로 카메라 XY를 맞추고 깊이 유지
        Vector3 targetPosition = this.target.transform.position;
        // 게임 맵 끝에서는 바깥 빈 공간이 보이지 않도록 카메라 중심 제한
        GamePlayMap map = this.session.CurrentMap;

        if (map != null)
        {
            float horizontalLimit = Mathf.Max(0f, map.HalfSize - cameraSize * this.roomCamera.aspect);
            float verticalLimit = Mathf.Max(0f, map.HalfSize - cameraSize);
            targetPosition.x = Mathf.Clamp(targetPosition.x, -horizontalLimit, horizontalLimit);
            targetPosition.y = Mathf.Clamp(targetPosition.y, -verticalLimit, verticalLimit);
        }

        transform.position = new Vector3(targetPosition.x, targetPosition.y, transform.position.z);
    }
}
