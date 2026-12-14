using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// Start 로그인 회원가입 닉네임 패널 표시 및 인증 요청 전달
/// </summary>
public sealed class StartMenuUI : MonoBehaviour
{
    // 기존 Start 배경과 종료 및 페이드 참조
    [SerializeField] private GameObject startPanel;
    [SerializeField] private TMP_Text status;
    [SerializeField] private Button online;
    [SerializeField] private Button quit;
    [SerializeField] private CanvasGroup startPanelGroup;
    [SerializeField] private SceneFade sceneFade;
    [SerializeField] private float startFadeOutDuration = 0.15f;
    [SerializeField] private float cardEnterDuration = 0.18f;

    // 기존 닉네임 입력과 표시 참조
    [SerializeField] private GameObject nicknamePopup;
    [SerializeField] private TMP_InputField nickname;
    [SerializeField] private TMP_Text nicknameError;
    [SerializeField] private Button confirmNickname;
    [SerializeField] private Button cancelNickname;
    [SerializeField] private CanvasGroup nicknameCard;

    // 계정 패널과 개별 입력 참조
    [SerializeField] private GameObject loginPanel;
    [SerializeField] private TMP_InputField loginId;
    [SerializeField] private TMP_InputField loginPassword;
    [SerializeField] private TMP_Text loginError;
    [SerializeField] private Button play;
    [SerializeField] private Button openSignup;
    [SerializeField] private GameObject signupPanel;
    [SerializeField] private TMP_InputField signupId;
    [SerializeField] private TMP_InputField signupPassword;
    [SerializeField] private TMP_Text signupError;
    [SerializeField] private Button createAccount;
    [SerializeField] private Button back;

    // 화면 및 요청 세대와 이벤트 수명
    private SharedSession session;
    private bool isBusy;
    private bool isSubscribed;
    private int generation;
    private Coroutine cardAnimation;
    private const float CardEnterScale = 0.96f;

    // 현재 화면의 인증 서버 준비 상태
    private bool isServerReady;
    private string readinessMessage = "인증 서버를 준비하는 중…";


    // 필수 참조 확인 및 계정 입력 정책 적용
    private void Awake()
    {
        // 누락된 Scene 연결로 불완전한 인증 시작 차단
        if (this.startPanel == null || this.status == null || this.online == null || this.quit == null ||
            this.startPanelGroup == null || this.sceneFade == null || this.nicknamePopup == null ||
            this.nickname == null || this.nicknameError == null || this.confirmNickname == null ||
            this.cancelNickname == null || this.nicknameCard == null || this.loginPanel == null ||
            this.loginId == null || this.loginPassword == null || this.loginError == null ||
            this.play == null || this.openSignup == null || this.signupPanel == null || this.signupId == null ||
            this.signupPassword == null || this.signupError == null || this.createAccount == null || this.back == null)
        {
            Debug.LogError("StartMenuUI의 필수 Scene 참조 누락", this);
            enabled = false;
            return;
        }

        // 비밀번호 원문을 임의로 자르지 않고 마스킹만 적용
        ConfigureAccountField(this.loginId, false);
        ConfigureAccountField(this.signupId, false);
        ConfigureAccountField(this.loginPassword, true);
        ConfigureAccountField(this.signupPassword, true);
        this.nickname.characterLimit = OnlineNameRules.MaxNicknameLength;
        WebGLNameInput.Attach(this.nickname);
        this.online.gameObject.SetActive(false);
    }


    // 계정 입력과 닉네임 입력 정책 분리
    private void ConfigureAccountField(TMP_InputField field, bool password)
    {
        // 브라우저에서 비밀번호의 공백 대소문자와 유니코드 보존
        field.characterLimit = 0;
        field.contentType = password ? TMP_InputField.ContentType.Password : TMP_InputField.ContentType.Standard;
        field.richText = false;
        field.gameObject.AddComponent<WebGLAccountInput>();
    }


    // 영속 세션 준비 후 첫 로그인 화면 표시
    private void Start()
    {
        // Start 복귀 시 이전 계정 제거
        this.session = SharedSession.Instance;

        if (this.session == null || !this.session.enabled)
        {
            Debug.LogError("Start 씬의 활성 SharedSession 누락", this);
            enabled = false;
            return;
        }

        this.session.SignOutAccount();
        Subscribe();
        ShowPanel(this.loginPanel);
        PrepareAuthServer();
    }


