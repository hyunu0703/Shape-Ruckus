using System;
using System.Collections;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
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
    [SerializeField] private GameObject quitPanel;
    [SerializeField] private Button confirmQuit;
    [SerializeField] private Button cancelQuit;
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
    [Tooltip("PC용 Firebase 프로젝트의 공개 API 키")]
    [SerializeField] private string desktopFirebaseApiKey;
    [Tooltip("재화 문서가 저장되는 Firebase 프로젝트 ID")]
    [SerializeField] private string desktopFirebaseProjectId;

    // 현재 패널의 PC 키보드 포커스 순서
    private Selectable[] loginControls;
    private Selectable[] signupControls;
    private Selectable[] nicknameControls;
    private Selectable[] quitControls;
    private GameObject quitReturnSelection;
    private readonly TMP_Text[] actionLabels = new TMP_Text[3];

    // 화면 및 요청 세대와 이벤트 수명
    private SharedSession session;
    private bool isBusy;
    private bool isSubscribed;
    private int generation;
    private Coroutine cardAnimation;
    private const float CardEnterScale = 0.96f;


    // 필수 참조 확인 및 계정 입력 정책 적용
    private void Awake()
    {
        // 누락된 Scene 연결로 불완전한 인증 시작 차단
        if (this.startPanel == null || this.status == null || this.online == null || this.quit == null ||
            this.quitPanel == null || this.confirmQuit == null || this.cancelQuit == null ||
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
        this.quitPanel.SetActive(false);

        // 종료 확인 버튼의 마우스와 터치 클릭 판정 활성화
        this.confirmQuit.image.raycastTarget = true;
        this.cancelQuit.image.raycastTarget = true;

        // 각 화면의 입력 순서와 요청 상태를 표시할 버튼 문구 확보
        this.loginControls = new Selectable[] { this.loginId, this.loginPassword, this.play, this.openSignup, this.quit };
        this.signupControls = new Selectable[] { this.signupId, this.signupPassword, this.createAccount, this.back, this.quit };
        this.nicknameControls = new Selectable[] { this.nickname, this.confirmNickname, this.cancelNickname, this.quit };
        this.quitControls = new Selectable[] { this.cancelQuit, this.confirmQuit };
        this.actionLabels[0] = this.play.GetComponentInChildren<TMP_Text>();
        this.actionLabels[1] = this.createAccount.GetComponentInChildren<TMP_Text>();
        this.actionLabels[2] = this.confirmNickname.GetComponentInChildren<TMP_Text>();

        if (this.actionLabels[0] == null || this.actionLabels[1] == null || this.actionLabels[2] == null)
        {
            Debug.LogError("StartMenuUI의 주요 버튼 텍스트 누락", this);
            enabled = false;
        }
    }


    // 계정 입력과 닉네임 입력 정책 분리
    private void ConfigureAccountField(TMP_InputField field, bool password)
    {
        // 이메일 안내와 비밀번호 원문 보존
        field.characterLimit = 0;
        field.contentType = password ? TMP_InputField.ContentType.Password : TMP_InputField.ContentType.Standard;
        field.richText = false;

        if (!password && field.placeholder is TMP_Text placeholder)
        {
            placeholder.text = "name@example.com";
        }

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
#if !UNITY_WEBGL || UNITY_EDITOR
        this.session.Auth.ConfigureDesktop(this.desktopFirebaseApiKey, this.desktopFirebaseProjectId);
#endif
        Subscribe();
        ShowPanel(this.loginPanel);
    }


    // 재활성화 시 화면 구독 복원
    private void OnEnable()
    {
        // 최초 활성화는 Start에서 세션 확보 후 처리
        Subscribe();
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
        this.quit.onClick.AddListener(OpenQuit);
        this.confirmQuit.onClick.AddListener(OnQuit);
        this.cancelQuit.onClick.AddListener(CloseQuit);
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
        this.quit.onClick.RemoveListener(OpenQuit);
        this.confirmQuit.onClick.RemoveListener(OnQuit);
        this.cancelQuit.onClick.RemoveListener(CloseQuit);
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
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(null);
        }

        if (panel == this.nicknamePopup)
        {
            this.nickname.text = this.session.Nickname;
            this.cardAnimation = StartCoroutine(OpenNickname());
        }

        Render();
    }


    // 현재 화면의 Tab 순환과 Esc 복귀 처리
    private void Update()
    {
        // 네이티브 키보드 입력과 활성 인증 요청 확인
        Keyboard keyboard = Keyboard.current;

        if (keyboard == null || this.session == null || this.isBusy || this.session.IsBusy)
        {
            return;
        }

        if (keyboard.escapeKey.wasPressedThisFrame)
        {
            if (this.quitPanel.activeSelf)
            {
                CloseQuit();
            }
            else if (!this.loginPanel.activeSelf)
            {
                OnBack();
            }

            return;
        }

        if (keyboard.tabKey.wasPressedThisFrame)
        {
            SelectNextControl(keyboard.shiftKey.isPressed);
        }
    }


    // 현재 선택 위치를 기준으로 다음 또는 이전 조작 대상 선택
    private void SelectNextControl(bool isBackward)
    {
        // 숨겨진 패널과 비활성화된 컨트롤 제외
        EventSystem events = EventSystem.current;

        if (events == null)
        {
            return;
        }

        Selectable[] controls = this.quitPanel.activeSelf ? this.quitControls :
            this.signupPanel.activeSelf ? this.signupControls :
            this.nicknamePopup.activeSelf ? this.nicknameControls : this.loginControls;
        int direction = isBackward ? -1 : 1;
        int index = isBackward ? 0 : controls.Length - 1;

        for (int i = 0; i < controls.Length; i++)
        {
            if (controls[i].gameObject == events.currentSelectedGameObject)
            {
                index = i;
                break;
            }
        }

        for (int i = 0; i < controls.Length; i++)
        {
            index = (index + direction + controls.Length) % controls.Length;
            Selectable target = controls[index];

            if (target.IsInteractable())
            {
                target.Select();

                if (target is TMP_InputField field)
                {
                    field.ActivateInputField();
                }

                return;
            }
        }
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
        bool busy = this.isBusy || this.session.IsBusy;
        bool showQuit = this.quitPanel.activeSelf;
        bool idle = !busy && !showQuit;
        this.play.interactable = idle;
        this.openSignup.interactable = idle;
        this.createAccount.interactable = idle;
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
        this.status.text = this.isBusy ? "요청을 처리하는 중…" : this.session.Status;
        this.confirmQuit.interactable = showQuit && !busy;
        this.cancelQuit.interactable = showQuit && !busy;
        this.actionLabels[0].text = busy ? "처리 중…" : "로그인하고 플레이";
        this.actionLabels[1].text = busy ? "처리 중…" : "계정 만들기";
        this.actionLabels[2].text = busy ? "처리 중…" : "닉네임 등록하고 플레이";

        if (this.nicknamePopup.activeSelf)
        {
            this.nicknameError.text = this.session.NicknameError;
        }
    }


    // 로그인 후 서버 프로필에 맞는 화면 선택
    private async void OnPlay()
    {
        // 동일 요청과 Enter 중복 제출 차단
        if (this.isBusy || this.session.IsBusy || !this.loginPanel.activeSelf)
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

                // 로비 전환에 실패했을 때 로그인 카드 안에 재시도 안내 표시
                if (this != null && request == this.generation && this.session.CurrentScreen == SharedSession.Screen.Start)
                {
                    this.loginError.text = this.session.Status;
                }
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


    // 계정 생성 후 이메일만 채운 로그인 화면 표시
    private async void OnCreateAccount()
    {
        // 화면 이동과 동시 생성 요청 차단
        if (this.isBusy || this.session.IsBusy || !this.signupPanel.activeSelf)
        {
            return;
        }

        this.isBusy = true;
        int request = this.generation;
        string email = this.signupId.text;
        this.signupError.text = "";
        Render();

        try
        {
            // Firebase의 계정 생성 응답 이후에만 로그인 안내
            var registration = this.session.Auth.RegisterAsync(email, this.signupPassword.text);
            ClearPasswords();
            await registration;

            if (this == null || request != this.generation || !isActiveAndEnabled)
            {
                return;
            }

            ShowPanel(this.loginPanel);
            this.loginId.text = email.Trim();
            this.loginError.text = "계정이 생성되었습니다. 로그인해 주세요.";
        }
        catch (Exception exception)
        {
            if (this != null && request == this.generation)
            {
                this.signupError.text = SharedSession.AuthErrorMessage(exception.Message);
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

        int request = this.generation;
        await this.session.RegisterNicknameAsync(this.nickname.text, this.sceneFade);

        // 저장 후 로비 재진입이 실패한 경우 카드에서 같은 동작 재시도 제공
        if (this != null && request == this.generation && this.session.CurrentScreen == SharedSession.Screen.Start &&
            this.session.HasNickname && string.IsNullOrEmpty(this.session.NicknameError))
        {
            this.nicknameError.text = this.session.Status;
        }
    }


    // 회원가입 화면 열기
    private void OnOpenSignup()
    {
        // 요청 중 화면 변경 차단
        if (!this.isBusy && !this.session.IsBusy)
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
            this.session.SignOutAccount();
            this.loginId.text = "";
            ShowPanel(this.loginPanel);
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


    // 종료 확인을 띄우고 이전 키보드 선택 저장
    private void OpenQuit()
    {
        // 확인 화면이 열린 동안 배경 조작 잠금
        this.quitReturnSelection = EventSystem.current == null ? null : EventSystem.current.currentSelectedGameObject;
        this.quitPanel.SetActive(true);
        Render();
        this.cancelQuit.Select();
    }


    // 종료 확인을 닫고 이전 포커스 복구
    private void CloseQuit()
    {
        // 컨트롤 잠금 해제 후 종료 버튼이나 기존 선택으로 복귀
        this.quitPanel.SetActive(false);
        Render();
        if (EventSystem.current != null)
        {
            EventSystem.current.SetSelectedGameObject(this.quitReturnSelection != null ?
                this.quitReturnSelection : this.quit.gameObject);
        }

        this.quitReturnSelection = null;
    }


    // 확인된 종료 요청을 기존 네트워크 정리 경로로 전달
    private async void OnQuit()
    {
        // 인증 요청 중 종료 중복 차단
        if (!this.isBusy)
        {
            await this.session.QuitAsync();
        }
    }
}
