using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem.EnhancedTouch;
using UnityEngine.UI;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

/// <summary>
/// 모바일 대기실 조이스틱과 공격 버튼의 표시 및 멀티터치 처리
/// </summary>
[DefaultExecutionOrder(-50)]
public sealed class WaitRoomTouchControls : MonoBehaviour
{
#if UNITY_WEBGL && !UNITY_EDITOR
    // WebGL 템플릿의 모바일 판별과 브라우저 방향 조회
    [DllImport("__Internal")] private static extern int SRUsesTouchControls();
    [DllImport("__Internal")] private static extern int SRShowsLandscapeGame();
#endif

    // 로컬 이동과 공격 요청 수신 대상
    private WaitRoomPlayerMovement movement;
    private WaitRoomPlayerShooting shooting;

    // 1280×720 기준 하단 조작 영역과 캔버스 단위 입력 거리
    private const float StickSize = 168f;
    private const float HandleSize = 66f;
    private const float AttackSize = 129f;
    private const float AttackVisualSize = 111f;
    private const float CrosshairSize = 42f;
    private const float CrosshairWidth = 4.5f;
    private const float ScreenMargin = 37.5f;
    private const float StickRadius = 57f;
    private const float StickDeadZone = 7.5f;
    private const float AimDragThreshold = 15f;
    private const float AttackHighlightSpeed = 16f;
    private const float PressedAttackScale = 1.10f;
    private const int OverlaySortingOrder = 90;
    private const int CircleResolution = 64;
    private static readonly Vector2 CanvasResolution = new Vector2(1280f, 720f);
    private static readonly Color StickColor = new Color32(42, 54, 75, 150);
    private static readonly Color AttackIdleColor = new Color32(112, 50, 65, 210);
    private static readonly Color AttackActiveColor = new Color32(224, 101, 117, 244);
    private GameObject overlay;
    private RectTransform stickArea;
    private RectTransform stickKnob;
    private RectTransform attackArea;
    private Image attackVisual;
    private Texture2D circleTexture;
    private Sprite circleSprite;

    // 손가락별 점유 상태와 공격 드래그 기록
    private Finger moveFinger;
    private Finger attackFinger;
    private Vector2 attackStart;
    private bool hasDraggedAttack;
    private Vector2 moveDirection;
    private Vector2 lastAim = Vector2.right;
    private Vector2Int inputSize;

    internal Vector2 AimPreviewDirection => isActiveAndEnabled && this.attackFinger != null
        ? this.lastAim
        : Vector2.zero;

    internal static bool IsMobileWebGL
    {
        get
        {
#if UNITY_WEBGL && !UNITY_EDITOR
            return SRUsesTouchControls() != 0;
#else
            return false;
#endif
        }
    }


    // 로컬 캐릭터의 입력 수신 대상 연결과 화면 UI 생성
    internal void Initialize(WaitRoomPlayerShooting owner, WaitRoomPlayerMovement playerMovement)
    {
        // 방 이동과 공격에 필요한 로컬 참조 확인
        if (owner == null || playerMovement == null)
        {
            Debug.LogError("WaitRoomTouchControls의 이동 또는 공격 참조 누락", this);
            enabled = false;
            return;
        }

        this.shooting = owner;
        this.movement = playerMovement;
        BuildOverlay();
    }


    // 로컬 조작 수명 동안 Input System의 터치 기록 활성화
    private void OnEnable()
    {
        // 짧은 탭과 여러 손가락의 단계별 입력 보관
        EnhancedTouchSupport.Enable();
    }


    // 비활성화 시 터치 기록과 현재 입력 복구
    private void OnDisable()
    {
        // 손가락을 놓지 않고 화면을 떠난 경우 조작 해제
        EnhancedTouchSupport.Disable();
        ResetGestures();

        if (this.overlay != null)
        {
            ResetAttackFeedback();
            this.overlay.SetActive(false);
        }
    }


