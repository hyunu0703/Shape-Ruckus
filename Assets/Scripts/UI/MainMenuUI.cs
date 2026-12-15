using System.Collections;
using System.Globalization;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 메인 메뉴의 계정 정보와 실시간 매칭 상태 표시
/// </summary>
public sealed class MainMenuUI : MonoBehaviour
{
    // 계정 정보 라벨과 갱신에 사용할 기존 세션
    private const string MissingValue = "—";
    [SerializeField] private TMP_Text nicknameLabel;
    [SerializeField] private TMP_Text coinLabel;
    [SerializeField] private TMP_Text gemLabel;
    private SharedSession session;

    // 매칭 입력과 상태 표시 참조
    private const int SecondsPerMinute = 60;
    [SerializeField] private Button matchingButton;
    [SerializeField] private TMP_Text matchingButtonLabel;
    [SerializeField] private GameObject matchingPanel;
    [SerializeField] private GameObject matchingDetails;
    [SerializeField] private TMP_Text matchingStatusLabel;
    [SerializeField] private TMP_Text matchingCountLabel;
    [SerializeField] private TMP_Text matchingElapsedLabel;
    private int? renderedCount;
    private int renderedSeconds = -1;
    private string renderedStatus;

    // 도형 미선택 상태의 매칭 차단과 안내 문구
    private const float SelectionNoticeDuration = 2f;
    [SerializeField] private CharacterCatalog catalog;
    [SerializeField] private GameObject selectionNotice;
    private Coroutine selectionNoticeRoutine;


    // 계정 정보 라벨의 필수 참조 확인
    private void Awake()
    {
        // 필수 라벨과 매칭 버튼 연결 검사
        if (this.nicknameLabel == null || this.coinLabel == null || this.gemLabel == null ||
            this.matchingButton == null || this.matchingButtonLabel == null || this.matchingPanel == null ||
            this.matchingDetails == null || this.matchingStatusLabel == null ||
            this.matchingCountLabel == null || this.matchingElapsedLabel == null ||
            this.catalog == null || this.selectionNotice == null)
        {
            Debug.LogError("MainMenuUI의 계정 정보 또는 매칭 UI 참조 누락", this);
            enabled = false;
            return;
        }

        // 시작과 취소 입력을 버튼 연출 완료 전 전달
        if (this.matchingButton is PressFeedbackButton feedbackButton)
        {
            feedbackButton.InvokeImmediately = true;
        }
    }


    // 세션 초기화 이후 현재 계정과 매칭 상태 표시 연결
    private void Start()
    {
        // Start에서 넘어온 세션과 씬 직접 실행 시 생성된 세션을 같은 경로로 조회
        this.session = SharedSession.Instance;

        if (this.session == null || !this.session.enabled)
        {
            Debug.LogError("MainMenu 씬의 활성 SharedSession 누락", this);
            enabled = false;
            return;
        }

        // 씬 전환 중 도착한 잔액도 첫 표시에서 사용
        Subscribe();
    }


    // 메뉴 재활성화 시 계정 정보 변경 구독 복원
    private void OnEnable()
    {
        // 최초 활성화 시 세션 연결은 Start에서 처리
        if (this.session != null)
        {
            Subscribe();
        }
    }


    // 메뉴 비활성화 시 계정 정보 변경 구독 해제
    private void OnDisable()
    {
        // 초기화 이후 연결된 세션의 구독만 해제
        if (this.session != null)
        {
            this.session.Changed -= RenderProfile;
            this.session.Changed -= RenderMatching;
            this.matchingButton.onClick.RemoveListener(OnMatchingClicked);
        }

        // 비활성화로 중단된 안내가 다시 열릴 때 남지 않도록 정리
        if (this.selectionNoticeRoutine != null)
        {
            StopCoroutine(this.selectionNoticeRoutine);
            this.selectionNoticeRoutine = null;
            this.selectionNotice.SetActive(false);
        }
    }


    // 현재 세션을 구독하고 계정 정보 즉시 표시
    private void Subscribe()
    {
        // 씬 진입 전에 확정된 계정 정보도 첫 화면에 반영
        this.session.Changed += RenderProfile;
        this.session.Changed += RenderMatching;
        this.matchingButton.onClick.AddListener(OnMatchingClicked);
        RenderProfile();
        RenderMatching();
    }


