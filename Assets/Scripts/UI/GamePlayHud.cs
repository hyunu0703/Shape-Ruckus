using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// 게임 씬에서 기존 증강 선택창과 부활 대기 숫자 연결
/// </summary>
public sealed class GamePlayHud : MonoBehaviour
{
    // 씬 Canvas와 기존 한글 폰트 및 부활 표시
    [SerializeField] private Canvas canvas;
    [SerializeField] private TMP_FontAsset font;
    [SerializeField] private TMP_Text respawnCountdown;
    private AugmentSelectionView augmentSelection;
    private SharedSession session;
    private PlayerRoomState player;
    private WaitRoomPlayerHealth health;


    // 기존 증강 선택 화면을 게임 Canvas에 연결
    private void Start()
    {
        // 필수 표시 참조 누락 시 불완전한 UI 생성 중단
        if (this.canvas == null || this.font == null || this.respawnCountdown == null)
        {
            Debug.LogError("GamePlayHud의 Canvas, 폰트 또는 부활 숫자 참조 누락", this);
            enabled = false;
            return;
        }

        this.session = SharedSession.Instance;
        this.augmentSelection = new AugmentSelectionView(this.canvas.transform, this, this.font);
    }


    // 로컬 플레이어 확정 후 증강 선택과 부활 숫자 표시
    private void LateUpdate()
    {
        // 씬 전환 완료 전과 연결 종료 후에는 선택 요청 차단
        NetworkRunner runner = this.session != null ? this.session.Runner : null;
        bool isPlaying = runner != null && runner.IsRunning &&
            this.session.CurrentScreen == SharedSession.Screen.Game && !this.session.IsSceneLoading;

        if (isPlaying && this.player == null && runner.TryGetPlayerObject(runner.LocalPlayer, out NetworkObject local))
        {
            this.player = local.GetComponent<PlayerRoomState>();
            this.health = local.GetComponent<WaitRoomPlayerHealth>();
        }

        // 기존 선택창의 중복 연결 방지를 재사용
        this.augmentSelection.Bind(isPlaying ? this.player : null);
        int seconds = isPlaying && this.health != null ? this.health.RespawnSeconds : 0;
        this.respawnCountdown.gameObject.SetActive(seconds > 0);

        if (seconds > 0)
        {
            this.respawnCountdown.SetText("{0:0}", seconds);
        }
    }


    // 씬 종료 시 증강 상태 이벤트 구독 해제
    private void OnDestroy()
    {
        // 초기화 실패와 씬 종료 경로 모두에서 선택창 연결 정리
        this.augmentSelection?.Bind(null);
    }
}
