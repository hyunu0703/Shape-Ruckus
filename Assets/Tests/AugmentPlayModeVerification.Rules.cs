#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Fusion;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// 도형과 레벨에 따른 증강 등장 및 리롤과 선택 확정 규칙 검증
/// </summary>
public static partial class AugmentPlayModeVerification
{
    // 무작위 추첨을 반복할 도형별 성장 횟수
    private const int RuleCareers = 300;

    // 카탈로그 분류와 별도로 기록한 도형 및 단계별 기획 목록
    private static readonly string[][][] ExpectedNames =
    {
        new[]
        {
            new[] { "회전력", "탄탄한 둘레", "구르기" },
            new[] { "질주 준비", "연속 회전", "밀착 공격", "추격", "수풀 돌격", "응급 회복", "상자 사냥꾼", "선제 연타" },
            new[] { "궁지의 반격", "사냥꾼", "유연한 몸", "약자 추격", "출혈", "사냥의 만찬", "가속 충전" },
            new[] { "흡혈", "완벽한 연타", "멈추지 않는 바퀴", "네 번째 탄환", "불사 회전", "피의 질주" }
        },
        new[]
        {
            new[] { "날카로운 끝", "단단한 변", "가벼운 몸" },
            new[] { "빠른 손", "치고 빠지기", "선제 사격", "안정 자세", "날렵한 탄환", "수풀 매복", "재정비", "거리 유지" },
            new[] { "저격 본능", "적중 장전", "둔화 탄환", "마무리 사격", "사냥 본능", "위기 탈출", "긴 호흡" },
            new[] { "일격필살", "마지막 한 발", "초장거리", "약점 조준", "꿰뚫는 탄환", "충격탄" }
        },
        new[]
        {
            new[] { "묵직한 주먹", "두꺼운 벽", "밀고 나가기" },
            new[] { "가시 벽", "분노의 전진", "무거운 타격", "굳건함", "빠른 재건", "거대한 탄환", "응수", "빠른 장전" },
            new[] { "흡수", "체중 싣기", "순환 방벽", "포위 돌파", "약화 타격", "전투 방어", "포식" },
            new[] { "되갚기", "철옹성", "최후의 벽", "충격파", "거인화", "불굴" }
        }
    };
    private static readonly int[] RuleLevels = { 3, 6, 9, 12, 15, 18 };
    private static readonly int[] RuleStages = { 0, 1, 1, 2, 2, 3 };


    // 세 도형의 모든 선택 레벨에서 최초 후보와 리롤 및 확정 검증
    private static async Task VerifyAppearanceRules()
    {
        Check(AugmentCatalog.Count == 72, "전체 증강 72개");

        for (int shape = 1; shape <= 3; shape++)
        {
            PlayerRoomState player = SpawnPlayer(shape);
            VerifyCareers(player, shape);
            VerifyForcedCandidates(player, shape);
            ClearPlayers();
        }

        // 봇 슬롯이 정한 세 도형에서 실제 자동 선택 경로 확인
        for (int slot = 0; slot < 3; slot++)
        {
            VerifyBotCareers(slot);
        }

        await Wait(0.05f);
    }


    // 여섯 번의 선택을 반복해 표시와 리롤 후보 전수 확인
    private static void VerifyCareers(PlayerRoomState player, int shape)
    {
        var seen = new HashSet<string>[RuleLevels.Length];
        int cards = 0;

        for (int index = 0; index < seen.Length; index++)
        {
            seen[index] = new HashSet<string>();
        }

        for (int career = 0; career < RuleCareers; career++)
        {
            PrepareCareer(player);
            var owned = new HashSet<int>();

            for (int slot = 0; slot < RuleLevels.Length; slot++)
            {
                int level = RuleLevels[slot];
                Require(player.GetPendingAugmentLevel() == level, $"도형 {shape}의 선택 순서 {level}");
                cards += RequireOptions(player, shape, slot, owned, seen[slot]);

                for (int option = 1; option <= 3; option++)
                {
                    bool canReroll = player.CanRerollAugment(level, option);
                    Require(canReroll == (level != 3), $"레벨 {level} 리롤 표시 조건");
                    int before = player.GetAugmentOption(level, option);
                    Require(player.TryRerollAugment(level, option, out int candidate) == canReroll, $"레벨 {level} 리롤 결과");

                    if (canReroll)
                    {
                        Require(candidate != before && player.GetAugmentOption(level, option) == candidate, "리롤 후보 교체");
                        Require(!player.TryRerollAugment(level, option, out _), "카드당 리롤 한 번 제한");
                        cards += RequireOptions(player, shape, slot, owned, seen[slot]);
                    }
                }

                int selected = UnityEngine.Random.Range(1, 4);
                int id = player.GetAugmentOption(level, selected);
                Require(player.TrySelectAugment(level, selected) && player.HasAugment(id), "표시한 후보 확정");
                owned.Add(id);
                SetField(player, "lastAugmentSelectionFrame", -1);
            }

            Require(owned.Count == 6 && player.GetPendingAugmentLevel() == 0, "여섯 번의 서로 다른 증강 선택");
        }

        for (int slot = 0; slot < RuleLevels.Length; slot++)
        {
            Check(seen[slot].SetEquals(ExpectedNames[shape - 1][RuleStages[slot]]),
                $"도형 {shape} 레벨 {RuleLevels[slot]}: 기획 후보 {seen[slot].Count}개만 빠짐없이 등장");
        }

        Check(cards > 0, $"도형 {shape} 성장 {RuleCareers}회의 최초·리롤 카드 {cards}장에서 다른 도형·다른 레벨·중복 없음");
    }


