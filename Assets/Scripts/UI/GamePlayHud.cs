using Fusion;
using System.Collections.Generic;
using UnityEngine.UI;
using TMPro;
using UnityEngine;

/// <summary>
/// 게임 씬의 증강 선택과 부활 대기 및 경기 순위와 결과 표시
/// </summary>
public sealed class GamePlayHud : MonoBehaviour
{
    // 씬 Canvas와 기존 한글 폰트 및 부활 표시와 증강 카드 디자인 및 리롤 아이콘
    [SerializeField] private Canvas canvas;
    [SerializeField] private TMP_FontAsset font;
    [SerializeField] private TMP_Text respawnCountdown;
    [SerializeField] private AugmentCardLibrary augmentCardLibrary;
    [SerializeField] private Sprite rerollIcon;
    private AugmentSelectionView augmentSelection;
    private SharedSession session;
    private PlayerRoomState player;
    private WaitRoomPlayerHealth health;


    // 경기 시간과 종료 결과 표시
    private const float ResultRowSpacing = 26f;
    private TMP_Text timerLabel;
    private TMP_Text quickMatchRosterLabel;
    private GameObject resultPanel;
    private readonly List<MatchResult> results = new(SharedSession.MaxPlayers);

    // 좌측 상단 상위 다섯 명의 순위와 닉네임 및 점수 표시
    private const int LeaderboardRowCount = 5;
    private const float LeaderboardRowSpacing = 30f;
    private readonly TMP_Text[] leaderboardNames = new TMP_Text[LeaderboardRowCount];
    private readonly TMP_Text[] leaderboardScores = new TMP_Text[LeaderboardRowCount];
    private readonly List<PlayerRoomState> rankedPlayers = new(SharedSession.MaxPlayers);


    // 기존 증강 선택 화면을 게임 Canvas에 연결
    private void Start()
    {
        // 필수 표시 참조 누락 시 불완전한 UI 생성 중단
        if (this.canvas == null || this.font == null || this.respawnCountdown == null)
        {
            Debug.LogError("GamePlayHud의 Canvas, 폰트 또는 부활 숫자 참조 누락", this);
            enabled = false;
            return;
        }

        // 카드 디자인이 모두 등록되지 않은 선택창 생성 중단
        if (this.augmentCardLibrary == null || !this.augmentCardLibrary.Validate())
        {
            Debug.LogError("GamePlayHud의 증강 카드 디자인 참조 누락", this);
            enabled = false;
            return;
        }

        // 아이콘 누락 시 원인을 알리고 기본 사각 버튼으로 리롤 유지
        if (this.rerollIcon == null)
        {
            Debug.LogWarning("GamePlayHud의 리롤 아이콘 참조 누락", this);
        }

        this.session = SharedSession.Instance;
        this.augmentSelection = new AugmentSelectionView(this.canvas.transform, this, this.augmentCardLibrary, this.rerollIcon);
        this.timerLabel = CreateLabel(this.canvas.transform, "MatchTimer", new Vector2(0.5f, 1f),
            new Vector2(0f, -36f), new Vector2(200f, 60f), 40f);
        this.timerLabel.text = "04:59";
        CreateLeaderboard();
    }


