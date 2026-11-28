using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 로비 방 목록 표시와 탐색 및 입장 요청 전달
/// </summary>
public sealed class LobbyUI : MonoBehaviour
{
    // 네트워크 상태와 공통 화면 표시
    private SharedSession session;
    [SerializeField] private Canvas canvas;
    [SerializeField] private TMP_Text status;
    [SerializeField] private SceneFade sceneFade;

    // 로비 화면과 탐색 입력
    [SerializeField] private GameObject lobbyPanel;
    [SerializeField] private CanvasGroup lobbyControls;
    [SerializeField] private Button back;
    [SerializeField] private Button refresh;
    [SerializeField] private Button openCreate;
    private Coroutine refreshCooldown;

    // 로비 방 목록 표시와 항목 재사용
    [SerializeField] private TMP_Text emptyList;
    [SerializeField] private RectTransform listContent;
    [SerializeField] private RoomListItem roomItemPrefab;
    private readonly List<RoomListItem> items = new List<RoomListItem>();

    // 필수 참조 검증과 이벤트 구독 상태 및 반복 라벨 접근 캐시
    private bool isConfigured;
    private bool isSubscribed;
    private TMP_Text refreshLabel;
    private TMP_Text lobbyTitle;


    // 필수 UI 참조 검증
    private void Awake()
    {
        // 로비 구성에 필요한 참조 누락 시 UI 동작 중단
        UnityEngine.Object[] required =
        {
            this.canvas, this.status, this.sceneFade, this.lobbyPanel, this.lobbyControls,
            this.back, this.refresh, this.openCreate, this.emptyList, this.listContent, this.roomItemPrefab
        };

        foreach (UnityEngine.Object reference in required)
        {
            if (reference == null)
            {
                Debug.LogError("LobbyUI의 필수 Scene 참조 누락", this);
                enabled = false;
                return;
            }
        }

        // 초기 비활성 Panel의 라벨도 포함하여 한 번만 검색
        this.refreshLabel = this.refresh.GetComponentInChildren<TMP_Text>(true);
        Transform titleTransform = this.lobbyPanel.transform.Find("LobbyTitle");
        this.lobbyTitle = titleTransform != null ? titleTransform.GetComponent<TMP_Text>() : null;

        if (this.refreshLabel == null || this.lobbyTitle == null)
        {
            Debug.LogError("LobbyUI의 버튼 라벨 또는 로비 제목 누락", this);
            enabled = false;
            return;
        }

        // 등록 닉네임을 서식 없는 텍스트로 표시
        this.lobbyTitle.richText = false;

        this.isConfigured = true;
    }


