using System;
using System.Collections;
using Fusion;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// WaitRoom 씬에 현재 세션의 참가자와 준비 상태 표시
/// </summary>
public sealed class WaitRoomUI : MonoBehaviour
{
    // 활성 세션과 방 상태 안내
    private SharedSession session;
    [SerializeField] private TMP_Text roomStatus;
    [SerializeField] private TMP_Text incomingPlayerStatus;
    [SerializeField] private SceneFade sceneFade;

    // 1280×720 기준 화면 중앙 부활 안내
    private const float RespawnFontSize = 120f;
    private static readonly Vector2 RespawnLabelSize = new Vector2(360f, 192f);
    private TextMeshProUGUI respawnCountdown;
    private NetworkObject countdownPlayer;
    private WaitRoomPlayerHealth countdownHealth;
    private int displayedRespawnSeconds;

    // 본인 레벨에 따른 증강 선택창
    private AugmentSelectionView augmentSelection;

    // 대기실 패널의 토글 버튼과 페이드 상태
    [SerializeField] private CanvasGroup roomPanelGroup;
    [SerializeField] private Button toggleRoomPanel;
    [Min(0f)]
    [SerializeField] private float panelFadeDuration = 0.18f;
    private Coroutine panelFade;
    private bool isPanelOpen;

    // 방 대기실 정보와 플레이어 목록 표시
    [SerializeField] private TMP_Text roomTitle;
    [SerializeField] private TMP_Text playerCount;
    [SerializeField] private TMP_Text[] playerSlots;
    private TMP_Text[] playerSlotStatuses;
    private Image[] playerSlotBackgrounds;
    private const int PlayerGridColumns = 3;
    private const int PlayerGridRows = 5;
    private const float GridLeft = 0.05f;
    private const float GridTop = 0.85f;
    private const float GridWidth = 0.9f;
    private const float GridHeight = 0.61f;
    private const float GridColumnGap = 0.015f;
    private const float GridRowGap = 0.014f;
    private const float PlayerNameFontSize = 27f;
    private const float PlayerStatusFontSize = 21f;
    private static readonly Color EmptySlotColor = new Color32(24, 33, 51, 245);
    private static readonly Color MutedSlotTextColor = new Color32(153, 167, 187, 255);
    private static readonly Color LocalSlotColor = new Color32(28, 78, 101, 255);
    private static readonly Color ReadySlotColor = new Color32(32, 59, 92, 255);
    private static readonly Color NotReadySlotColor = new Color32(92, 44, 50, 255);

    // 준비 상태와 게임 시작 및 퇴장 입력
    [SerializeField] private TMP_Text readyLabel;
    [SerializeField] private Button ready;
    [SerializeField] private Button startGame;
    [SerializeField] private Button leave;

    // 구독 수명과 초기 설정 검증
    private bool isSubscribed;


