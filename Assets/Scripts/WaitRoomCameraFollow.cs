using Fusion;
using UnityEngine;

/// <summary>
/// WaitRoom 카메라를 현재 클라이언트의 캐릭터에 연결
/// </summary>
public sealed class WaitRoomCameraFollow : MonoBehaviour
{
    // 로컬 플레이어 추적 참조
    private SharedSession session;
    private NetworkObject target;


    // WaitRoom 입장에 사용한 세션 캐시
    private void Start()
    {
        // 대기실을 직접 열면 세션 없이 배치된 카메라 유지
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
                return;
            }
        }

        // 같은 프레임에 보간된 캐릭터 좌표로 카메라 XY를 맞추고 깊이 유지
        Vector3 targetPosition = this.target.transform.position;
        transform.position = new Vector3(targetPosition.x, targetPosition.y, transform.position.z);
    }
}