    // 현재 표시된 세 후보가 해당 도형과 단계의 서로 다른 미보유 증강인지 확인
    private static int RequireOptions(PlayerRoomState player, int shape, int slot, HashSet<int> owned, HashSet<string> seen)
    {
        var shown = new HashSet<int>();
        string[] expected = ExpectedNames[shape - 1][RuleStages[slot]];

        for (int option = 1; option <= 3; option++)
        {
            int candidate = player.GetAugmentOption(RuleLevels[slot], option);
            string name = AugmentCatalog.Get(candidate).Name;
            Require(Array.IndexOf(expected, name) >= 0, $"도형 {shape} 레벨 {RuleLevels[slot]}에 잘못된 후보 {name}");
            Require(shown.Add(candidate) && !owned.Contains(candidate), $"중복 또는 보유 후보 {name}");
            seen.Add(name);
        }

        return shown.Count;
    }


    // 카드가 변조된 상황에서도 선택 확정이 다른 도형과 단계를 거절하는지 확인
    private static void VerifyForcedCandidates(PlayerRoomState player, int shape)
    {
        int rejected = 0;
        PrepareCareer(player);

        for (int slot = 0; slot < RuleLevels.Length; slot++)
        {
            int level = RuleLevels[slot];
            player.GetAugmentOption(level, 1);
            var options = (int[])GetField(player, "rerollOptions");
            int original = options[0];

            for (int candidate = 0; candidate <= AugmentCatalog.Count + 1; candidate++)
            {
                bool expected = candidate >= 1 && candidate <= AugmentCatalog.Count &&
                    Array.IndexOf(ExpectedNames[shape - 1][RuleStages[slot]], AugmentCatalog.Get(candidate).Name) >= 0;

                if (!expected || player.HasAugment(candidate))
                {
                    options[0] = candidate;
                    Require(!player.TrySelectAugment(level, 1), $"잘못된 후보 {candidate} 확정 거절");
                    rejected++;
                }
            }

            options[0] = original;
            Require(player.TrySelectAugment(level, 1), "정상 후보 확정");
            SetField(player, "lastAugmentSelectionFrame", -1);
        }

        Check(rejected > 0, $"도형 {shape}에 강제로 넣은 다른 도형·다른 레벨·보유 증강 {rejected}건 모두 확정 거절");
    }


    // 봇의 자동 선택도 자신의 도형과 레벨 규칙을 지키는지 확인
    private static void VerifyBotCareers(int slot)
    {
        NetworkObject instance = runner.Spawn(prefab, new Vector3(20f, 0f),
            onBeforeSpawned: (source, obj) => obj.GetComponent<PlayerRoomState>().InitializeBot(slot, slot + 1));
        var bot = instance.GetComponent<PlayerRoomState>();
        Players.Add(bot);
        int shape = (int)GetProperty(bot, "ShapeNumber");

        for (int career = 0; career < RuleCareers; career++)
        {
            PrepareCareer(bot);

            for (int index = 0; index < RuleLevels.Length; index++)
            {
                bot.SelectBotAugment();
                int id = ((NetworkArray<int>)GetProperty(bot, "SelectedAugments"))[index];
                Require(id > 0 && Array.IndexOf(ExpectedNames[shape - 1][RuleStages[index]], AugmentCatalog.Get(id).Name) >= 0,
                    $"봇 도형 {shape} 레벨 {RuleLevels[index]} 선택");
                SetField(bot, "lastAugmentSelectionFrame", -1);
            }
        }

        Check(bot.IsBot, $"봇 도형 {shape}의 자동 선택 {RuleCareers * RuleLevels.Length}회 모두 등장 규칙 준수");
        ClearPlayers();
    }


    // 선택 없는 새 성장에서 18레벨 누적 선택을 기다리는 사망 상태 구성
    private static void PrepareCareer(PlayerRoomState player)
    {
        player.ResetProgress(false);
        SetProperty(player, "ConfirmedLevelIndex", 17);
        SetDead(player, true);
    }