    // 브라우저 표시 상태를 확인하고 손가락별 조작 및 효과 갱신
    private void Update()
    {
        // 세로 안내와 다른 화면에서는 조작 영역 및 예약 입력 제거
        bool canUseControls = this.shooting != null && this.shooting.CanAim;
#if UNITY_WEBGL && !UNITY_EDITOR
        canUseControls = canUseControls && SRShowsLandscapeGame() != 0;
#endif

        if (this.overlay.activeSelf != canUseControls)
        {
            this.overlay.SetActive(canUseControls);
        }

        if (!canUseControls)
        {
            ResetGestures();
            return;
        }

        // 화면 크기 전환 전에 시작된 제스처 취소
        var size = new Vector2Int(Screen.width, Screen.height);

        if (this.inputSize != size)
        {
            this.inputSize = size;
            ResetGestures();
            ResetAttackFeedback();
        }

        // 기존 손가락의 이동을 반영한 뒤 새 터치의 버튼 점유 결정
        bool moveSeen = false;
        bool attackSeen = false;

        foreach (Touch touch in Touch.activeTouches)
        {
            if (touch.phase == TouchPhase.Began)
            {
                BeginGesture(touch);
            }

            if (touch.finger == this.moveFinger)
            {
                moveSeen = true;
                UpdateStick(touch);
            }

            if (touch.finger == this.attackFinger)
            {
                attackSeen = true;
                UpdateAttack(touch);
            }
        }

        // 브라우저가 종료 이벤트 없이 손가락을 제거한 경우 입력 초기화
        if (!moveSeen)
        {
            ResetStick();
        }

        if (!attackSeen)
        {
            this.attackFinger = null;
        }

        this.movement.SetTouchMoveInput(this.moveDirection);

        // 터치가 버튼에 닿으면 색과 크기가 바뀌는 하이라이트 연출
        bool isPressed = this.attackFinger != null;
        float blend = 1f - Mathf.Exp(-AttackHighlightSpeed * Time.unscaledDeltaTime);
        this.attackVisual.color = Color.Lerp(this.attackVisual.color, isPressed ? AttackActiveColor : AttackIdleColor, blend);
        RectTransform visual = this.attackVisual.rectTransform;
        visual.localScale = Vector3.Lerp(visual.localScale, Vector3.one * (isPressed ? PressedAttackScale : 1f), blend);
    }


    // 터치 시작 위치에 따라 조이스틱 또는 공격 버튼 점유
    private void BeginGesture(Touch touch)
    {
        // 방 메뉴 위에서 시작한 제스처는 기존 uGUI가 처리
        Vector2 position = touch.screenPosition;
        bool canMove = this.moveFinger == null &&
            RectTransformUtility.RectangleContainsScreenPoint(this.stickArea, position);
        bool canAttack = this.attackFinger == null &&
            RectTransformUtility.RectangleContainsScreenPoint(this.attackArea, position);

        if ((!canMove && !canAttack) || this.shooting.IsOverUi(position))
        {
            return;
        }

        if (canMove)
        {
            this.moveFinger = touch.finger;
        }
        else
        {
            // 드래그 변위를 캔버스 단위로 비교할 시작 위치 보관
            this.attackFinger = touch.finger;
            this.hasDraggedAttack = false;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(this.attackArea, position, null, out this.attackStart);
        }
    }


    // 왼쪽 손가락의 이동을 조이스틱 방향과 표시 위치에 반영
    private void UpdateStick(Touch touch)
    {
        // 종료된 손가락의 이동 방향 제거
        if (touch.phase is TouchPhase.Ended or TouchPhase.Canceled)
        {
            ResetStick();
            return;
        }

        // 중앙 부근의 흔들림을 제외하고 조이스틱 최대 변위 제한
        RectTransformUtility.ScreenPointToLocalPointInRectangle(this.stickArea, touch.screenPosition, null, out Vector2 offset);
        Vector2 clampedOffset = Vector2.ClampMagnitude(offset, StickRadius);
        this.stickKnob.anchoredPosition = clampedOffset;
        this.moveDirection = clampedOffset.sqrMagnitude > StickDeadZone * StickDeadZone
            ? clampedOffset / StickRadius
            : Vector2.zero;
    }


    // 오른쪽 손가락의 드래그로 조준하고 터치 종료 시 발사 요청
    private void UpdateAttack(Touch touch)
    {
        // 취소된 터치는 공격으로 전달하지 않음
        if (touch.phase == TouchPhase.Canceled)
        {
            this.attackFinger = null;
            return;
        }

        // 탭과 조준 드래그를 구분하고 마지막 유효 방향 보관
        RectTransformUtility.ScreenPointToLocalPointInRectangle(this.attackArea, touch.screenPosition, null, out Vector2 localPoint);
        Vector2 aimOffset = localPoint - this.attackStart;

        bool isOutsideStart = aimOffset.sqrMagnitude >= AimDragThreshold * AimDragThreshold;

        if (isOutsideStart)
        {
            this.lastAim = aimOffset.normalized;
            this.hasDraggedAttack = true;
        }

        if (touch.phase != TouchPhase.Ended)
        {
            return;
        }

        // 조준선을 닫고 시작 영역으로 돌아온 드래그의 발사 취소
        this.attackFinger = null;

        if (this.hasDraggedAttack && !isOutsideStart)
        {
            return;
        }

        // 유효한 드래그 방향 또는 탭으로 찾은 적 방향만 발사에 전달
        Vector2 shotDirection = this.hasDraggedAttack ? this.lastAim : this.shooting.FindTouchAutoAimDirection();

        if (shotDirection != Vector2.zero)
        {
            this.lastAim = shotDirection;
            this.shooting.RequestTouchShot(shotDirection);
        }
    }


    // 조이스틱 방향과 손잡이 위치 초기화
    private void ResetStick()
    {
        // 손가락 점유와 다음 이동에 전달할 값 제거
        this.moveFinger = null;
        this.moveDirection = Vector2.zero;

        if (this.stickKnob != null)
        {
            this.stickKnob.anchoredPosition = Vector2.zero;
        }
    }


