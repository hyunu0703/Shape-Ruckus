using System;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.UI;

/// <summary>
/// 메인 메뉴의 상점 화면 전환과 캐릭터 및 표정 미리보기
/// </summary>
[RequireComponent(typeof(Canvas))]
public sealed partial class MainMenuShop : MonoBehaviour
{
    // 메인 메뉴와 씬에 배치된 상점의 화면 전환
    [SerializeField] private Button shopButton;
    [SerializeField] private GameObject mainMenu;
    [SerializeField] private GameObject shop;
    [SerializeField] private Button backButton;

    // 현재 계정의 보유 재화 표시
    [SerializeField] private TMP_Text coins;
    [SerializeField] private TMP_Text gems;
    private SharedSession session;

    // 캐릭터 본체와 표정을 합성하는 중앙 미리보기
    [SerializeField] private CharacterCatalog catalog;
    [SerializeField] private Sprite[] characters;
    [SerializeField] private Image previewBody;
    [SerializeField] private Image previewFace;
    private const float TriangleFaceOffset = 21f / 224f;
    private const int TriangleIndex = 0;

    // 캐릭터와 표정 카드의 선택 상태
    [SerializeField] private Button[] characterCards;
    [SerializeField] private Button[] expressionCards;
    private static readonly Color Mint = new Color32(223, 242, 213, 255);
    private static readonly Color Selected = new Color32(255, 224, 143, 255);
    private int characterIndex;
    private int expressionIndex;

    // 표정 가로 진열대와 키 반복 및 휠 버튼 드래그 상태
    [SerializeField] private ScrollRect expressionScroll;
    private const float ExpressionCardStep = 155f;
    private const float KeyRepeatDelay = 0.32f;
    private const float KeyRepeatInterval = 0.12f;
    private Camera inputCamera;
    private int repeatDirection;
    private double nextKeyMoveAt;
    private bool isDraggingExpressions;
    private float lastPointerX;


    // 기존 메뉴의 필수 참조와 현재 계정 세션 연결
    private void Start()
    {
        // 씬과 연결된 아트 및 세션 확인
        this.session = SharedSession.Instance;

        if (this.session == null || !this.session.enabled || transform is not RectTransform ||
            this.mainMenu == null || this.shopButton == null || this.shop == null || this.backButton == null ||
            this.coins == null || this.gems == null || this.previewBody == null || this.previewFace == null ||
            this.expressionScroll == null || this.catalog == null || !this.catalog.isActiveAndEnabled ||
            this.characters == null || this.characters.Length == 0 || Array.Exists(this.characters, sprite => sprite == null) ||
            !HasCards(this.characterCards, this.characters.Length) ||
            !HasCards(this.expressionCards, this.catalog.ExpressionCount) || !PreparePurchases())
        {
            Debug.LogError("MainMenuShop의 메뉴, 계정 세션 또는 상점 UI 참조 누락 또는 카드 개수 불일치", this);
            this.session = null;
            enabled = false;
            return;
        }

        // 에디터에서 켜 둔 상점도 메인 메뉴부터 시작하도록 초기화
        this.shop.SetActive(false);
        ConnectShop();
        ConnectPurchases();
#if UNITY_EDITOR || UNITY_WEBGL
        ConnectPrototypeShop();
#endif
        Subscribe();
    }


    // 상품 개수만큼 카드 버튼이 연결되었는지 확인
    private static bool HasCards(Button[] cards, int count)
    {
        // 선택 색상을 적용할 카드 배경 이미지까지 검사
        return count > 0 && cards != null && cards.Length == count &&
            !Array.Exists(cards, card => card == null || card.image == null);
    }


