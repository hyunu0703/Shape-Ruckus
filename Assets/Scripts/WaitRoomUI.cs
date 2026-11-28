using System;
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
    [SerializeField] private SceneFade sceneFade;

    // 방 대기실 정보와 플레이어 목록 표시
    [SerializeField] private GameObject roomPanel;
    [SerializeField] private TMP_Text roomTitle;
    [SerializeField] private TMP_Text playerCount;
    [SerializeField] private TMP_Text[] playerSlots;
    private Image[] playerSlotBackgrounds;
    private Color[] playerSlotDefaultColors;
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
        if (this.roomPanel == null || this.roomStatus == null || this.sceneFade == null || this.roomTitle == null ||
            this.playerCount == null || this.readyLabel == null || this.ready == null ||
            this.startGame == null || this.leave == null)
        {
            Debug.LogError("WaitRoomUI의 필수 Scene 참조 누락", this);
            enabled = false;
            return;
        }

        if (this.playerSlots == null || this.playerSlots.Length != SharedSession.MaxPlayers)
        {
            Debug.LogError("WaitRoomUI의 플레이어 슬롯 10개 설정 필요", this);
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

        // 기존 슬롯의 부모 패널과 색상을 한 번만 보관하여 방장과 빈 슬롯에 재사용
        this.playerSlotBackgrounds = new Image[this.playerSlots.Length];
        this.playerSlotDefaultColors = new Color[this.playerSlots.Length];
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
            this.playerSlotDefaultColors[i] = background.color;
        }

        // 네트워크에서 받은 사용자 이름을 서식 없는 텍스트로 표시
        this.roomTitle.richText = false;

        foreach (TMP_Text slot in this.playerSlots)
        {
            slot.richText = false;
        }
    }


    // WaitRoom 로드 후 유지 중인 세션에 화면 연결
    private void Start()
    {
        // 씬을 직접 열었을 때는 RoomPanel을 표시하되 방 동작은 잠금
        this.session = SharedSession.Instance;

        if (this.session == null)
        {
            this.ready.interactable = false;
            this.startGame.interactable = false;
            this.leave.interactable = false;
            return;
        }

        Subscribe();
    }


    // 재활성화 시 대기실 이벤트 복구
    private void OnEnable()
    {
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
    }


    // 최대 10개 고정 슬롯에 현재 활성 플레이어와 방장 및 준비 상태 표시
    private void RenderPlayers()
    {
        // 퇴장한 플레이어 표시가 남지 않도록 고정 슬롯을 대기 상태로 초기화
        for (int i = 0; i < this.playerSlots.Length; i++)
        {
            this.playerSlots[i].text = $"{i + 1:00}   참가 대기 중";
            this.playerSlotBackgrounds[i].color = this.playerSlotDefaultColors[i];
        }

        NetworkRunner runner = this.session.Runner;
        this.roomTitle.text = this.session.RoomTitle;
        this.readyLabel.text = "준비";
        int count = 0;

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
                string displayName = id == runner.LocalPlayer ? this.session.Nickname : "닉네임을 불러오는 중...";
                string hostBadge = id == master ? "   [방장]" : "";
                string label = displayName + hostBadge;

                if (this.session.Players.TryGetValue(id, out PlayerRoomState player) && player != null &&
                    player.Object != null && player.Object.IsValid)
                {
                    string syncedNickname = player.Nickname.ToString();

                    if (!string.IsNullOrWhiteSpace(syncedNickname))
                    {
                        displayName = syncedNickname;
                    }

                    label = displayName + hostBadge;

                    // 방장과 미수신 데이터는 원래 색상 유지, 유효한 참가자 준비 상태만 색상으로 표시
                    if (id != master)
                    {
                        this.playerSlotBackgrounds[count].color = player.IsReady ? ReadySlotColor : NotReadySlotColor;
                    }

                    // 자신의 슬롯에만 준비 버튼 상태와 소유 권한 반영
                    if (id == runner.LocalPlayer)
                    {
                        this.readyLabel.text = id == master ? "준비" : (player.IsReady ? "준비 취소" : "준비");
                        this.ready.interactable = id != master && !this.session.IsBusy &&
                            !this.session.IsSceneLoading &&
                            this.session.CurrentScreen == SharedSession.Screen.Room &&
                            player.Object.HasStateAuthority;
                    }
                }

                this.playerSlots[count].text = $"{count + 1:00}   {label}";
                count++;
            }
        }

        // 표시한 활성 참가자 수를 방 인원 안내에 전달
        this.playerCount.text = $"{count} / {SharedSession.MaxPlayers}명";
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