    // 대기실 표시와 버튼에 필요한 참조 확인
    private void Awake()
    {
        // 필수 씬 참조 누락 시 입력과 화면 갱신 중단
        if (this.roomPanelGroup == null || this.toggleRoomPanel == null || this.roomStatus == null ||
            this.incomingPlayerStatus == null ||
            this.sceneFade == null || this.roomTitle == null ||
            this.playerCount == null || this.readyLabel == null || this.ready == null ||
            this.startGame == null || this.leave == null)
        {
            Debug.LogError("WaitRoomUI의 필수 Scene 참조 누락", this);
            enabled = false;
            return;
        }

        // 기존 슬롯 스타일을 재사용해 정원만큼 카드 확보
        if (this.playerSlots != null && this.playerSlots.Length > 0 && this.playerSlots[0] != null)
        {
            int previousCount = this.playerSlots.Length;
            System.Array.Resize(ref this.playerSlots, SharedSession.MaxPlayers);

            for (int index = previousCount; index < this.playerSlots.Length; index++)
            {
                GameObject copy = Instantiate(this.playerSlots[0].transform.parent.gameObject,
                    this.playerSlots[0].transform.parent.parent);
                copy.name = $"PlayerSlot{index + 1:00}";
                this.playerSlots[index] = copy.GetComponentInChildren<TMP_Text>();
            }
        }

        if (this.playerSlots == null || this.playerSlots.Length != SharedSession.MaxPlayers)
        {
            Debug.LogError("WaitRoomUI의 플레이어 슬롯 15개 설정 필요", this);
            enabled = false;
            return;
        }

        foreach (TMP_Text slot in this.playerSlots)
        {
            if (slot == null)
            {
                Debug.LogError("WaitRoomUI의 플레이어 슬롯 텍스트 누락", this);
                enabled = false;
                return;
            }
        }

        // 기존 슬롯 배경 참조를 보관하고 상태 라벨을 초기화 시 한 번만 생성
        this.playerSlotBackgrounds = new Image[this.playerSlots.Length];
        this.playerSlotStatuses = new TMP_Text[this.playerSlots.Length];
        for (int i = 0; i < this.playerSlots.Length; i++)
        {
            Transform panel = this.playerSlots[i].transform.parent;
            Image background = panel != null ? panel.GetComponent<Image>() : null;
            if (background == null)
            {
                Debug.LogError("WaitRoomUI의 플레이어 슬롯 배경 이미지 누락", this);
                enabled = false;
                return;
            }

            this.playerSlotBackgrounds[i] = background;
        }

        ConfigurePlayerCards();

        // 네트워크에서 받은 사용자 이름을 서식 없는 텍스트로 표시
        this.roomTitle.richText = false;

        foreach (TMP_Text slot in this.playerSlots)
        {
            slot.richText = false;
        }

        // 첫 진입 시 패널을 숨기고 독립된 토글 버튼만 표시
        ApplyPanelVisibility(false);

        // 나가기 입력을 방장의 씬 전환보다 먼저 접수할 수 있도록 즉시 전달
        if (this.leave is PressFeedbackButton leaveButton)
        {
            leaveButton.InvokeImmediately = true;
        }

        // 접속 대기 중인 원격 참가자가 생기기 전에는 안내 숨김
        this.incomingPlayerStatus.text = SharedSession.JoiningRoomStatus;
        this.incomingPlayerStatus.gameObject.SetActive(false);
        CreateCombatOverlays();
    }


    // 기존 패널 안에 닉네임과 상태를 분리한 3열 5행 카드 배치
    private void ConfigurePlayerCards()
    {
        // 패널을 화면 너비의 75퍼센트로 넓혀 닉네임 표시 공간 확보
        RectTransform panelRect = (RectTransform)this.roomPanelGroup.transform;
        panelRect.anchorMin = new Vector2(0.25f, 0f);
        panelRect.anchorMax = Vector2.one;
        panelRect.offsetMin = Vector2.zero;
        panelRect.offsetMax = Vector2.zero;
        float width = (GridWidth - GridColumnGap * (PlayerGridColumns - 1)) / PlayerGridColumns;
        float height = (GridHeight - GridRowGap * (PlayerGridRows - 1)) / PlayerGridRows;

        for (int index = 0; index < this.playerSlots.Length; index++)
        {
            // 왼쪽부터 오른쪽으로 번호를 부여하고 하단 버튼 영역 보존
            TMP_Text name = this.playerSlots[index];
            RectTransform card = (RectTransform)name.transform.parent;
            float left = GridLeft + index % PlayerGridColumns * (width + GridColumnGap);
            float top = GridTop - index / PlayerGridColumns * (height + GridRowGap);
            card.anchorMin = new Vector2(left, top - height);
            card.anchorMax = new Vector2(left + width, top);
            card.offsetMin = Vector2.zero;
            card.offsetMax = Vector2.zero;
            name.rectTransform.anchorMin = new Vector2(0.06f, 0.45f);
            name.rectTransform.anchorMax = new Vector2(0.94f, 0.99f);
            name.rectTransform.offsetMin = Vector2.zero;
            name.rectTransform.offsetMax = Vector2.zero;
            name.fontSize = PlayerNameFontSize;
            name.enableAutoSizing = false;
            name.textWrappingMode = TextWrappingModes.NoWrap;
            name.overflowMode = TextOverflowModes.Ellipsis;
            name.alignment = TextAlignmentOptions.MidlineLeft;
            name.margin = Vector4.zero;
            name.raycastTarget = false;

            // 닉네임 길이와 무관하게 번호와 준비 상태를 별도 줄에 고정
            TMP_Text status = Instantiate(name, card);
            status.name = "Player Status";
            status.rectTransform.anchorMin = new Vector2(0.06f, 0.01f);
            status.rectTransform.anchorMax = new Vector2(0.94f, 0.45f);
            status.rectTransform.offsetMin = Vector2.zero;
            status.rectTransform.offsetMax = Vector2.zero;
            status.fontSize = PlayerStatusFontSize;
            status.richText = false;
            this.playerSlotStatuses[index] = status;
        }

        // 세션 연결 전에도 빈자리 15개를 같은 형식으로 표시
        ResetPlayerCards();
    }