    // 실제 선택창의 카드 이미지와 글자 및 리롤 버튼 표시 검증
    private static async Task VerifySelectionView()
    {
        PlayerRoomState player = SpawnPlayer(2);
        var canvasObject = new GameObject("Augment Verification Canvas", typeof(Canvas));
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.WorldSpace;

        // 게임 캔버스의 기준 해상도에서 카드 글자 크기 확인
        canvasObject.GetComponent<RectTransform>().sizeDelta = new Vector2(1280f, 720f);
        var view = new AugmentSelectionView(canvasObject.transform, session, cardLibrary);
        SetProperty(player, "ConfirmedLevelIndex", 5);
        SetDead(player, true);
        view.Bind(player);
        await WaitUntil(() => GetField(view, "cardAnimation") == null, 2f);
        Check(CountRerollButtons(canvasObject) == 0, "3레벨 선택창의 리롤 버튼 숨김");
        RequireAllLabelsFit(((AugmentCardView[])GetField(view, "cards"))[0], player.GetAugmentOption(3, 1));
        RequireLabels(player, canvasObject, 3);
        int first = player.GetAugmentOption(3, 1);
        FindButton(canvasObject, "증강 1").onClick.Invoke();
        await WaitUntil(() => player.HasAugment(first), 2f);

        // 이어서 열린 6레벨 카드의 리롤과 선택 확인
        await WaitUntil(() => GetField(view, "cardAnimation") == null, 2f);
        Check(CountRerollButtons(canvasObject) == 3, "6레벨 선택창의 카드별 리롤 버튼 표시");
        int before = player.GetAugmentOption(6, 2);
        FindButton(canvasObject, "증강 2 리롤").onClick.Invoke();
        await WaitUntil(() => GetField(view, "cardAnimation") == null, 2f);
        Check(player.GetAugmentOption(6, 2) != before && CountRerollButtons(canvasObject) == 2, "실제 리롤 버튼의 카드 교체와 소모");
        RequireLabels(player, canvasObject, 6);
        int second = player.GetAugmentOption(6, 2);
        FindButton(canvasObject, "증강 2").onClick.Invoke();
        await WaitUntil(() => player.HasAugment(second), 2f);
        Check(player.GetPendingAugmentLevel() == 0, "카드 선택 완료 후 선택창 종료");
        view.Bind(null);
        UnityEngine.Object.Destroy(canvasObject);
        ClearPlayers();
    }


    // 화면에 남은 리롤 버튼 개수 조회
    private static int CountRerollButtons(GameObject root)
    {
        int count = 0;

        foreach (Button button in root.GetComponentsInChildren<Button>())
        {
            count += button.name.EndsWith("리롤") ? 1 : 0;
        }

        return count;
    }


    // 전체 증강의 이름과 설명이 각 글자 영역을 넘지 않는지 확인
    private static void RequireAllLabelsFit(AugmentCardView card, int original)
    {
        var overflowing = new List<string>();
        float minimumSize = float.MaxValue;

        for (int candidate = 1; candidate <= AugmentCatalog.Count; candidate++)
        {
            card.Show(candidate);

            foreach (TextMeshProUGUI label in card.Root.GetComponentsInChildren<TextMeshProUGUI>())
            {
                // 줄바꿈하지 않는 문구의 가로와 세로 넘침 직접 비교
                label.ForceMeshUpdate();
                minimumSize = Mathf.Min(minimumSize, label.fontSize);
                Vector2 textSize = label.GetRenderedValues(true);
                Vector2 areaSize = label.rectTransform.rect.size;

                if (textSize.x > areaSize.x || textSize.y > areaSize.y)
                {
                    overflowing.Add(AugmentCatalog.Get(candidate).Name);
                }
            }
        }

        card.Show(original);
        Check(overflowing.Count == 0, $"증강 {AugmentCatalog.Count}개 카드 글자 넘침 없음, 최소 크기 {minimumSize:0.0} {string.Join(", ", overflowing)}");
    }


    // 세 카드의 이름과 설명이 실제 후보와 같은지 확인
    private static void RequireLabels(PlayerRoomState player, GameObject root, int level)
    {
        for (int option = 1; option <= 3; option++)
        {
            var definition = AugmentCatalog.Get(player.GetAugmentOption(level, option));
            var labels = FindButton(root, $"증강 {option}").GetComponentsInChildren<TextMeshProUGUI>();

            // 강조 태그를 제외하고 화면에 남는 문구 비교
            foreach (TextMeshProUGUI label in labels)
            {
                label.ForceMeshUpdate();
            }

            string description = definition.Description.Replace("<b>", "").Replace("</b>", "");
            Require(labels.Length == 2 && labels[0].GetParsedText() == definition.Name &&
                labels[1].GetParsedText() == description, "카드 표시 " + definition.Name);
        }

        Check(true, $"{level}레벨 카드 세 장의 이름·설명 표시");
    }


    // 반복 판정의 실패만 즉시 중단하고 통과 로그는 생략
    private static void Require(bool passed, string message)
    {
        if (!passed)
        {
            throw new InvalidOperationException(message);
        }
    }
}
#endif
