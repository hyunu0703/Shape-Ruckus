using UnityEngine;

/// <summary>
/// 명중 시 캐릭터와 경험치 박스의 몸체 변형과 짧은 섬광 및 파편과 타격음 표시
/// </summary>
[DefaultExecutionOrder(10)]
public sealed class WaitRoomHitFeedback : MonoBehaviour
{
    // 캐릭터 또는 경험치 박스 중 하나의 피격 통지와 외형 및 재사용할 연출 에셋
    [SerializeField] private WaitRoomPlayerHealth health;
    [SerializeField] private ExperienceBox experienceBox;
    [SerializeField] private SpriteRenderer appearance;
    [SerializeField] private Transform expressionPivot;
    [SerializeField] private Sprite impactSprite;
    [SerializeField] private AudioClip impactClip;

    // 명중 연출 시간과 파편 수 및 크기
    private const float BodyDuration = 0.14f;
    private const float FlashDuration = 0.075f;
    private const float SparkDuration = 0.18f;
    private const float FlashSize = 0.34f;
    private const float SparkSize = 0.095f;
    private const int SparkCount = 4;
    private static readonly Color SparkColor = new(1f, 0.72f, 0.31f);

    // 로컬 표시 객체와 진행 중인 명중 상태
    private readonly SpriteRenderer[] sparks = new SpriteRenderer[SparkCount];
    private readonly Vector2[] velocities = new Vector2[SparkCount];
    private SpriteRenderer body;
    private SpriteRenderer flash;
    private AudioSource audioSource;
    private Vector3 impactPosition;
    private Vector3 squash;
    private double startedAt;
    private bool playingImpact;
    private bool playingBody;

    // 연결된 피격 대상의 현재 연출 가능 상태
    private bool CanShowFeedback => this.experienceBox != null ? this.experienceBox.IsAvailable : this.health.IsInWaitRoom;


    // 반복 명중에 사용할 표시 객체와 소리 재생기 준비
    private void Awake()
    {
        // 피격 대상이 하나가 아니거나 필수 연출 참조 누락 시 이 컴포넌트만 비활성화
        if ((this.health == null) == (this.experienceBox == null) || this.appearance == null || this.impactSprite == null || this.impactClip == null)
        {
            Debug.LogError("WaitRoomHitFeedback의 명중 연출 참조 누락", this);
            enabled = false;
            return;
        }

        // 루트와 HUD 크기 변경 없이 몸체만 변형할 표시용 복제 준비
        this.body = CreateSprite("Hit Body", this.appearance.sprite, this.appearance.sortingOrder);
        this.body.sharedMaterial = this.appearance.sharedMaterial;
        this.body.sortingLayerID = this.appearance.sortingLayerID;
        this.body.color = this.appearance.color;
        this.body.drawMode = this.appearance.drawMode;

        // 크기를 지정한 도형 몸체의 표시 영역을 복제에도 유지
        if (this.appearance.drawMode != SpriteDrawMode.Simple)
        {
            this.body.size = this.appearance.size;
        }

        this.flash = CreateSprite("Hit Flash", this.impactSprite, 5);

        for (int index = 0; index < this.sparks.Length; index++)
        {
            this.sparks[index] = CreateSprite("Hit Spark", this.impactSprite, 5);
        }

        // 가벼운 피격음을 화면 위치와 관계없이 같은 크기로 재생
        this.audioSource = gameObject.AddComponent<AudioSource>();
        this.audioSource.playOnAwake = false;
        this.audioSource.spatialBlend = 0f;
        this.audioSource.volume = 0.34f;
    }


    // 몸체 모션과 충돌 효과에 공통으로 사용할 명중 통지 구독
    private void OnEnable()
    {
        // 초기화에 성공한 표시만 이벤트 수신
        if (this.body == null)
        {
            return;
        }

        if (this.experienceBox != null)
        {
            this.experienceBox.Impact += PlayImpact;
        }
        else
        {
            this.health.Impact += PlayImpact;
        }
    }


    // 씬 전환과 비활성화 시 표시와 소리 정리
    private void OnDisable()
    {
        // 연출 도중 중단되더라도 원본 몸체의 표시 복구
        if (this.body == null)
        {
            return;
        }

        if (this.experienceBox != null)
        {
            this.experienceBox.Impact -= PlayImpact;
        }
        else
        {
            this.health.Impact -= PlayImpact;
        }

        StopImpact();
        StopBodyReaction();
        this.audioSource.Stop();
    }


    // 명중 지점의 충돌 효과와 몸체 반응을 함께 시작
    private void PlayImpact(Vector2 hitOffset, Vector2 direction)
    {
        // 공통 시작 시각과 명중 좌표 복원 및 탄환 진행축에 맞춘 몸체 변형 준비
        this.impactPosition = transform.position + (Vector3)hitOffset;
        this.startedAt = Time.timeAsDouble;
        this.playingImpact = true;
        this.playingBody = true;
        this.body.sprite = this.appearance.sprite;

        // 증강으로 바뀐 현재 몸 크기를 피격 표시에도 적용
        if (this.appearance.drawMode != SpriteDrawMode.Simple)
        {
            this.body.size = this.appearance.size;
        }

        this.squash = Mathf.Abs(direction.x) >= Mathf.Abs(direction.y)
            ? new Vector3(0.82f, 1.09f, 1f)
            : new Vector3(1.09f, 0.82f, 1f);

        // 진행 방향 부근으로 각도와 속도가 다른 파편 네 개 분산
        for (int index = 0; index < this.sparks.Length; index++)
        {
            Vector2 spray = Quaternion.Euler(0f, 0f, -60f + 40f * index) * (Vector3)direction;
            this.velocities[index] = spray * (1.85f + 0.32f * index);
        }

        // 맵 전체의 박스 파밍 소리가 겹치지 않도록 화면 밖 박스의 타격음만 생략
        if (this.experienceBox != null && !this.appearance.isVisible && !this.body.isVisible)
        {
            return;
        }

        // 빠른 연속 명중은 같은 재생기와 표시 객체 재사용
        this.audioSource.Stop();
        this.audioSource.PlayOneShot(this.impactClip);
    }


