using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 시작 화면과 닉네임 팝업 표시 및 세션 요청 전달
/// </summary>
public sealed class StartMenuUI : MonoBehaviour
{
    // 시작 화면 표시와 입력
    [SerializeField] private GameObject startPanel;
    [SerializeField] private TMP_Text status;
    [SerializeField] private Button online;
    [SerializeField] private Button quit;

    // 닉네임 모달 표시와 입력
    [SerializeField] private GameObject nicknamePopup;
    [SerializeField] private TMP_InputField nickname;
    [SerializeField] private TMP_Text nicknameError;
    [SerializeField] private Button confirmNickname;
    [SerializeField] private Button cancelNickname;

    // 씬 전환에서 재사용하는 세션과 구독 상태
    private SharedSession session;
    private bool isSubscribed;


    // 필수 참조 검증 및 닉네임 입력 설정
    private void Awake()
    {
        // 연결되지 않은 Inspector 참조가 있으면 시작 화면 동작 중단
        if (this.startPanel == null || this.status == null || this.online == null || this.quit == null ||
            this.nicknamePopup == null || this.nickname == null || this.nicknameError == null ||
            this.confirmNickname == null || this.cancelNickname == null)
        {
            Debug.LogError("StartMenuUI의 필수 Scene 참조 누락", this);
            enabled = false;
            return;
        }

        // 기존 온라인 이름 길이 정책과 WebGL 입력 연동 적용
        this.nickname.characterLimit = OnlineNameRules.MaxNicknameLength;
        WebGLNameInput.Attach(this.nickname);
    }


    // 세션 초기화가 끝난 뒤 화면과 이벤트 연결
    private void Start()
    {
        // 복귀 시에도 해당 씬의 중복 객체 대신 기존 세션 사용
        this.session = SharedSession.Instance;

        if (this.session == null || !this.session.enabled)
        {
            Debug.LogError("Start 씬의 활성 SharedSession 누락", this);
            enabled = false;
            return;
        }

        Subscribe();
    }


    // 초기화된 UI가 다시 활성화될 때 이벤트 복원
    private void OnEnable()
    {
        // 첫 활성화에서는 Start의 세션 초기화 이후 구독
        Subscribe();
    }


    // 화면의 입력과 세션 갱신 이벤트 구독
    private void Subscribe()
    {
        // 초기화 전 활성화와 중복 연결 차단
        if (this.session == null || this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = true;
        this.session.Changed += Render;
        this.online.onClick.AddListener(OnOnline);
        this.quit.onClick.AddListener(OnQuit);
        this.confirmNickname.onClick.AddListener(OnConfirmNickname);
        this.cancelNickname.onClick.AddListener(CloseNickname);
        this.nickname.onSubmit.AddListener(OnSubmitNickname);
        this.nickname.onValidateInput += ValidateNicknameCharacter;
        Render();
    }


    // 화면을 떠날 때 입력과 세션 이벤트 해제
    private void OnDisable()
    {
        // 초기화 전에 비활성화된 경우 연결 해제 생략
        if (!this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = false;

        if (this.session != null)
        {
            this.session.Changed -= Render;
        }

        // 씬 재진입 시 이전 화면에 전달되는 입력 차단
        this.online.onClick.RemoveListener(OnOnline);
        this.quit.onClick.RemoveListener(OnQuit);
        this.confirmNickname.onClick.RemoveListener(OnConfirmNickname);
        this.cancelNickname.onClick.RemoveListener(CloseNickname);
        this.nickname.onSubmit.RemoveListener(OnSubmitNickname);
        this.nickname.onValidateInput -= ValidateNicknameCharacter;
    }


    // 연결 상태와 모달 입력 가능 여부 표시
    private void Render()
    {
        // 닉네임 등록 또는 재연결 진행 중에는 중복 입력 차단
        bool idle = !this.session.IsBusy && this.session.CurrentScreen == SharedSession.Screen.Start;
        bool isPopupOpen = this.nicknamePopup.activeSelf;
        this.startPanel.SetActive(!isPopupOpen);
        this.status.text = this.session.Status;
        this.nicknameError.text = this.session.NicknameError;
        this.online.interactable = idle && !isPopupOpen;
        this.quit.interactable = idle && !isPopupOpen;
        this.nickname.interactable = idle && string.IsNullOrEmpty(this.session.Nickname);
        this.confirmNickname.interactable = idle;
        this.cancelNickname.interactable = idle;
    }


    // 최초 진입 시 닉네임 모달 표시 또는 기존 닉네임으로 재접속
    private async void OnOnline()
    {
        // 게임을 종료하기 전까지 서버가 점유 중인 닉네임 재사용
        if (this.session.HasNickname)
        {
            try
            {
                await this.session.ConnectAsync();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception);
            }

            return;
        }

        // 이전에 확정한 닉네임이 있으면 입력창에 복원
        this.nicknamePopup.SetActive(true);
        this.nickname.text = this.session.Nickname;
        Render();
        this.nickname.Select();
        this.nickname.ActivateInputField();
    }


    // 닉네임 등록 후 씬 이동 요청
    private async void OnConfirmNickname()
    {
        // 닉네임 원문을 세션의 검증과 서버 선점 작업에 전달
        try
        {
            await this.session.RegisterNicknameAsync(this.nickname.text);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
    }


    // 닉네임 입력의 Enter 제출 처리
    private void OnSubmitNickname(string input)
    {
        // 모달이 열려 있고 확인 버튼이 사용 가능한 동안만 제출
        if (this.nicknamePopup.activeSelf && this.confirmNickname.interactable)
        {
            this.confirmNickname.OnSubmit(null);
        }
    }


    // 닉네임 입력에 허용된 문자만 전달
    private char ValidateNicknameCharacter(string text, int index, char character)
    {
        // 붙여넣기와 키보드 입력에 동일한 이름 정책 적용
        return OnlineNameRules.IsNicknameCharacter(character) ? character : '\0';
    }


    // 닉네임 입력 취소
    private void CloseNickname()
    {
        // 등록 요청 중에는 모달을 유지해 진행 상태 보존
        if (this.session.IsBusy)
        {
            return;
        }

        this.nicknamePopup.SetActive(false);
        Render();
    }


    // 네트워크 연결 정리와 게임 종료 요청
    private async void OnQuit()
    {
        // 버튼 입력을 세션 종료 작업에 전달
        try
        {
            await this.session.QuitAsync();
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
    }
}
