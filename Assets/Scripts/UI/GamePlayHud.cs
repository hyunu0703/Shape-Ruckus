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

    // 순위표와 타이머의 크림 플레이트 아트 및 숫자 전용 폰트
    [SerializeField] private Sprite leaderboardPanel;
    [SerializeField] private Sprite localRankRow;
    [SerializeField] private Sprite[] rankMedals;
    [SerializeField] private Sprite timerPlate;
    [SerializeField] private TMP_FontAsset numberFont;
    private static readonly Color InkColor = new Color32(23, 73, 58, 255);

    // 증강 카드 위 부활 숫자의 간격과 상단 표시 보호 높이
    private const float CountdownCardGap = 29f;
    private const float CountdownTopReserve = 98f;

    // 표시 상태를 조회할 세션과 로컬 플레이어
    private SharedSession session;
    private PlayerRoomState player;
    private WaitRoomPlayerHealth health;


    // 경기 시간과 종료 결과 표시
    private const float ResultRowSpacing = 26f;
    private TMP_Text timerLabel;
    private GameObject resultPanel;
    private readonly List<MatchResult> results = new(SharedSession.MaxPlayers);

    // 좌측 상단 상위 다섯 명과 내 순위의 좁은 패널 배치
    private const int LeaderboardRowCount = 5;
    private const float LeaderboardPadding = 6f;
    private const float LeaderboardRankX = 21f;
    private const float LeaderboardRowHeight = 23f;
    private const float LeaderboardFontSize = 15f;
    private const float LeaderboardMinimumFontSize = 10f;
    private static readonly Vector2 LeaderboardSize = new(200f, 160f);
    private static readonly Vector2 LocalRankRowSize = new(192f, 27f);
    private static readonly Vector2 RankMedalSize = new(20f, 21.7f);

    // 순위표 갱신 대상과 정렬용 참가자 목록
    private readonly TMP_Text[] leaderboardNames = new TMP_Text[LeaderboardRowCount];
    private readonly TMP_Text[] leaderboardScores = new TMP_Text[LeaderboardRowCount];
    private TMP_Text localRankLabel;
    private TMP_Text localScoreLabel;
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

        // 순위표와 타이머 아트가 빠진 불완전한 HUD 생성 중단
        if (this.leaderboardPanel == null || this.localRankRow == null || this.timerPlate == null || this.numberFont == null ||
            this.rankMedals == null || this.rankMedals.Length == 0 || System.Array.IndexOf(this.rankMedals, null) >= 0)
        {
            Debug.LogError("GamePlayHud의 순위표 또는 타이머 아트 참조 누락", this);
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
        CreateTimer();
        CreateLeaderboard();
    }


    // 상단 중앙 타이머 판과 시계 아이콘 오른쪽 숫자 생성
    private void CreateTimer()
    {
        // 판 아래 테두리 두께를 제외한 윗면 중앙에 숫자 정렬
        Image plate = CreateImage(this.canvas.transform, "MatchTimerPlate", this.timerPlate,
            new Vector2(0.5f, 1f), new Vector2(0f, -39f), new Vector2(150f, 54f));
        this.timerLabel = CreateLabel(plate.transform, "MatchTimer", new Vector2(0.5f, 0.5f),
            new Vector2(16f, 2f), new Vector2(96f, 40f), 30f);
        this.timerLabel.font = this.numberFont;
        this.timerLabel.color = InkColor;
        this.timerLabel.text = "04:59";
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
            PlaceRespawnCountdown();
        }
    }


    // 증강 선택창 표시 여부에 따라 부활 숫자 위치 결정
    private void PlaceRespawnCountdown()
    {
        // 선택창이 없으면 화면 중앙 유지
        RectTransform countdown = this.respawnCountdown.rectTransform;

        if (!this.augmentSelection.IsVisible)
        {
            countdown.anchoredPosition = Vector2.zero;
            return;
        }

        // 어두운 배경보다 앞에서 가운데 카드 장식 바로 위에 배치
        countdown.SetAsLastSibling();
        countdown.position = this.augmentSelection.GetCardsTopCenter();

        // 가로로 긴 화면에서는 상단 타이머 아래로 높이 제한
        Vector2 position = countdown.anchoredPosition;
        float highest = ((RectTransform)this.canvas.transform).rect.height * 0.5f - CountdownTopReserve;
        position.y = Mathf.Min(position.y + CountdownCardGap, highest);
        countdown.anchoredPosition = position;
    }


    // 기존 Canvas의 좌측 상단에 고정 다섯 행과 내 순위 행 생성
    private void CreateLeaderboard()
    {
        // 화면 가장자리 여백을 둔 배경 패널 구성
        Vector2 anchor = new Vector2(0f, 1f);
        RectTransform rect = CreateImage(this.canvas.transform, "Leaderboard", this.leaderboardPanel,
            anchor, Vector2.zero, LeaderboardSize).rectTransform;
        rect.pivot = anchor;
        rect.anchoredPosition = new Vector2(16f, -16f);

        // 같은 열 배치로 상위 다섯 행 생성
        for (int index = 0; index < LeaderboardRowCount; index++)
        {
            float y = -LeaderboardPadding - (index + 0.5f) * LeaderboardRowHeight;
            CreateLeaderboardRow(rect, $"{index + 1}", y, out TMP_Text rank,
                out this.leaderboardNames[index], out this.leaderboardScores[index]);

            // 숫자가 포함된 메달 순위는 글자 대신 이미지 표시
            if (index < this.rankMedals.Length)
            {
                CreateImage(rect, $"RankMedal{index + 1}", this.rankMedals[index], anchor,
                    new Vector2(LeaderboardRankX, y), RankMedalSize);
            }
            else
            {
                rank.text = $"{index + 1}";
            }
        }

        // 순위 밖에서도 확인할 내 행을 강조 배경 위에 분리
        float localY = -LeaderboardPadding * 2f - (LeaderboardRowCount + 0.5f) * LeaderboardRowHeight;
        CreateImage(rect, "LocalRankHighlight", this.localRankRow, anchor,
            new Vector2(LeaderboardSize.x * 0.5f, localY), LocalRankRowSize);
        CreateLeaderboardRow(rect, "Local", localY, out this.localRankLabel, out TMP_Text localName, out this.localScoreLabel);
        localName.text = "나";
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
            SetLabelText(this.leaderboardNames[index], ranked != null ? ranked.Nickname.ToString() : "-");
            SetLabelText(this.leaderboardScores[index], ranked != null ? ranked.Score.ToString() : "-");
        }

        // 다섯 명 제한과 무관한 내 순위와 점수 표시
        int localIndex = this.player != null ? this.rankedPlayers.IndexOf(this.player) : -1;
        SetLabelText(this.localRankLabel, localIndex >= 0 ? (localIndex + 1).ToString() : "-");
        SetLabelText(this.localScoreLabel, localIndex >= 0 ? this.player.Score.ToString() : "-");
    }


    // 순위와 닉네임 및 점수 열을 가진 한 행 생성
    private void CreateLeaderboardRow(RectTransform parent, string id, float y, out TMP_Text rank, out TMP_Text name, out TMP_Text score)
    {
        // 좁은 폭에서 긴 닉네임은 줄임표로 표시하고 큰 점수는 자동 축소
        Vector2 anchor = new Vector2(0f, 1f);
        rank = CreateLabel(parent, $"Rank{id}", anchor, new Vector2(LeaderboardRankX, y), new Vector2(26f, LeaderboardRowHeight), LeaderboardFontSize);
        rank.font = this.numberFont;
        rank.color = InkColor;
        name = CreateLabel(parent, $"Nickname{id}", anchor, new Vector2(89f, y), new Vector2(102f, LeaderboardRowHeight), LeaderboardFontSize);
        name.color = InkColor;
        name.fontStyle = FontStyles.Bold;
        name.alignment = TextAlignmentOptions.Left;
        name.richText = false;
        name.textWrappingMode = TextWrappingModes.NoWrap;
        name.overflowMode = TextOverflowModes.Ellipsis;
        score = CreateLabel(parent, $"Score{id}", anchor, new Vector2(162f, y), new Vector2(50f, LeaderboardRowHeight), LeaderboardFontSize);
        score.font = this.numberFont;
        score.color = InkColor;
        score.alignment = TextAlignmentOptions.Right;
        score.textWrappingMode = TextWrappingModes.NoWrap;
        score.enableAutoSizing = true;
        score.fontSizeMin = LeaderboardMinimumFontSize;
        score.fontSizeMax = LeaderboardFontSize;
    }


    // 표시값이 달라질 때만 텍스트 메시 갱신 요청
    private static void SetLabelText(TMP_Text label, string value)
    {
        // 매 프레임 같은 문자열 대입에 따른 메시 재생성 방지
        if (label.text != value)
        {
            label.text = value;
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


    // 입력을 막지 않는 HUD 이미지 생성
    private static Image CreateImage(Transform parent, string objectName, Sprite sprite, Vector2 anchor, Vector2 position, Vector2 size)
    {
        // 원본 비율에 맞춘 크기로 지정한 앵커에 배치
        Image image = new GameObject(objectName, typeof(RectTransform), typeof(Image)).GetComponent<Image>();
        image.transform.SetParent(parent, false);
        RectTransform rect = image.rectTransform;
        rect.anchorMin = anchor;
        rect.anchorMax = anchor;
        rect.anchoredPosition = position;
        rect.sizeDelta = size;
        image.sprite = sprite;
        image.raycastTarget = false;
        return image;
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