    // 로컬 플레이어 확정 후 증강 선택과 부활 숫자 표시
    private void LateUpdate()
    {
        // 씬 전환 완료 전과 연결 종료 후에는 선택 요청 차단
        NetworkRunner runner = this.session != null ? this.session.Runner : null;
        bool isPlaying = runner != null && runner.IsRunning &&
            this.session.CurrentScreen == SharedSession.Screen.Game && !this.session.IsSceneLoading;

        if (isPlaying && this.player == null && runner.TryGetPlayerObject(runner.LocalPlayer, out NetworkObject local))
        {
            this.player = local.GetComponent<PlayerRoomState>();
            this.health = local.GetComponent<WaitRoomPlayerHealth>();
        }

        // 네트워크 종료 시각에서 표시 시간을 계산하고 확정 결과 한 번 생성
        RoomGameState room = this.session != null ? this.session.RoomState : null;

        if (isPlaying && room != null && room.Object != null && room.Object.IsValid)
        {
            int remaining = room.RemainingSeconds;
            this.timerLabel.text = $"{remaining / 60:00}:{remaining % 60:00}";

            // 빠른 매칭 시작 명단의 실제 참가자와 AI 슬롯 표시
            if (this.session.IsQuickMatchRoom && (room.IsMatchRunning || room.HasEnded) && this.quickMatchRosterLabel == null)
            {
                int bots = room.QuickMatchBotCount;
                this.quickMatchRosterLabel = CreateLabel(this.canvas.transform, "QuickMatchRoster",
                    new Vector2(0.5f, 1f), new Vector2(0f, -76f), new Vector2(240f, 28f), 18f);
                this.quickMatchRosterLabel.text = $"플레이어 {SharedSession.MaxPlayers - bots} · AI {bots}";
            }

            if (room.HasEnded && this.resultPanel == null)
            {
                ShowResults(room);
            }
        }

        // 복제된 경기 참가자의 점수를 좌측 상단 순위표에 반영
        UpdateLeaderboard(isPlaying, room);

        // 기존 선택창의 중복 연결 방지를 재사용
        this.augmentSelection.Bind(isPlaying && (room == null || !room.HasEnded) ? this.player : null);
        int seconds = isPlaying && this.health != null ? this.health.RespawnSeconds : 0;
        this.respawnCountdown.gameObject.SetActive(seconds > 0);

        if (seconds > 0)
        {
            this.respawnCountdown.SetText("{0:0}", seconds);
        }
    }


    // 기존 Canvas의 좌측 상단에 제목과 고정 다섯 행 생성
    private void CreateLeaderboard()
    {
        // 화면 가장자리 여백을 둔 배경 패널 구성
        GameObject panel = new GameObject("Leaderboard", typeof(RectTransform), typeof(Image));
        panel.transform.SetParent(this.canvas.transform, false);
        RectTransform rect = (RectTransform)panel.transform;
        rect.anchorMin = new Vector2(0f, 1f);
        rect.anchorMax = rect.anchorMin;
        rect.pivot = rect.anchorMin;
        rect.anchoredPosition = new Vector2(16f, -16f);
        rect.sizeDelta = new Vector2(400f, 198f);
        Image background = panel.GetComponent<Image>();
        background.color = new Color(0.02f, 0.03f, 0.06f, 0.8f);
        background.raycastTarget = false;

        // 동일한 열 위치로 제목과 순위별 닉네임 및 점수 정렬
        Vector2 anchor = new Vector2(0f, 1f);
        CreateLabel(rect, "RankHeader", anchor, new Vector2(40f, -22f), new Vector2(64f, 30f), 20f).text = "순위";
        CreateLabel(rect, "NicknameHeader", anchor, new Vector2(184f, -22f), new Vector2(216f, 30f), 20f).text = "닉네임";
        CreateLabel(rect, "ScoreHeader", anchor, new Vector2(344f, -22f), new Vector2(96f, 30f), 20f).text = "점수";

        for (int index = 0; index < LeaderboardRowCount; index++)
        {
            float y = -52f - index * LeaderboardRowSpacing;
            CreateLabel(rect, $"Rank{index + 1}", anchor, new Vector2(40f, y), new Vector2(64f, 30f), 20f).text = $"{index + 1}위";
            TMP_Text name = CreateLabel(rect, $"Nickname{index + 1}", anchor, new Vector2(184f, y), new Vector2(216f, 30f), 20f);
            name.richText = false;
            name.textWrappingMode = TextWrappingModes.NoWrap;
            name.overflowMode = TextOverflowModes.Ellipsis;
            this.leaderboardNames[index] = name;
            this.leaderboardScores[index] = CreateLabel(rect, $"Score{index + 1}", anchor, new Vector2(344f, y), new Vector2(96f, 30f), 18f);
            this.leaderboardScores[index].enableAutoSizing = true;
            this.leaderboardScores[index].fontSizeMin = 10f;
            this.leaderboardScores[index].fontSizeMax = 18f;
        }

        UpdateLeaderboard(false, null);
    }