    // 재활성화 시 화면 구독 복원
    private void OnEnable()
    {
        // 최초 활성화는 Start에서 세션 확보 후 처리
        if (this.session == null)
        {
            return;
        }

        Subscribe();
        ShowPanel(this.loginPanel);
        PrepareAuthServer();
    }


    // 서버 준비 결과를 현재 인증 화면에 반영
    private async void PrepareAuthServer()
    {
        // 계정 제출 버튼을 잠그고 이번 화면의 요청만 수신
        this.isServerReady = false;
        this.readinessMessage = "인증 서버를 준비하는 중…";
        int request = this.generation;
        Render();

        try
        {
            // 브라우저에서 인증 정보 없이 서버 준비 응답 수신
            await this.session.Auth.WaitForServerAsync();

            if (this == null || request != this.generation || !isActiveAndEnabled)
            {
                return;
            }

            this.isServerReady = true;
            Render();
        }
        catch (Exception exception)
        {
            // 화면 이탈로 취소된 요청의 결과 무시
            if (this == null || request != this.generation || !isActiveAndEnabled)
            {
                return;
            }

            this.readinessMessage = exception.Message == "NETWORK_ERROR"
                ? "인증 서버에 연결하지 못했습니다. 페이지를 새로고침해 주세요."
                : SharedSession.AuthErrorMessage(exception.Message);
            Render();
        }
    }