    // 씬에 배치된 상점의 버튼 입력과 최초 미리보기 연결
    private void ConnectShop()
    {
        // 휠 버튼 드래그 좌표 변환에 사용할 캔버스 카메라 확보
        this.inputCamera = GetComponent<Canvas>().worldCamera;
        this.backButton.onClick.AddListener(Close);

        // 카드 배열 순서를 캐릭터와 표정 번호로 전달
        for (int index = 0; index < this.characterCards.Length; index++)
        {
            int choice = index;
            this.characterCards[index].onClick.AddListener(() => SelectPreview(choice, false));
        }

        for (int index = 0; index < this.expressionCards.Length; index++)
        {
            int choice = index;
            this.expressionCards[index].onClick.AddListener(() => SelectPreview(choice, true));
        }

        RenderPreview();
    }


    // 재활성화 시 기존 세션의 입력 및 갱신 연결 복원
    private void OnEnable()
    {
        // 첫 실행의 참조 확인은 Start에서 처리
        if (this.session != null)
        {
            Subscribe();
        }
    }


    // 상점 연결 해제와 메뉴 복원
    private void OnDisable()
    {
        // 초기화가 끝난 참조만 연결 해제
        if (this.session != null)
        {
            this.session.Changed -= RenderAccount;
        }

        if (this.shopButton != null)
        {
            this.shopButton.onClick.RemoveListener(Open);
        }

        if (this.shop != null && this.shop.activeSelf)
        {
            Close();
        }
    }


    // 상점 진입 버튼과 계정 변경 구독
    private void Subscribe()
    {
        // 메뉴 버튼 상태를 세션의 현재 상태와 동기화
        this.shopButton.onClick.AddListener(Open);
        this.session.Changed += RenderAccount;
        RenderAccount();
    }