    // 세션 초기화가 끝난 뒤 로비 화면과 이벤트 연결
    private void Start()
    {
        // 시작 씬에서 유지된 세션 또는 MainMenu에서 직접 시작한 세션 사용
        this.session = SharedSession.Instance;

        if (this.session == null || !this.session.enabled)
        {
            Debug.LogError("MainMenu 씬의 활성 SharedSession 누락", this);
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


    // 화면 활성 기간의 네트워크 및 버튼 이벤트 구독
    private void Subscribe()
    {
        // 필수 참조 검증 실패와 중복 구독 및 세션 참조 소멸 시 연결 생략
        if (!this.isConfigured || this.isSubscribed || this.session == null)
        {
            return;
        }

        // 네트워크 변경을 화면 갱신에 연결하고 버튼 입력을 세션 작업에 연결
        this.isSubscribed = true;
        this.session.Changed += Render;
        this.session.SessionListChanged += RenderSessions;
        this.back.onClick.AddListener(OnBack);
        this.refresh.onClick.AddListener(OnRefresh);
        this.openCreate.onClick.AddListener(OpenCreate);

        // 현재 데이터로 화면 초기화 후 재활성화 이전의 새로고침 대기 복원
        RenderSessions();
        Render();
        EnsureRefreshCooldown();
    }


    // 비활성화 시 구독과 단일 새로고침 대기 해제
    private void OnDisable()
    {
        // Awake 검증 실패로 구독 전 비활성화된 경우 부분 참조 접근 차단
        if (!this.isSubscribed)
        {
            return;
        }

        this.isSubscribed = false;

        // 세션이 남아 있는 경우 네트워크 이벤트와 세션 버튼 연결 해제
        if (this.session != null)
        {
            this.session.Changed -= Render;
            this.session.SessionListChanged -= RenderSessions;
        }

        // 재활성화 시 클릭이 중복 처리되지 않도록 나머지 버튼 구독 해제
        this.back.onClick.RemoveListener(OnBack);
        this.refresh.onClick.RemoveListener(OnRefresh);
        this.openCreate.onClick.RemoveListener(OpenCreate);

        // 중단된 대기의 실행 핸들까지 정리하여 다음 예약 허용
        if (this.refreshCooldown != null)
        {
            StopCoroutine(this.refreshCooldown);
            this.refreshCooldown = null;
        }
    }


    // 네트워크 상태에 따른 Panel과 입력 가능 상태 반영
    private void Render()
    {
        // 세션 참조가 없는 경우 화면 갱신 중단
        if (this.session == null)
        {
            return;
        }

        // 세션의 화면 단계와 작업 상태를 기준으로 표시 화면과 입력 잠금 결정
        SharedSession.Screen screen = this.session.CurrentScreen;
        bool idle = !this.session.IsBusy && !this.session.IsSceneLoading;
        this.canvas.enabled = screen != SharedSession.Screen.Game;
        this.lobbyPanel.SetActive(screen == SharedSession.Screen.Lobby);

        // 로비 연결 상태와 현재 닉네임 표시
        this.status.text = this.session.Status;
        this.lobbyTitle.text = this.session.Nickname;
        this.lobbyControls.interactable = idle;
        this.back.interactable = idle;
        this.openCreate.interactable = idle && this.session.Runner != null;
        this.refresh.interactable = idle && this.session.HasNickname && this.session.RefreshRemaining <= 0f;
        this.refreshLabel.text = this.session.Runner == null ? "재시도" : "새로고침";

        // 목록 수신 여부와 연결 상태에 따라 빈 목록 안내 선택
        if (!this.session.HasNickname)
        {
            this.emptyList.text = "뒤로 가기를 눌러 닉네임을 등록해 주세요.";
        }
        else
        {
            this.emptyList.text = this.session.HasSessionList ? "참가 가능한 방이 없습니다." : (this.session.Runner == null &&
                idle ? "로비 연결에 실패했습니다. 재시도를 눌러 주세요." : "방 목록을 불러오는 중...");
        }
    }


    // 필요한 항목만 확장하는 방 목록 Prefab 재사용
    private void RenderSessions()
    {
        // 목록 공급 세션이 없는 경우 갱신 중단
        if (this.session == null)
        {
            return;
        }

        IReadOnlyList<SessionInfo> sessions = this.session.Sessions;

        // 최신 목록 크기만큼 기존 항목을 재사용하고 부족한 항목만 생성
        for (int i = 0; i < sessions.Count; i++)
        {
            if (i == this.items.Count)
            {
                this.items.Add(Instantiate(this.roomItemPrefab, this.listContent));
            }

            this.items[i].gameObject.SetActive(true);
            this.items[i].Bind(sessions[i], OnJoin);
        }

        // 새 목록에서 빠진 항목은 파괴 대신 비활성화하여 다음 갱신에 재사용
        for (int i = sessions.Count; i < this.items.Count; i++)
        {
            this.items[i].gameObject.SetActive(false);
        }

        // 방이 없는 경우에만 빈 목록 안내 노출
        this.emptyList.gameObject.SetActive(sessions.Count == 0);
    }


    // 방 만들기 버튼에서 즉시 새 방과 대기실 진입 요청
    private async void OpenCreate()
    {
        // 서버 세션 생성 성공 후 Fusion이 WaitRoom 씬 동기화
        await RunAsync(this.session.CreateRoomAsync(this.sceneFade));
    }


    // 뒤로 가기 버튼의 비동기 입력 전달
    private async void OnBack()
    {
        // 뒤로 가기 입력을 로비 연결 종료와 페이드 전환으로 전달
        await RunAsync(this.session.BackAsync(this.sceneFade));
    }


    // 방 참가 버튼의 비동기 입력 전달
    private async void OnJoin(string sessionName)
    {
        // 선택한 행의 내부 세션 식별자를 참가 요청에 전달
        await RunAsync(this.session.JoinRoomAsync(sessionName, this.sceneFade));
    }


    // 새로고침 입력과 중복되지 않는 쿨다운 표시 예약
    private async void OnRefresh()
    {
        // 새로고침 요청을 시작하고 제한 시간 표시를 예약한 뒤 완료 대기
        Task request = this.session.RefreshAsync();
        EnsureRefreshCooldown();
        await RunAsync(request);
    }


    // UI 재활성화 시에도 남은 새로고침 제한 시간의 버튼 복원 예약
    private void EnsureRefreshCooldown()
    {
        // 남은 제한 시간이 있고 기존 대기가 없는 경우에만 복원 작업 예약
        if (this.refreshCooldown == null && this.session != null && this.session.RefreshRemaining > 0f)
        {
            this.refreshCooldown = StartCoroutine(WaitForRefresh());
        }
    }


    // 마지막 새로고침 후 5초 경과 시 버튼 복원
    private IEnumerator WaitForRefresh()
    {
        // 게임 시간 배율과 무관하게 남은 새로고침 제한 시간 대기
        while (this.session != null && this.session.RefreshRemaining > 0f)
        {
            yield return new WaitForSecondsRealtime(0.2f);
        }

        // 대기 핸들을 비운 뒤 최신 상태로 버튼 사용 가능 여부 재계산
        this.refreshCooldown = null;
        Render();
    }


    // UI 이벤트 경계의 비동기 예외 기록
    private async Task RunAsync(Task request)
    {
        // 전달된 UI 요청의 완료를 기다리고 실패 예외를 Console에 기록
        try
        {
            await request;
        }
        catch (Exception exception)
        {
            Debug.LogException(exception);
        }
    }
}