    // 버튼에서 매칭 참가 또는 취소 요청 전달
    private async void OnMatchingClicked()
    {
        // 매칭 진행 중인 버튼은 취소 요청으로 처리
        if (this.session.IsQuickMatching)
        {
            this.session.CancelQuickMatch();
            return;
        }

        // 선택한 도형이 없으면 매칭 대신 선택 안내 표시
        if (!this.catalog.HasSelectedCharacter)
        {
            if (this.selectionNoticeRoutine != null)
            {
                StopCoroutine(this.selectionNoticeRoutine);
            }

            this.selectionNoticeRoutine = StartCoroutine(ShowSelectionNotice());
            return;
        }

        await this.session.StartQuickMatchAsync();
    }


    // 도형 선택 안내를 일정 시간 표시
    private IEnumerator ShowSelectionNotice()
    {
        // 반복 입력마다 마지막 입력 기준으로 표시 시간 갱신
        this.selectionNotice.SetActive(true);
        yield return new WaitForSecondsRealtime(SelectionNoticeDuration);
        this.selectionNotice.SetActive(false);
        this.selectionNoticeRoutine = null;
    }


    // 매칭 중에만 실시간 경과 초 갱신
    private void Update()
    {
        // 프레임 사이에 바뀐 초 또는 Fusion 참가자 명단 반영
        if (this.session != null && this.session.IsQuickMatching)
        {
            RenderMatching();
        }
    }


    // 세션 상태와 실제 참가자를 상단 문구 및 버튼에 반영
    private void RenderMatching()
    {
        bool isMatching = this.session.IsQuickMatching;
        int? count = this.session.QuickMatchCount;
        bool canCancel = this.session.CanCancelQuickMatch;
        string status = this.session.QuickMatchNotice;

        if (isMatching)
        {
            status = this.session.IsQuickMatchPreparing ? "게임 준비 중" :
                !canCancel ? "매칭 취소 중" : count.HasValue ? "매칭 중" : "매칭 연결 중";
        }

        // 연결 상태와 패널 표시 변경 반영
        if (status != this.renderedStatus)
        {
            this.renderedStatus = status;
            this.matchingPanel.SetActive(status.Length > 0);
            this.matchingDetails.SetActive(isMatching);
            this.matchingStatusLabel.text = status;
        }

        // 방 참가 확인 전에는 인원 자리만 표시하고 초와 인원을 각각 갱신
        int seconds = isMatching ? this.session.QuickMatchSeconds : -1;

        if (isMatching && (count != this.renderedCount || this.renderedSeconds == -1))
        {
            this.matchingCountLabel.text = count.HasValue ? $"{count}/{SharedSession.MaxPlayers}명" :
                $"{MissingValue}/{SharedSession.MaxPlayers}명";
        }

        if (isMatching && seconds != this.renderedSeconds)
        {
            this.matchingElapsedLabel.text =
                $"<mspace=0.62em>{seconds / SecondsPerMinute:D2}:{seconds % SecondsPerMinute:D2}</mspace>";
        }

        this.renderedCount = count;
        this.renderedSeconds = seconds;

        // 화면 전환 또는 취소 처리 중에는 추가 입력 차단
        this.matchingButton.interactable = isMatching ? canCancel : this.session.CanStartQuickMatch;
        string buttonText = isMatching ? "매칭 취소" : "매칭 시작";

        if (this.matchingButtonLabel.text != buttonText)
        {
            this.matchingButtonLabel.text = buttonText;
        }
    }


    // 인증 세션의 닉네임 및 재화 수량을 라벨에 반영
    private void RenderProfile()
    {
        // 조회 전이나 조회 실패로 잔액을 알 수 없는 경우 자리 표시
        StartAuthSession auth = this.session.Auth;
        this.nicknameLabel.text = this.session.HasNickname ? this.session.Nickname : MissingValue;
        this.coinLabel.text = auth.Coins?.ToString("N0", CultureInfo.InvariantCulture) ?? MissingValue;
        this.gemLabel.text = auth.Gems?.ToString("N0", CultureInfo.InvariantCulture) ?? MissingValue;
    }
}