    // 같은 씬에서 메인 메뉴를 상점으로 전환
    private void Open()
    {
        // 매칭 및 씬 작업 중에는 화면 전환 차단
        if (!this.shopButton.interactable || this.session.IsQuickMatching || this.session.IsBusy)
        {
            return;
        }

        // 메인 메뉴의 포인터 입력과 도감 단축키를 함께 중단
        this.mainMenu.SetActive(false);
        this.shop.SetActive(true);
        this.purchaseStatus.text = "가격 버튼을 누르면 바로 구매합니다.";
        RenderAccount();

        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(this.backButton.gameObject);
        }
    }


    // 상점을 닫고 원래 메뉴와 열기 버튼으로 복귀
    private void Close()
    {
        // 확인되지 않은 상점 미리보기는 계정과 도감에 기록하지 않고 복귀
        this.isDraggingExpressions = false;
        this.repeatDirection = 0;
        this.shop.SetActive(false);

        if (this.mainMenu != null)
        {
            this.mainMenu.SetActive(true);
        }

        if (this.shopButton != null && this.shopButton.gameObject.activeInHierarchy && EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(this.shopButton.gameObject);
        }
    }


    // 상점이 열린 동안 표정 목록의 키보드와 휠 버튼 입력 처리
    private void Update()
    {
        // 닫힌 상점에서는 메인 메뉴 도감의 단축키에 개입하지 않도록 중단
        if (!this.shop.activeSelf
#if UNITY_EDITOR || UNITY_WEBGL
            || (this.prototypeDialog != null && this.prototypeDialog.activeSelf)
#endif
           )
        {
            return;
        }

        MoveExpressionsWithMouse();

        // 드래그와 키 입력이 동시에 목록을 이동하지 않도록 제어
        if (this.isDraggingExpressions || Keyboard.current is not Keyboard keyboard)
        {
            this.repeatDirection = 0;
            return;
        }

        bool moveLeft = keyboard.aKey.isPressed || keyboard.aKey.wasPressedThisFrame;
        bool moveRight = keyboard.dKey.isPressed || keyboard.dKey.wasPressedThisFrame;

        if (moveLeft == moveRight)
        {
            this.repeatDirection = 0;
            return;
        }

        // 키를 누른 즉시 한 장 이동하고 유지하는 동안 같은 간격으로 반복
        int direction = moveLeft ? -1 : 1;
        bool isNewDirection = direction != this.repeatDirection;
        double now = Time.unscaledTimeAsDouble;

        if (isNewDirection || now >= this.nextKeyMoveAt)
        {
            this.repeatDirection = direction;
            this.nextKeyMoveAt = now + (isNewDirection ? KeyRepeatDelay : KeyRepeatInterval);
            MoveExpressionScroll(direction * ExpressionCardStep);
        }
    }


    // 휠 버튼을 누른 상태의 좌우 드래그로 표정 목록 이동
    private void MoveExpressionsWithMouse()
    {
        // 진열대에서 누르기 시작한 드래그만 활성화하고 놓으면 종료
        if (Mouse.current is not Mouse mouse || !mouse.middleButton.isPressed)
        {
            this.isDraggingExpressions = false;
            return;
        }

        Vector2 position = mouse.position.ReadValue();
        var viewport = this.expressionScroll.viewport;

        if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(viewport, position, this.inputCamera, out Vector2 local))
        {
            return;
        }

        if (mouse.middleButton.wasPressedThisFrame)
        {
            this.isDraggingExpressions = viewport.rect.Contains(local);
            this.lastPointerX = local.x;
        }

        // 포인터가 진열대를 벗어나더라도 버튼을 놓기 전까지 이동 유지
        if (this.isDraggingExpressions)
        {
            MoveExpressionScroll(this.lastPointerX - local.x);
            this.lastPointerX = local.x;
        }
    }


    // 좌우 입력을 진열대 범위로 제한해 목록 이동
    private void MoveExpressionScroll(float distance)
    {
        // 캔버스 배율과 무관한 로컬 좌표를 스크롤 비율로 변환
        float range = this.expressionScroll.content.rect.width - this.expressionScroll.viewport.rect.width;

        if (range > 0f && !Mathf.Approximately(distance, 0f))
        {
            this.expressionScroll.StopMovement();
            this.expressionScroll.horizontalNormalizedPosition =
                Mathf.Clamp01(this.expressionScroll.horizontalNormalizedPosition + distance / range);
        }
    }


    // 계정의 실제 잔액과 보유 상품 및 상점 진입 상태 표시
    private void RenderAccount()
    {
        // 메인 메뉴의 잔액과 같은 인증 세션을 원본으로 사용
        this.shopButton.interactable = !this.session.IsQuickMatching && !this.session.IsBusy;

        if (this.shop.activeSelf)
        {
            this.coins.text = this.session.Auth.Coins?.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
            this.gems.text = this.session.Auth.Gems?.ToString("N0", CultureInfo.InvariantCulture) ?? "—";
            RenderPurchases();
        }
    }


    // 클릭한 상품을 현재 미리보기 조합에 반영
    private void SelectPreview(int index, bool isExpression)
    {
        // 캐릭터와 표정의 별도 선택 유지
        if (isExpression)
        {
            this.expressionIndex = index;
        }
        else
        {
            this.characterIndex = index;
        }

        RenderPreview();
    }


    // 도감과 동일한 표정 위치 비율로 중앙 아트 및 선택 색상 갱신
    private void RenderPreview()
    {
        // 도형 본체와 투명한 표정 레이어를 합성
        this.previewBody.sprite = this.characters[this.characterIndex];
        this.previewFace.sprite = this.catalog.GetExpressionSprite(this.expressionIndex);
        Vector2 faceOffset = this.characterIndex == TriangleIndex ? Vector2.down * TriangleFaceOffset : Vector2.zero;
        this.previewFace.rectTransform.anchorMin = faceOffset;
        this.previewFace.rectTransform.anchorMax = Vector2.one + faceOffset;
        Highlight(this.characterCards, this.characterIndex);
        Highlight(this.expressionCards, this.expressionIndex);
    }


    // 포인터 위치와 독립적으로 현재 미리보기 카드 표시
    private static void Highlight(Button[] cards, int activeIndex)
    {
        // 카드 색상 변경 시 아트에 포함된 하단 명암도 같은 비율로 갱신
        for (int index = 0; index < cards.Length; index++)
        {
            cards[index].image.color = index == activeIndex ? Selected : Mint;
        }
    }
}