    // 이전 참가자 표시를 제거하고 빈자리 카드로 복원
    private void ResetPlayerCards()
    {
        // 퇴장과 재입장 사이에 닉네임과 강조색이 남지 않도록 전체 초기화
        for (int index = 0; index < this.playerSlots.Length; index++)
        {
            this.playerSlots[index].text = "빈 자리";
            this.playerSlots[index].color = MutedSlotTextColor;
            this.playerSlotStatuses[index].text = $"{index + 1:00} · 참가 대기";
            this.playerSlotStatuses[index].color = MutedSlotTextColor;
            this.playerSlotBackgrounds[index].color = EmptySlotColor;
        }
    }


    // WaitRoom 로드 후 유지 중인 세션에 화면 연결
    private void Start()
    {
        // 씬을 직접 열었을 때는 방 동작만 잠그고 패널 토글은 허용
        this.session = SharedSession.Instance;

        if (this.session == null)
        {
            this.ready.interactable = false;
            this.startGame.interactable = false;
            this.leave.interactable = false;
            return;
        }

        // 방장과 참가자 모두 Fusion 씬 이동 때 현재 오버레이 사용
        this.session.SetGameSceneFade(this.sceneFade);
        Subscribe();
    }


    // 기존 화면 Canvas에 부활 안내와 증강 선택창 생성
    private void CreateCombatOverlays()
    {
        // 방 패널의 열림 여부와 독립된 화면 중앙 배치
        Canvas canvas = this.roomStatus.GetComponentInParent<Canvas>();

        if (canvas == null)
        {
            Debug.LogError("WaitRoomUI의 전투 안내 Canvas 참조 누락", this);
            return;
        }

        var countdown = new GameObject("Respawn Countdown", typeof(RectTransform), typeof(TextMeshProUGUI));
        countdown.transform.SetParent(canvas.rootCanvas.transform, false);
        this.respawnCountdown = countdown.GetComponent<TextMeshProUGUI>();
        this.respawnCountdown.rectTransform.anchorMin = new Vector2(0.5f, 0.5f);
        this.respawnCountdown.rectTransform.anchorMax = new Vector2(0.5f, 0.5f);
        this.respawnCountdown.rectTransform.anchoredPosition = Vector2.zero;
        this.respawnCountdown.rectTransform.sizeDelta = RespawnLabelSize;
        this.respawnCountdown.alignment = TextAlignmentOptions.Center;
        this.respawnCountdown.font = this.roomStatus.font;
        this.respawnCountdown.fontSize = RespawnFontSize;
        this.respawnCountdown.fontStyle = FontStyles.Bold;
        this.respawnCountdown.raycastTarget = false;
        countdown.SetActive(false);
        this.augmentSelection = new AugmentSelectionView(canvas.rootCanvas.transform, this, this.roomStatus.font);
    }


    // 로컬 플레이어의 네트워크 부활 타이머 표시
    private void LateUpdate()
    {
        // 현재 방의 로컬 플레이어 참조만 연결
        int seconds = 0;
        NetworkRunner runner = this.session != null ? this.session.Runner : null;

        if (runner != null && runner.IsRunning && this.session.CurrentScreen == SharedSession.Screen.Room)
        {
            if (this.countdownPlayer == null || !this.countdownPlayer.IsValid || this.countdownPlayer.Runner != runner)
            {
                this.countdownHealth = runner.TryGetPlayerObject(runner.LocalPlayer, out this.countdownPlayer)
                    ? this.countdownPlayer.GetComponent<WaitRoomPlayerHealth>()
                    : null;
            }

            if (this.countdownHealth != null)
            {
                seconds = this.countdownHealth.RespawnSeconds;
            }
        }

        // 숫자가 바뀐 순간에만 화면 갱신
        if (this.respawnCountdown == null || seconds == this.displayedRespawnSeconds)
        {
            return;
        }

        this.displayedRespawnSeconds = seconds;
        this.respawnCountdown.gameObject.SetActive(seconds > 0);

        if (seconds > 0)
        {
            this.respawnCountdown.SetText("{0:0}", seconds);
        }
    }


    // 재활성화 시 대기실 이벤트 복구
    private void OnEnable()
    {
        // 독립된 버튼의 패널 토글은 네트워크 세션 없이도 연결
        this.toggleRoomPanel.onClick.AddListener(OnToggleRoomPanel);

        // 게임 복귀 후에도 다음 경기의 페이드 다시 연결
        if (this.session != null)
        {
            this.session.SetGameSceneFade(this.sceneFade);
        }

        // 씬 최초 활성화에서는 Start가 세션 참조를 설정한 뒤 연결
        Subscribe();
    }