    // 입력과 세션 변경 구독
    private void Subscribe()
    {
        // 초기화 전 및 중복 구독 차단
        if (this.session == null || this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = true;
        this.session.Changed += Render;
        this.play.onClick.AddListener(OnPlay);
        this.openSignup.onClick.AddListener(OnOpenSignup);
        this.createAccount.onClick.AddListener(OnCreateAccount);
        this.back.onClick.AddListener(OnBack);
        this.confirmNickname.onClick.AddListener(OnConfirmNickname);
        this.cancelNickname.onClick.AddListener(OnBack);
        this.quit.onClick.AddListener(OnQuit);
        this.loginId.onSubmit.AddListener(OnSubmitLogin);
        this.loginPassword.onSubmit.AddListener(OnSubmitLogin);
        this.signupId.onSubmit.AddListener(OnSubmitSignup);
        this.signupPassword.onSubmit.AddListener(OnSubmitSignup);
        this.nickname.onSubmit.AddListener(OnSubmitNickname);
        this.nickname.onValidateInput += ValidateNicknameCharacter;
    }


    // 화면 이탈 시 입력과 비동기 결과 정리
    private void OnDisable()
    {
        // 다른 화면으로 늦은 UI 결과 전달 차단
        this.generation++;
        this.isServerReady = false;
        this.isBusy = false;
        ClearPasswords();

        if (this.cardAnimation != null)
        {
            StopCoroutine(this.cardAnimation);
            this.cardAnimation = null;
        }

        if (!this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = false;
        this.session.Changed -= Render;
        this.play.onClick.RemoveListener(OnPlay);
        this.openSignup.onClick.RemoveListener(OnOpenSignup);
        this.createAccount.onClick.RemoveListener(OnCreateAccount);
        this.back.onClick.RemoveListener(OnBack);
        this.confirmNickname.onClick.RemoveListener(OnConfirmNickname);
        this.cancelNickname.onClick.RemoveListener(OnBack);
        this.quit.onClick.RemoveListener(OnQuit);
        this.loginId.onSubmit.RemoveListener(OnSubmitLogin);
        this.loginPassword.onSubmit.RemoveListener(OnSubmitLogin);
        this.signupId.onSubmit.RemoveListener(OnSubmitSignup);
        this.signupPassword.onSubmit.RemoveListener(OnSubmitSignup);
        this.nickname.onSubmit.RemoveListener(OnSubmitNickname);
        this.nickname.onValidateInput -= ValidateNicknameCharacter;

        if (this.session.CurrentScreen == SharedSession.Screen.Start)
        {
            this.session.SignOutAccount();
        }
    }


    // 한 패널만 표시하고 이전 입력과 오류 제거
    private void ShowPanel(GameObject panel)
    {
        // 화면 변경 시 비밀번호와 오류 상태 초기화
        ClearPasswords();
        this.loginError.text = "";
        this.signupError.text = "";
        this.nicknameError.text = "";
        this.loginPanel.SetActive(panel == this.loginPanel);
        this.signupPanel.SetActive(panel == this.signupPanel);
        this.nicknamePopup.SetActive(panel == this.nicknamePopup);
        this.startPanel.SetActive(true);
        this.startPanelGroup.alpha = 1f;

        if (panel == this.nicknamePopup)
        {
            this.nickname.text = this.session.Nickname;
            this.cardAnimation = StartCoroutine(OpenNickname());
        }

        Render();
    }


    // 기존 닉네임 카드 등장 연출 유지
    private IEnumerator OpenNickname()
    {
        // 카드 등장 중 중복 요청 잠금
        this.isBusy = true;
        this.nicknameCard.alpha = 0f;
        Render();
        yield return new WaitForSecondsRealtime(this.startFadeOutDuration);

        for (float elapsed = 0f; elapsed < this.cardEnterDuration; elapsed += Time.unscaledDeltaTime)
        {
            float remaining = 1f - elapsed / this.cardEnterDuration;
            float progress = 1f - remaining * remaining;
            this.nicknameCard.alpha = progress;
            this.nicknameCard.transform.localScale = Vector3.one * Mathf.Lerp(CardEnterScale, 1f, progress);
            yield return null;
        }

        this.nicknameCard.alpha = 1f;
        this.nicknameCard.transform.localScale = Vector3.one;
        this.cardAnimation = null;
        this.isBusy = false;
        Render();
    }


    // 비밀번호 입력의 패널 간 잔류 제거
    private void ClearPasswords()
    {
        // 요청 완료와 패널 이동마다 TMP 원문 제거
        if (this.loginPassword != null)
        {
            this.loginPassword.text = "";
        }

        if (this.signupPassword != null)
        {
            this.signupPassword.text = "";
        }
    }


    // 요청 및 세션 상태에 따른 입력 잠금
    private void Render()
    {
        // Enter와 버튼 및 화면 전환에 같은 잠금 적용
        bool idle = !this.isBusy && !this.session.IsBusy;
        bool canSubmitAccount = idle && this.isServerReady;
        this.play.interactable = canSubmitAccount;
        this.openSignup.interactable = canSubmitAccount;
        this.createAccount.interactable = canSubmitAccount;
        this.back.interactable = idle;
        this.confirmNickname.interactable = idle;
        this.cancelNickname.interactable = idle;
        this.quit.interactable = idle;
        this.loginId.interactable = idle && !this.session.HasNickname;
        this.loginPassword.interactable = idle && !this.session.HasNickname;
        this.signupId.interactable = idle;
        this.signupPassword.interactable = idle;
        this.nickname.interactable = idle && !this.session.HasNickname;
        this.nicknameCard.interactable = idle;
        this.nicknameCard.blocksRaycasts = idle;
        this.status.text = !this.isServerReady ? this.readinessMessage :
            this.isBusy ? "요청을 처리하는 중…" : this.session.Status;

        if (this.nicknamePopup.activeSelf)
        {
            this.nicknameError.text = this.session.NicknameError;
        }
    }


    // 로그인 후 서버 프로필에 맞는 화면 선택
    private async void OnPlay()
    {
        // 동일 요청과 Enter 중복 제출 차단
        if (!this.isServerReady || this.isBusy || this.session.IsBusy || !this.loginPanel.activeSelf)
        {
            return;
        }

        this.isBusy = true;
        int request = this.generation;
        this.loginError.text = "";
        Render();

        try
        {
            // 확정 프로필이 있으면 씬 이동만 재시도
            if (!this.session.HasNickname)
            {
                var login = this.session.Auth.LoginAsync(this.loginId.text, this.loginPassword.text);
                ClearPasswords();
                await login;
            }

            if (this == null || request != this.generation || !isActiveAndEnabled)
            {
                return;
            }

            ClearPasswords();

            if (this.session.Auth.HasNickname)
            {
                await this.session.ConnectAsync(this.sceneFade);
            }
            else
            {
                ShowPanel(this.nicknamePopup);
            }
        }
        catch (Exception exception)
        {
            // 서버 오류 코드를 고정된 사용자 문구로만 표시
            if (this != null && request == this.generation)
            {
                this.loginError.text = SharedSession.AuthErrorMessage(exception.Message);

                // 연결 실패 후 비밀번호를 재전송하지 않고 서버만 다시 준비
                if (!this.session.HasNickname && (exception.Message is "NETWORK_ERROR" or "SERVICE_UNAVAILABLE"))
                {
                    PrepareAuthServer();
                }
            }
        }
        finally
        {
            if (this != null && request == this.generation)
            {
                ClearPasswords();
                this.isBusy = this.cardAnimation != null;
                Render();
            }
        }
    }


    // 계정 생성 후 아이디만 채운 로그인 화면 표시
    private async void OnCreateAccount()
    {
        // 화면 이동과 동시 생성 요청 차단
        if (!this.isServerReady || this.isBusy || this.session.IsBusy || !this.signupPanel.activeSelf)
        {
            return;
        }

        this.isBusy = true;
        int request = this.generation;
        string id = this.signupId.text;
        this.signupError.text = "";
        Render();

        try
        {
            // Firebase 활성 확정 성공 이후에만 로그인 안내
            var registration = this.session.Auth.RegisterAsync(id, this.signupPassword.text);
            ClearPasswords();
            await registration;

            if (this == null || request != this.generation || !isActiveAndEnabled)
            {
                return;
            }

            ShowPanel(this.loginPanel);
            this.loginId.text = id.Trim();
            this.loginError.text = "계정이 생성되었습니다. 로그인해 주세요.";
        }
        catch (Exception exception)
        {
            if (this != null && request == this.generation)
            {
                this.signupError.text = SharedSession.AuthErrorMessage(exception.Message);

                // 서버 준비가 끝난 뒤 사용자가 다시 가입 요청 가능
                if (exception.Message is "NETWORK_ERROR" or "SERVICE_UNAVAILABLE")
                {
                    PrepareAuthServer();
                }
            }
        }
        finally
        {
            if (this != null && request == this.generation)
            {
                ClearPasswords();
                this.isBusy = false;
                Render();
            }
        }
    }


    // 닉네임 저장과 기존 페이드 로비 진입 요청
    private async void OnConfirmNickname()
    {
        // 중복 등록 및 다른 화면에서의 제출 차단
        if (this.isBusy || this.session.IsBusy || !this.nicknamePopup.activeSelf)
        {
            return;
        }

        await this.session.RegisterNicknameAsync(this.nickname.text, this.sceneFade);
    }


    // 회원가입 화면 열기
    private void OnOpenSignup()
    {
        // 요청 중 화면 변경 차단
        if (this.isServerReady && !this.isBusy && !this.session.IsBusy)
        {
            this.session.SignOutAccount();
            this.signupId.text = "";
            ShowPanel(this.signupPanel);
        }
    }


    // Firebase와 Unity 계정 정리 후 로그인 복귀
    private void OnBack()
    {
        // 요청 중 계정 교체 차단
        if (!this.isBusy && !this.session.IsBusy)
        {
            // 이전 패널에서 시작한 서버 준비 응답 폐기
            this.generation++;
            this.session.SignOutAccount();
            this.loginId.text = "";
            ShowPanel(this.loginPanel);

            if (!this.isServerReady)
            {
                PrepareAuthServer();
            }
        }
    }


    // 로그인 Enter와 버튼의 공통 진입
    private void OnSubmitLogin(string unused)
    {
        // OnPlay 내부의 동일 잠금 사용
        OnPlay();
    }


    // 가입 Enter와 버튼의 공통 진입
    private void OnSubmitSignup(string unused)
    {
        // OnCreateAccount 내부의 동일 잠금 사용
        OnCreateAccount();
    }


    // 닉네임 Enter와 버튼의 공통 진입
    private void OnSubmitNickname(string unused)
    {
        // OnConfirmNickname 내부의 동일 잠금 사용
        OnConfirmNickname();
    }


    // 기존 한글 IME 닉네임 문자 정책 유지
    private char ValidateNicknameCharacter(string text, int index, char character)
    {
        // 계정 입력에는 적용하지 않는 이름 전용 필터
        return OnlineNameRules.IsNicknameCharacter(character) ? character : '\0';
    }


    // 기존 종료 버튼 요청 전달
    private async void OnQuit()
    {
        // 인증 요청 중 종료 중복 차단
        if (!this.isBusy)
        {
            await this.session.QuitAsync();
        }
    }
}