    // 경기 참가자의 복제 점수를 정렬해 상위 다섯 행 갱신
    private void UpdateLeaderboard(bool isPlaying, RoomGameState room)
    {
        // 경기 진입 전 참가자와 디스폰된 객체를 순위에서 제외
        this.rankedPlayers.Clear();

        if (isPlaying)
        {
            foreach (PlayerRoomState candidate in this.session.Players.Values)
            {
                if (candidate != null && candidate.Object != null && candidate.Object.IsValid && candidate.IsInGame)
                {
                    this.rankedPlayers.Add(candidate);
                }
            }
        }

        // 실제 슬롯 참가자의 복제 점수를 같은 순위에 포함
        if (isPlaying && room != null && room.Object != null && room.Object.IsValid && room.QuickMatchBotCount > 0)
        {
            for (int slot = 0; slot < SharedSession.MaxPlayers; slot++)
            {
                PlayerRoomState bot = room.GetQuickMatchBot(slot);

                if (bot != null)
                {
                    this.rankedPlayers.Add(bot);
                }
            }
        }

        // 동점은 접속 번호 또는 봇 슬롯 순서로 고정
        this.rankedPlayers.Sort((left, right) => left.Score != right.Score ? right.Score.CompareTo(left.Score) :
            left.IsBot != right.IsBot ? left.IsBot.CompareTo(right.IsBot) :
            left.IsBot ? left.BotSlot.CompareTo(right.BotSlot) : left.Player.RawEncoded.CompareTo(right.Player.RawEncoded));

        for (int index = 0; index < LeaderboardRowCount; index++)
        {
            PlayerRoomState ranked = index < this.rankedPlayers.Count ? this.rankedPlayers[index] : null;
            string nickname = ranked != null ? ranked.Nickname.ToString() : "-";
            string score = ranked != null ? ranked.Score.ToString() : "-";

            // 표시값이 달라질 때만 텍스트 메시 갱신 요청
            if (this.leaderboardNames[index].text != nickname)
            {
                this.leaderboardNames[index].text = nickname;
            }

            if (this.leaderboardScores[index].text != score)
            {
                this.leaderboardScores[index].text = score;
            }
        }
    }