    // 좌우 손가락 상태와 이동 수신값 초기화
    private void ResetGestures()
    {
        // 남은 조준 표시 및 이동 입력 제거
        ResetStick();
        this.attackFinger = null;

        if (this.movement != null)
        {
            this.movement.SetTouchMoveInput(Vector2.zero);
        }
    }


    // 버튼 표시를 기본 크기와 색으로 복구
    private void ResetAttackFeedback()
    {
        // 터치 좌표 초기화와 함께 이전 하이라이트 제거
        this.attackVisual.color = AttackIdleColor;
        this.attackVisual.rectTransform.localScale = Vector3.one;
    }


    // 화면 양쪽 하단에 조이스틱과 공격 버튼의 HUD 구성
    private void BuildOverlay()
    {
        // 플레이어의 수명에 UI를 맞추고 기존 대기실 메뉴보다 아래에 표시
        this.overlay = new GameObject("Mobile Controls", typeof(RectTransform), typeof(Canvas), typeof(CanvasScaler));
        DontDestroyOnLoad(this.overlay);
        var canvas = this.overlay.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        canvas.sortingOrder = OverlaySortingOrder;
        var scaler = this.overlay.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = CanvasResolution;
        scaler.matchWidthOrHeight = 0.5f;
        RectTransform root = (RectTransform)this.overlay.transform;

        // 동일한 원형 스프라이트로 배경과 손잡이 및 공격 버튼 표현
        CreateCircleSprite();
        this.stickArea = AddImage(root, "Movement Stick", StickColor, new Vector2(0f, 0f),
            Vector2.one * (ScreenMargin + StickSize * 0.5f), Vector2.one * StickSize, this.circleSprite).rectTransform;
        this.stickKnob = AddImage(this.stickArea, "Handle", new Color32(210, 225, 243, 186), new Vector2(0.5f, 0.5f),
            Vector2.zero, Vector2.one * HandleSize, this.circleSprite).rectTransform;
        this.attackArea = AddImage(root, "Attack Button", new Color32(33, 25, 40, 198), new Vector2(1f, 0f),
            new Vector2(-1f, 1f) * (ScreenMargin + AttackSize * 0.5f), Vector2.one * AttackSize, this.circleSprite).rectTransform;
        var center = new Vector2(0.5f, 0.5f);
        this.attackVisual = AddImage(this.attackArea, "Highlight", AttackIdleColor, center, Vector2.zero,
            Vector2.one * AttackVisualSize, this.circleSprite);
        AddImage(this.attackVisual.rectTransform, "Aim Horizontal", Color.white, center, Vector2.zero,
            new Vector2(CrosshairSize, CrosshairWidth), null);
        AddImage(this.attackVisual.rectTransform, "Aim Vertical", Color.white, center, Vector2.zero,
            new Vector2(CrosshairWidth, CrosshairSize), null);
        this.overlay.SetActive(false);
    }


    // 조작 UI의 공통 이미지와 앵커 생성
    private static Image AddImage(RectTransform parent, string objectName, Color color, Vector2 anchor,
        Vector2 position, Vector2 size, Sprite sprite)
    {
        // 터치 입력 처리는 화면 영역 검사에 위임
        var child = new GameObject(objectName, typeof(RectTransform), typeof(Image));
        var rect = (RectTransform)child.transform;
        rect.SetParent(parent, false);
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        var image = child.GetComponent<Image>();
        image.color = color;
        image.sprite = sprite;
        image.raycastTarget = false;
        return image;
    }


    // 원형 HUD에 사용할 투명 가장자리 스프라이트 생성
    private void CreateCircleSprite()
    {
        // 모든 조작 이미지가 공유하는 원형 알파 채널 계산
        this.circleTexture = new Texture2D(CircleResolution, CircleResolution, TextureFormat.RGBA32, false);
        this.circleTexture.wrapMode = TextureWrapMode.Clamp;
        var pixels = new Color32[CircleResolution * CircleResolution];
        float radius = CircleResolution * 0.5f;

        for (int y = 0; y < CircleResolution; y++)
        {
            for (int x = 0; x < CircleResolution; x++)
            {
                float distance = new Vector2(x + 0.5f - radius, y + 0.5f - radius).magnitude;
                byte alpha = (byte)(Mathf.Clamp01(radius - distance) * byte.MaxValue);
                pixels[y * CircleResolution + x] = new Color32(255, 255, 255, alpha);
            }
        }

        this.circleTexture.SetPixels32(pixels);
        this.circleTexture.Apply(false, true);
        this.circleSprite = Sprite.Create(this.circleTexture, new Rect(0f, 0f, CircleResolution, CircleResolution),
            new Vector2(0.5f, 0.5f), CircleResolution, 0, SpriteMeshType.FullRect);
    }


    // 로컬 플레이어 삭제 시 화면 UI와 런타임 이미지 정리
    private void OnDestroy()
    {
        // 화면 루트와 공유 스프라이트 수명 종료
        Destroy(this.overlay);
        Destroy(this.circleSprite);
        Destroy(this.circleTexture);
    }
}