    // 명중 후 짧은 시간 동안 화면 연출 진행
    private void LateUpdate()
    {
        // 재생 요청이 없으면 표시 갱신 생략
        if (!this.playingImpact && !this.playingBody)
        {
            return;
        }

        if (!CanShowFeedback)
        {
            StopImpact();
            StopBodyReaction();
            return;
        }

        // 공통 명중 시점부터 몸체와 충돌 효과를 각각 갱신
        float elapsed = (float)(Time.timeAsDouble - this.startedAt);

        if (this.playingBody)
        {
            UpdateBodyReaction(elapsed);
        }

        if (this.playingImpact)
        {
            UpdateImpact(elapsed);
        }
    }


    // 일정 시간이 지나면 몸체만 원상 복구
    private void UpdateBodyReaction(float elapsed)
    {
        // 피격 모션 종료 시 원본 몸체 표시 복구
        if (elapsed >= BodyDuration)
        {
            StopBodyReaction();
            return;
        }

        // 몸체 복제만 눌렀다가 복원하고 원본 피격 범위 유지
        float bodyProgress = Mathf.Clamp01(elapsed / BodyDuration);
        bool showBody = this.appearance.enabled;
        this.appearance.forceRenderingOff = showBody;
        this.body.enabled = showBody;
        this.body.transform.localScale = Vector3.Lerp(this.squash, Vector3.one, Mathf.SmoothStep(0f, 1f, bodyProgress));

        // 표정이 있는 캐릭터만 몸체와 같은 비율로 변형
        if (this.expressionPivot != null)
        {
            this.expressionPivot.localScale = this.body.transform.localScale;
        }
    }


    // 충돌 지점의 섬광과 파편만 갱신
    private void UpdateImpact(float elapsed)
    {
        // 연출 시간이 끝나면 명중 표시 객체만 숨김
        if (elapsed >= SparkDuration)
        {
            StopImpact();
            return;
        }

        // 흰색 섬광이 줄어드는 동안 따뜻한 색 파편을 바깥으로 이동
        float flashProgress = Mathf.Clamp01(elapsed / FlashDuration);
        this.flash.enabled = flashProgress < 1f;
        this.flash.color = new Color(1f, 0.98f, 0.87f, 1f - flashProgress);
        this.flash.transform.SetPositionAndRotation(this.impactPosition, Quaternion.Euler(0f, 0f, 45f));
        this.flash.transform.localScale = Vector3.one * (FlashSize * (1f - flashProgress));

        float sparkProgress = elapsed / SparkDuration;

        for (int index = 0; index < this.sparks.Length; index++)
        {
            SpriteRenderer spark = this.sparks[index];
            Vector2 velocity = this.velocities[index];
            var color = SparkColor;
            color.a = 1f - sparkProgress;
            spark.color = color;
            spark.enabled = true;
            spark.transform.SetPositionAndRotation(this.impactPosition + (Vector3)(velocity * elapsed),
                Quaternion.Euler(0f, 0f, Mathf.Atan2(velocity.y, velocity.x) * Mathf.Rad2Deg));
            float size = SparkSize * (1f - sparkProgress * 0.6f);
            spark.transform.localScale = new Vector3(size, size * 0.43f, 1f);
        }
    }


    // 몸체 반응 종료 후 원본 표시
    private void StopBodyReaction()
    {
        // 원본 스프라이트 표시를 복구하고 변형 복제 숨김
        this.playingBody = false;
        this.appearance.forceRenderingOff = false;
        this.body.enabled = false;

        if (this.expressionPivot != null)
        {
            this.expressionPivot.localScale = Vector3.one;
        }
    }


    // 명중 연출 종료 후 섬광과 파편 숨김
    private void StopImpact()
    {
        // 다음 명중까지 충돌 표시 객체 재생 중단
        this.playingImpact = false;
        this.flash.enabled = false;

        foreach (SpriteRenderer spark in this.sparks)
        {
            spark.enabled = false;
        }
    }


    // 월드 공간 연출용 스프라이트 생성
    private SpriteRenderer CreateSprite(string partName, Sprite sprite, int order)
    {
        // 본체와 같은 머티리얼을 사용하고 처음에는 화면에서 숨김
        var part = new GameObject(partName);
        part.transform.SetParent(transform, false);
        var renderer = part.AddComponent<SpriteRenderer>();
        renderer.sprite = sprite;
        renderer.sharedMaterial = this.appearance.sharedMaterial;
        renderer.sortingOrder = order;
        renderer.enabled = false;
        return renderer;
    }
}