    // 확정 결과를 점수 내림차순과 식별자 순서로 표시
    private void ShowResults(RoomGameState room)
    {
        // 동점 순위는 공유하고 표시 순서만 입장 식별자로 고정
        this.results.Clear();

        for (int index = 0; index < room.ResultCount; index++)
        {
            this.results.Add(room.Results[index]);
        }

        this.results.Sort((left, right) => left.Score != right.Score ? right.Score.CompareTo(left.Score) :
            left.Player != right.Player ? left.Player.RawEncoded.CompareTo(right.Player.RawEncoded) :
            string.CompareOrdinal(left.Nickname.ToString(), right.Nickname.ToString()));
        this.resultPanel = new GameObject("MatchResults", typeof(RectTransform), typeof(Image));
        this.resultPanel.transform.SetParent(this.canvas.transform, false);
        RectTransform rect = (RectTransform)this.resultPanel.transform;
        rect.anchorMin = Vector2.zero;
        rect.anchorMax = Vector2.one;
        rect.offsetMin = Vector2.zero;
        rect.offsetMax = Vector2.zero;
        this.resultPanel.GetComponent<Image>().color = new Color(0.02f, 0.03f, 0.06f, 0.96f);
        CreateLabel(rect, "Title", new Vector2(0.5f, 0.5f), new Vector2(0, 270), new Vector2(700, 60), 36).text = "게임 종료";
        // 결과 행과 동일한 열 중심 좌표에 제목 정렬
        CreateLabel(rect, "RankHeader", new Vector2(0.5f, 0.5f), new Vector2(-265, 220), new Vector2(80, 36), 24).text = "순위";
        CreateLabel(rect, "NicknameHeader", new Vector2(0.5f, 0.5f), new Vector2(0, 220), new Vector2(390, 36), 24).text = "닉네임";
        CreateLabel(rect, "ScoreHeader", new Vector2(0.5f, 0.5f), new Vector2(265, 220), new Vector2(100, 36), 24).text = "점수";
        int rank = 0;

        for (int index = 0; index < this.results.Count; index++)
        {
            if (index == 0 || this.results[index].Score != this.results[index - 1].Score)
            {
                rank = index + 1;
            }

            float y = 180 - index * ResultRowSpacing;
            MatchResult result = this.results[index];
            CreateLabel(rect, "Rank", new Vector2(0.5f, 0.5f), new Vector2(-265, y), new Vector2(80, 26), 20).text = rank.ToString();
            TMP_Text name = CreateLabel(rect, "Nickname", new Vector2(0.5f, 0.5f), new Vector2(0, y), new Vector2(390, 26), 20);
            name.richText = false;
            name.text = result.Nickname.ToString();
            CreateLabel(rect, "Score", new Vector2(0.5f, 0.5f), new Vector2(265, y), new Vector2(100, 26), 20).text = result.Score.ToString();
        }

        // 경기 결과에서 MainMenu 복귀 제공
        CreateButton(rect, "메인 메뉴로 돌아가기", new Vector2(0, -250), LeaveRoom);
    }


    // 결과 화면의 중복 입력을 차단하고 MainMenu 복귀
    private async void LeaveRoom()
    {
        // 세션의 기존 종료 및 로비 재연결 경계 재사용
        await this.session.LeaveRoomAsync(null);
    }


    // 결과 패널 하단의 버튼과 입력 연결
    private void CreateButton(Transform parent, string label, Vector2 position, UnityEngine.Events.UnityAction action)
    {
        // 기존 한글 폰트와 Canvas 좌표 사용
        GameObject buttonObject = new GameObject(label, typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObject.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)buttonObject.transform;
        rect.sizeDelta = new Vector2(280, 60);
        rect.anchoredPosition = position;
        buttonObject.GetComponent<Image>().color = new Color(0.15f, 0.25f, 0.4f);
        buttonObject.GetComponent<Button>().onClick.AddListener(action);
        CreateLabel(rect, "Label", new Vector2(0.5f, 0.5f), Vector2.zero, rect.sizeDelta, 23).text = label;
    }


    // 공통 폰트를 사용하는 중앙 정렬 UI 텍스트 생성
    private TMP_Text CreateLabel(Transform parent, string label, Vector2 anchor, Vector2 position, Vector2 size, float fontSize)
    {
        // 화면 해상도 대응은 기존 CanvasScaler 설정 재사용
        GameObject textObject = new GameObject(label, typeof(RectTransform), typeof(TextMeshProUGUI));
        textObject.transform.SetParent(parent, false);
        RectTransform rect = (RectTransform)textObject.transform;
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        TMP_Text text = textObject.GetComponent<TMP_Text>();
        text.font = this.font;
        text.fontSize = fontSize;
        text.alignment = TextAlignmentOptions.Center;
        text.raycastTarget = false;
        return text;
    }


    // 씬 종료 시 증강 상태 이벤트 구독 해제
    private void OnDestroy()
    {
        // 초기화 실패와 씬 종료 경로 모두에서 선택창 연결 정리
        this.augmentSelection?.Bind(null);
    }
}
