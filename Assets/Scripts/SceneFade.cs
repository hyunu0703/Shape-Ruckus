using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.SceneManagement;

/// <summary>
/// 씬 로딩 전후에 같은 검은 오버레이를 유지하는 전환 연출
/// </summary>
public sealed class SceneFade : MonoBehaviour
{
    // 화면을 덮고 다시 드러내는 시간
    [SerializeField] private CanvasGroup overlay;
    [Min(0f)]
    [SerializeField] private float fadeOutDuration = 0.2f;
    [Min(0f)]
    [SerializeField] private float fadeInDuration = 0.2f;

    // 전환 실패 시 오버레이를 되돌릴 원래 씬
    private Scene sourceScene;
    private bool isCovering;


    // 씬 로딩 전에 오버레이 참조와 배치 확인
    private void Awake()
    {
        // 씬을 넘겨 유지할 수 있는 루트 Canvas와 필수 참조 확인
        if (this.overlay == null || transform.parent != null)
        {
            Debug.LogError("SceneFade에 루트 Canvas와 CanvasGroup 참조 필요", this);
            enabled = false;
        }
    }


    // 화면을 검게 덮고 로딩 중에도 오버레이 유지
    public async Task CoverAsync()
    {
        // 누락된 연출 설정에서 오버레이 접근 차단
        if (!isActiveAndEnabled)
        {
            return;
        }

        // 페이드 시작부터 새 씬을 드러낼 때까지 화면 뒤쪽 클릭 차단
        this.sourceScene = gameObject.scene;
        this.isCovering = true;
        DontDestroyOnLoad(gameObject);
        this.overlay.blocksRaycasts = true;
        await FadeAsync(1f, this.fadeOutDuration);
    }


    // 화면을 드러낸 뒤 오버레이 수명 정리
    public async Task RevealAsync()
    {
        // 덮기 연출을 시작하지 않았으면 씬과 입력 상태 유지
        if (!this.isCovering)
        {
            return;
        }

        await FadeAsync(0f, this.fadeInDuration);

        if (this == null)
        {
            return;
        }

        this.overlay.blocksRaycasts = false;
        this.isCovering = false;

        // 로드 실패나 취소 시 원래 씬에서 다시 사용하고 로드 성공 시 제거
        if (this.sourceScene.isLoaded)
        {
            SceneManager.MoveGameObjectToScene(gameObject, this.sourceScene);
            this.sourceScene = default;
        }
        else
        {
            Destroy(gameObject);
        }
    }


    // 시간 배율에 영향을 받지 않는 전체 화면 투명도 전환
    private async Task FadeAsync(float targetAlpha, float duration)
    {
        // 현재 투명도에서 목적지까지 부드러운 가속과 감속 적용
        float fromAlpha = this.overlay.alpha;

        for (float elapsed = 0f; this != null && elapsed < duration; elapsed += Time.unscaledDeltaTime)
        {
            this.overlay.alpha = Mathf.SmoothStep(fromAlpha, targetAlpha, elapsed / duration);
            await Awaitable.NextFrameAsync();
        }

        // 씬 종료 중 파괴된 오버레이 접근 차단
        if (this != null)
        {
            this.overlay.alpha = targetAlpha;
        }
    }
}