    // 네트워크 갱신과 버튼 입력 연결
    private void Subscribe()
    {
        // 세션을 찾기 전 또는 중복 활성화 중에는 구독 생략
        if (this.session == null || this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = true;
        this.session.Changed += Render;
        this.ready.onClick.AddListener(this.session.ToggleReady);
        this.startGame.onClick.AddListener(this.session.StartMatch);
        this.leave.onClick.AddListener(OnLeave);
        Render();
    }


    // 씬에서 나갈 때 버튼과 세션의 이벤트 해제
    private void OnDisable()
    {
        // 비활성화된 화면에서 이전 플레이어의 증강 갱신 구독 해제
        this.augmentSelection?.Bind(null);

        // 패널 전환 중 비활성화되면 진행을 종료하고 마지막 요청 상태 적용
        if (this.toggleRoomPanel != null)
        {
            this.toggleRoomPanel.onClick.RemoveListener(OnToggleRoomPanel);
        }

        if (this.panelFade != null)
        {
            StopCoroutine(this.panelFade);
            this.panelFade = null;

            if (this.roomPanelGroup != null)
            {
                ApplyPanelVisibility(this.isPanelOpen);
            }
        }

        // 구독한 경우에만 현재 화면의 이벤트 연결 해제
        if (!this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = false;

        if (this.session != null)
        {
            this.session.Changed -= Render;
            this.ready.onClick.RemoveListener(this.session.ToggleReady);
            this.startGame.onClick.RemoveListener(this.session.StartMatch);
        }

        this.leave.onClick.RemoveListener(OnLeave);
    }


    // 버튼 눌림 효과 종료 후 패널 표시 상태 전환
    private void OnToggleRoomPanel()
    {
        // 연속 클릭으로 방향이 바뀌면 현재 투명도에서 새 페이드 시작
        this.isPanelOpen = !this.isPanelOpen;

        if (this.panelFade != null)
        {
            StopCoroutine(this.panelFade);
            this.panelFade = null;
        }

        if (this.panelFadeDuration <= 0f)
        {
            ApplyPanelVisibility(this.isPanelOpen);
            return;
        }

        // 전환 중에는 토글 버튼만 유지하고 패널 내부 입력 잠금
        this.roomPanelGroup.interactable = false;
        this.roomPanelGroup.blocksRaycasts = false;
        this.roomPanelGroup.gameObject.SetActive(true);
        this.panelFade = StartCoroutine(FadeRoomPanel(this.isPanelOpen));
    }


    // 시간 배율과 무관하게 현재 투명도에서 표시 또는 숨김으로 전환
    private IEnumerator FadeRoomPanel(bool isVisible)
    {
        // 현재 투명도를 시작값으로 사용해 전환 방향이 바뀌어도 화면 연속성 유지
        float fromAlpha = this.roomPanelGroup.alpha;
        float targetAlpha = isVisible ? 1f : 0f;

        for (float elapsed = 0f; elapsed < this.panelFadeDuration; elapsed += Time.unscaledDeltaTime)
        {
            this.roomPanelGroup.alpha = Mathf.SmoothStep(fromAlpha, targetAlpha, elapsed / this.panelFadeDuration);
            yield return null;
        }

        // 전환 끝에서 정확한 표시값과 입력 가능 상태 반영
        this.panelFade = null;
        ApplyPanelVisibility(isVisible);
    }


    // 패널 최종 표시와 내부 입력 상태 동기화
    private void ApplyPanelVisibility(bool isVisible)
    {
        // 숨겨진 패널의 렌더링과 입력을 함께 제거
        this.roomPanelGroup.alpha = isVisible ? 1f : 0f;
        this.roomPanelGroup.interactable = isVisible;
        this.roomPanelGroup.blocksRaycasts = isVisible;
        this.roomPanelGroup.gameObject.SetActive(isVisible);
    }


    // 현재 방의 연결 상태와 입력 가능 여부 표시
    private void Render()
    {
        // 씬 로드 또는 방 요청 중에는 준비와 시작 및 퇴장 입력 차단
        bool idle = !this.session.IsBusy && !this.session.IsSceneLoading &&
            this.session.CurrentScreen == SharedSession.Screen.Room;
        this.roomStatus.text = this.session.Status;
        this.leave.interactable = idle;
        this.ready.interactable = false;
        this.startGame.interactable = idle && this.session.RoomState != null && this.session.RoomState.CanStart;
        RenderPlayers();

        // 현재 대기실에서 등록된 로컬 캐릭터에만 증강창 연결
        NetworkRunner runner = this.session.Runner;
        PlayerRoomState localPlayer = null;

        if (idle && runner != null && runner.IsRunning)
        {
            this.session.Players.TryGetValue(runner.LocalPlayer, out localPlayer);
        }

        this.augmentSelection?.Bind(localPlayer);
    }


    // 최대 15개 고정 슬롯에 현재 활성 플레이어와 방장 및 준비 상태 표시
    private void RenderPlayers()
    {
        // 퇴장한 플레이어 표시가 남지 않도록 고정 슬롯을 대기 상태로 초기화
        ResetPlayerCards();

        NetworkRunner runner = this.session.Runner;
        this.roomTitle.text = this.session.RoomTitle;
        this.readyLabel.text = "준비";
        int count = 0;
        bool hasConnectingPlayer = false;

        // 준비 상태와 같은 Shared Mode의 현재 방장 식별자를 표시에도 사용
        PlayerRef master = runner != null && runner.IsRunning ? runner.GetMasterClient() : PlayerRef.None;

        // 실제 활성 참가자만 순회하며 수신된 플레이어 데이터와 결합
        if (runner != null && runner.IsRunning)
        {
            foreach (PlayerRef id in runner.ActivePlayers)
            {
                if (count >= this.playerSlots.Length)
                {
                    break;
                }

                // 자신의 닉네임은 즉시 표시하고 원격 정보 수신 전에는 임시 번호 대신 안내 표시
                bool isLocalPlayer = id == runner.LocalPlayer;
                bool hasSyncedNickname = false;
                string displayName = isLocalPlayer ? this.session.Nickname : SharedSession.JoiningRoomStatus;
                string status = id == master ? "방장" : "접속 중";
                Color statusColor = id == master ? BrawlerUITheme.Gold : MutedSlotTextColor;

                if (this.session.Players.TryGetValue(id, out PlayerRoomState player) && player != null &&
                    player.Object != null && player.Object.IsValid)
                {
                    string syncedNickname = player.Nickname.ToString();

                    if (!string.IsNullOrWhiteSpace(syncedNickname))
                    {
                        displayName = syncedNickname;
                        hasSyncedNickname = true;
                    }

                    // 색상과 문구를 함께 사용해 준비 여부 구분
                    if (id != master)
                    {
                        status = player.IsReady ? "준비 완료" : "준비 전";
                        statusColor = player.IsReady ? BrawlerUITheme.Mint : BrawlerUITheme.Coral;
                        this.playerSlotBackgrounds[count].color = player.IsReady ? ReadySlotColor : NotReadySlotColor;
                    }

                    // 자신의 슬롯에만 준비 버튼 상태와 소유 권한 반영
                    if (isLocalPlayer)
                    {
                        this.readyLabel.text = id == master ? "준비" : (player.IsReady ? "준비 취소" : "준비");
                        this.ready.interactable = id != master && !this.session.IsBusy &&
                            !this.session.IsSceneLoading &&
                            this.session.CurrentScreen == SharedSession.Screen.Room &&
                            player.Object.HasStateAuthority;
                    }
                }

                // 다른 참가자의 닉네임이 동기화되기 전까지만 접속 안내 유지
                hasConnectingPlayer |= !isLocalPlayer && !hasSyncedNickname;
                this.playerSlots[count].text = displayName;
                this.playerSlots[count].color = Color.white;
                this.playerSlotStatuses[count].text = $"{count + 1:00} · {status}{(isLocalPlayer ? " · 나" : "")}";
                this.playerSlotStatuses[count].color = statusColor;

                if (isLocalPlayer)
                {
                    this.playerSlotBackgrounds[count].color = LocalSlotColor;
                }

                count++;
            }
        }

        // 표시한 활성 참가자 수를 방 인원 안내에 전달
        this.playerCount.text = $"{count} / {SharedSession.MaxPlayers}명";
        this.incomingPlayerStatus.gameObject.SetActive(
            hasConnectingPlayer && this.session.CurrentScreen == SharedSession.Screen.Room);
    }


    // 현재 방을 나가고 MainMenu 로비로 복귀 요청
    private async void OnLeave()
    {
        // 퇴장과 로비 재연결 작업에서 처리되지 않은 예외 기록
        try
        {
            await this.session.LeaveRoomAsync(this.sceneFade);
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
    }
}
