using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

/// <summary>
/// 캐릭터 정보 화면의 해상도별 카드 배치와 메뉴 입력 전환
/// </summary>
public sealed class CharacterInfoPanel : MonoBehaviour
{
    // MainMenu 입력 차단과 닫기 후 선택 복원
    [SerializeField] private CanvasGroup menuInput;
    [SerializeField] private Button openButton;
    [SerializeField] private Button closeButton;
    private bool wasMenuInteractable;
    private bool didMenuBlockRaycasts;
    private bool isReady;

    // 참고 이미지의 치수를 기준으로 배치할 제목과 카드
    private const float ReferenceWidth = 1672f;
    private const float ReferenceHeight = 941f;
    private const float HeaderHeight = 109f;
    private const float TitleInset = 46f;
    private const float CloseInset = 33f;
    private const float CloseVerticalOffset = 2f;
    private const float CardWidth = 530f;
    private const float CardHeight = 768f;
    private const float CardGap = 17f;
    private const int CardCount = 3;
    [SerializeField] private RectTransform header;
    [SerializeField] private RectTransform title;
    [SerializeField] private RectTransform closeControl;
    [SerializeField] private GridLayoutGroup cardGrid;
    [SerializeField] private RectTransform[] cardArtwork;
    private RectTransform panel;
    private RectTransform cardArea;


    // 화면 배치와 메뉴 전환의 필수 참조 확인
    private void Awake()
    {
        // 씬의 버튼 및 프리팹의 화면 구성 연결 확인
        this.panel = transform as RectTransform;
        this.isReady = this.panel != null && this.menuInput != null && this.openButton != null &&
            this.closeButton != null && this.header != null && this.title != null && this.closeControl != null &&
            this.cardGrid != null && this.cardArtwork != null && this.cardArtwork.Length == CardCount;

        if (this.isReady)
        {
            this.cardArea = this.cardGrid.GetComponent<RectTransform>();

            foreach (RectTransform artwork in this.cardArtwork)
            {
                this.isReady &= artwork != null;
            }
        }

        if (!this.isReady)
        {
            Debug.LogError("CharacterInfoPanel의 메뉴 또는 화면 배치 참조 누락", this);
            gameObject.SetActive(false);
        }
    }


    // 화면을 열었을 때 카드 배치와 메뉴 입력 전환
    private void OnEnable()
    {
        // 배경 메뉴의 입력 설정 보존 후 닫기 버튼으로 선택 이동
        this.wasMenuInteractable = this.menuInput.interactable;
        this.didMenuBlockRaycasts = this.menuInput.blocksRaycasts;
        this.menuInput.interactable = false;
        this.menuInput.blocksRaycasts = false;
        UpdateLayout();
        this.closeButton.Select();
    }


    // 화면을 닫았을 때 원래 메뉴 입력과 선택 복원
    private void OnDisable()
    {
        // 초기화 실패나 씬 종료 중 제거된 메뉴 참조 제외
        if (!this.isReady || this.menuInput == null)
        {
            return;
        }

        this.menuInput.interactable = this.wasMenuInteractable;
        this.menuInput.blocksRaycasts = this.didMenuBlockRaycasts;

        if (this.openButton != null && this.openButton.isActiveAndEnabled)
        {
            this.openButton.Select();
        }
    }


    // 해상도가 바뀌면 열린 화면 다시 배치
    private void OnRectTransformDimensionsChange()
    {
        // 초기화 전 알림과 닫힌 화면의 변경 제외
        if (this.isReady && isActiveAndEnabled)
        {
            UpdateLayout();
        }
    }


    // 참고 비율을 유지하며 가로 화면에 세 카드 배치
    private void UpdateLayout()
    {
        // 캔버스가 해상도를 적용하기 전에는 다음 크기 변경에서 갱신
        Vector2 size = this.panel.rect.size;

        if (size.x <= 0f || size.y <= 0f)
        {
            return;
        }

        // 창의 가로와 세로 안에 들어가는 배율로 헤더 조정
        float scale = Mathf.Min(size.x / ReferenceWidth, size.y / ReferenceHeight);
        float headerHeight = HeaderHeight * scale;
        this.header.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, headerHeight);
        this.title.localScale = Vector3.one * scale;
        this.title.anchoredPosition = new Vector2(TitleInset * scale, 0f);
        this.closeControl.localScale = Vector3.one * scale;
        this.closeControl.anchoredPosition = new Vector2(-CloseInset * scale, -CloseVerticalOffset * scale);

        // 헤더 아래 남은 영역을 기준으로 한 줄 배치
        this.cardArea.offsetMax = new Vector2(0f, -headerHeight);
        this.cardGrid.cellSize = new Vector2(CardWidth, CardHeight) * scale;
        this.cardGrid.spacing = new Vector2(CardGap * scale, 0f);

        // 카드 안의 도형과 글자에 동일 배율 적용
        foreach (RectTransform artwork in this.cardArtwork)
        {
            artwork.localScale = Vector3.one * scale;
        }
    }
}
