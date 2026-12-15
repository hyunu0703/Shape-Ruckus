using System;
using System.Collections.Generic;
using System.Globalization;
using Fusion;
using Fusion.Editor;
using TMPro;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.SceneManagement;
using UnityEngine.UI;

/// <summary>
/// 확정 배치도의 좌표를 그리드에 맞춰 편집 가능한 게임 씬으로 제작
/// </summary>
public static class GamePlayMapBuilder
{
    // 확정 이미지의 맵 영역과 월드 그리드 기준
    private const string ScenePath = "Assets/Scenes/GamePlay.unity";
    private const string BoxPrefabPath = "Assets/Prefabs/GamePlayExperienceBox.prefab";
    private const float MapSize = 64f;
    private const float ImageLeft = 32f;
    private const float ImageTop = 18f;
    private const float ImageWidth = 1100f;
    private const float ImageHeight = 1050f;
    private static readonly Color RockColor = new Color32(100, 119, 151, 255);
    private static readonly Color BushColor = new Color32(65, 167, 64, 255);

    // 이미지의 C01부터 C60까지 각 상자 중심
    private const string BoxPixels =
        "138,93 328,128 524,90 698,133 912,92 1072,115 " +
        "166,218 380,186 559,225 763,192 933,237 1098,208 " +
        "89,319 260,299 453,343 625,299 812,338 1024,319 " +
        "130,416 339,460 508,436 658,460 859,423 1046,453 " +
        "90,525 226,506 438,540 623,528 846,546 971,519 " +
        "170,626 315,662 544,618 679,662 909,630 1055,662 " +
        "84,704 265,720 408,766 650,755 864,767 1007,725 " +
        "149,832 314,859 553,830 703,861 896,839 1068,856 " +
        "77,908 245,903 446,926 618,911 846,943 974,909 " +
        "107,1007 327,1008 484,1029 687,1009 859,1015 1024,1008";

    // 이미지의 시작점 01부터 15까지와 별도 부활점 R01부터 R15까지
    private const string StartPixels =
        "752,719 824,132 533,368 977,272 780,970 469,629 924,460 " +
        "954,1032 195,338 292,957 338,519 605,861 158,743 70,167 409,94";
    private const string RespawnPixels =
        "202,261 445,242 619,102 303,410 987,166 756,372 576,464 " +
        "1058,530 258,625 817,636 535,758 809,802 417,862 749,915 1091,942";

    // 각 바위 엄폐물의 이미지상 연결 경로
    private static readonly string[] RockPaths =
    {
        "269,95 294,95 294,68 318,68", "430,34 457,34 457,59",
        "690,34 713,34 691,60", "835,78 861,78 861,101",
        "204,150 227,150 227,176", "473,177 499,177 523,177 473,202",
        "656,150 656,176 681,176", "932,153 932,179 932,205",
        "129,208 104,208 104,235", "318,240 318,266",
        "846,226 846,252 870,252", "1058,206 1058,233",
        "90,351 90,379", "534,294 558,294 558,319",
        "723,294 723,320 747,294 770,294", "1004,340 1004,367 1028,367",
        "197,400 197,427 171,427", "284,476 284,503",
        "455,390 479,390 479,414", "582,373 607,373 632,373 632,399",
        "415,463 440,463 440,438", "737,442 737,468 762,468",
        "944,379 968,379", "838,488 838,513 813,513",
        "963,542 987,542 987,568 963,517", "166,540 166,566 141,566",
        "404,544 404,571", "531,528 557,528 557,502",
        "211,628", "408,621 408,645", "629,584 653,584 629,610",
        "762,613 762,639", "869,588 869,615", "1069,801 1094,801 1094,775",
        "310,698 310,724", "364,746 364,771", "464,712 489,712 515,712",
        "597,714 597,741", "839,710 839,736", "977,751 977,777",
        "212,761 238,761 238,737", "92,797 116,797 116,822",
        "512,810 512,835 487,835", "712,796 738,796 738,821",
        "324,903 348,903 324,928", "559,884 584,884 584,858",
        "813,887 813,913 839,887", "216,965 216,990 239,990",
        "464,953 464,979 488,953", "652,952 677,952 677,978",
        "958,978 958,1003 933,1003", "373,1055 396,1055 396,1029",
        "598,1055 622,1055 622,1029", "62,900 62,925"
    };

    // 내부와 같은 크기의 네 꼭짓점 수풀 및 이미지상 주요 수풀 중심
    private const string BushPixels =
        "74,52 1093,52 74,1035 1093,1035 " +
        "139,137 275,34 489,42 671,42 892,34 1018,114 " +
        "481,153 901,143 1015,198 1092,264 306,228 383,224 598,238 772,230 " +
        "70,270 133,331 303,343 375,345 458,397 542,268 647,339 916,301 917,344 " +
        "50,422 277,505 387,530 713,427 857,459 987,427 1114,409 " +
        "127,551 305,583 383,604 520,584 597,616 773,531 924,546 1091,577 " +
        "55,604 468,690 744,664 848,684 958,672 677,706 " +
        "67,764 212,731 323,796 386,806 562,775 949,722 1080,740 " +
        "148,903 274,1009 388,941 481,831 647,835 694,934 838,874 1007,909 " +
        "156,1020 460,1058 569,992 658,1041 690,1048 792,1060 884,960 1014,1046";


    // 기존 경험치 상자와 그리드 에셋을 재사용해 게임 씬 생성
    [MenuItem("Tools/Shape Ruckus/Build Approved GamePlay Map")]
    public static void Build()
    {
        // 저장된 경험치 상자 프리팹과 그리드 및 폰트 확보
        GameObject boxPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(BoxPrefabPath);
        Sprite grid = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Scenes/WaitRoomGrid.png");
        Sprite square = AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Prefabs/WaitRoomSquare.png");
        TMP_FontAsset font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(
            AssetDatabase.GUIDToAssetPath("8cdfa53debc964344af7f40348e66f4b"));

        if (boxPrefab == null || grid == null || square == null || font == null)
        {
            throw new InvalidOperationException("경험치 상자 프리팹과 그리드 또는 폰트 누락");
        }

        // 사용자 GamePlay 씬의 기존 카메라를 유지하고 새 맵 루트 구성
        Scene scene = EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        GameObject previous = GameObject.Find("GamePlayMap");

        if (previous != null)
        {
            throw new InvalidOperationException("이미 생성된 맵 존재 — 수동 수정 보존을 위해 재생성 중단");
        }

        var root = new GameObject("GamePlayMap");
        GamePlayMap map = root.AddComponent<GamePlayMap>();
        Transform terrain = CreateGroup("Rocks", root.transform);
        Transform bushes = CreateGroup("Bushes", root.transform);
        Transform boxes = CreateGroup("ExperienceBoxes_60", root.transform);
        Transform starts = CreateGroup("StartPoints_15", root.transform);
        Transform respawns = CreateGroup("RespawnPoints_15", root.transform);
        Vector2[] boxPoints = ReadPoints(BoxPixels);
        Vector2[] startPoints = ReadPoints(StartPixels);
        Vector2[] respawnPoints = ReadPoints(RespawnPixels);
        var reserved = new List<Vector2>(boxPoints);
        reserved.AddRange(startPoints);
        reserved.AddRange(respawnPoints);

        // 그리드 스프라이트를 타일링해 가로 세로 64칸 바닥 표시
        SpriteRenderer floor = CreateSquare("FloorGrid_64x64", root.transform, Vector2.zero, Vector2.one, Color.white, square, -20);
        floor.sprite = grid;
        floor.drawMode = SpriteDrawMode.Tiled;
        floor.size = Vector2.one * MapSize;
        var unityGrid = root.AddComponent<Grid>();
        unityGrid.cellSize = Vector3.one;

        // 바위 경로를 정사각형 셀로 연결하고 생성 지점과 상자의 공간 확보
        var rocks = new List<BoxCollider2D>();
        var occupied = new HashSet<Vector2>();

        foreach (string path in RockPaths)
        {
            Vector2[] points = ReadPoints(path);

            for (int index = 0; index < points.Length; index++)
            {
                Vector2 from = index == 0 ? points[index] : points[index - 1];
                Vector2 to = points[index];
                int steps = Mathf.RoundToInt(Mathf.Max(Mathf.Abs(to.x - from.x), Mathf.Abs(to.y - from.y)));

                for (int step = 0; step <= steps; step++)
                {
                    Vector2 cell = Snap(Vector2.Lerp(from, to, steps > 0 ? (float)step / steps : 0f));

                    if (IsReserved(cell, reserved) || !occupied.Add(cell))
                    {
                        continue;
                    }

                    SpriteRenderer rock = CreateSquare($"Rock_{rocks.Count + 1:000}", terrain, cell, Vector2.one, RockColor, square, -1);
                    rocks.Add(rock.gameObject.AddComponent<BoxCollider2D>());
                }
            }
        }

        // 모든 수풀을 같은 두 칸 크기의 녹색 사각형 묶음으로 표시
        int bushIndex = 0;

        foreach (Vector2 point in ReadPoints(BushPixels))
        {
            Vector2 cell = new Vector2(Mathf.Round(point.x), Mathf.Round(point.y));
            var size = Vector2.one * 2f;

            if (IsReserved(cell, reserved) || occupied.Contains(Snap(cell)))
            {
                size = Vector2.one;
                cell = point;
            }

            CreateSquare($"Bush_{++bushIndex:000}", bushes, cell, size, BushColor, square, -3);
        }

        // 기존 경험치 상자 Prefab을 이미지 번호 순서로 정확히 60개 배치
        for (int index = 0; index < boxPoints.Length; index++)
        {
            GameObject box = (GameObject)PrefabUtility.InstantiatePrefab(boxPrefab, boxes);
            box.name = $"ExperienceBox_C{index + 1:00}";
            box.transform.position = boxPoints[index];
        }

        Transform[] startReferences = CreateMarkers(starts, startPoints, "Start", new Color32(224, 58, 143, 255), square, font);
        Transform[] respawnReferences = CreateMarkers(respawns, respawnPoints, "R", new Color32(30, 201, 220, 255), square, font);

        // 게임 맵 컴포넌트에 실제 씬 객체 참조 저장
        var mapSettings = new SerializedObject(map);
        SetReferences(mapSettings.FindProperty("startPoints"), startReferences);
        SetReferences(mapSettings.FindProperty("respawnPoints"), respawnReferences);
        SetReferences(mapSettings.FindProperty("rocks"), rocks.ToArray());
        mapSettings.FindProperty("mapSize").floatValue = MapSize;
        mapSettings.ApplyModifiedPropertiesWithoutUndo();
        CreateBoundary(root.transform, square);
        ConfigureCamera();
        CreateHud(font);
        NetworkObjectPostprocessor.BakeScene(scene);
        EditorSceneManager.SaveScene(scene);

        // 빌드 목록과 기존 세션 설정에 GamePlay 경로 등록
        ConfigureEntryScenes();
        var buildScenes = new List<EditorBuildSettingsScene>(EditorBuildSettings.scenes);

        if (!buildScenes.Exists(entry => entry.path == ScenePath))
        {
            buildScenes.Add(new EditorBuildSettingsScene(ScenePath, true));
        }

        EditorBuildSettings.scenes = buildScenes.ToArray();
        AssetDatabase.SaveAssets();
        EditorSceneManager.OpenScene(ScenePath, OpenSceneMode.Single);
        Debug.Log("GAMEPLAY_MAP_BUILT: 64x64 grid, 60 boxes, 15 starts, 15 respawns");
    }


    // 이미지 맵 영역을 정사각형 월드 좌표로 정규화
    private static Vector2[] ReadPoints(string text)
    {
        // 우측 안내판을 제외한 이미지 좌표를 셀 중심에 스냅
        string[] pairs = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var points = new Vector2[pairs.Length];

        for (int index = 0; index < pairs.Length; index++)
        {
            string[] pair = pairs[index].Split(',');
            float x = float.Parse(pair[0], CultureInfo.InvariantCulture);
            float y = float.Parse(pair[1], CultureInfo.InvariantCulture);
            points[index] = Snap(new Vector2((x - ImageLeft) / ImageWidth * MapSize - MapSize * 0.5f,
                MapSize * 0.5f - (y - ImageTop) / ImageHeight * MapSize));
        }

        return points;
    }


    // 한 칸 사각형의 중심 좌표로 정렬
    private static Vector2 Snap(Vector2 point)
    {
        // 그리드 선 사이의 중심으로 반올림
        return new Vector2(Mathf.Round(point.x - 0.5f) + 0.5f, Mathf.Round(point.y - 0.5f) + 0.5f);
    }


    // 상자와 생성 지점의 이동 공간 확보 여부 확인
    private static bool IsReserved(Vector2 cell, List<Vector2> points)
    {
        // 대각선의 접촉까지 포함해 주요 지점 주변 한 칸 보호
        return points.Exists(point => Mathf.Abs(point.x - cell.x) < 1.1f && Mathf.Abs(point.y - cell.y) < 1.1f);
    }


    // 편집하기 쉬운 역할별 씬 부모 생성
    private static Transform CreateGroup(string name, Transform parent)
    {
        // 월드 좌표 원점을 유지하는 부모 구성
        var group = new GameObject(name);
        group.transform.SetParent(parent, false);
        return group.transform;
    }


    // 단색 기본 사각형 스프라이트 표시
    private static SpriteRenderer CreateSquare(string name, Transform parent, Vector2 position, Vector2 size,
        Color color, Sprite sprite, int sortingOrder)
    {
        // 기존 기본 흰색 사각형의 크기를 월드 크기로 정규화
        SpriteRenderer renderer = new GameObject(name, typeof(SpriteRenderer)).GetComponent<SpriteRenderer>();
        renderer.transform.SetParent(parent, false);
        renderer.transform.position = position;
        renderer.transform.localScale = new Vector3(size.x / sprite.bounds.size.x, size.y / sprite.bounds.size.y, 1f);
        renderer.sprite = sprite;
        renderer.color = color;
        renderer.sortingOrder = sortingOrder;
        return renderer;
    }


    // 중복 없는 번호를 가진 시작점과 부활점 생성
    private static Transform[] CreateMarkers(Transform parent, Vector2[] positions, string prefix, Color color,
        Sprite square, TMP_FontAsset font)
    {
        // 표시 사각형과 실제 생성 좌표를 같은 Transform으로 사용
        var points = new Transform[positions.Length];

        for (int index = 0; index < positions.Length; index++)
        {
            string label = prefix == "Start" ? $"{index + 1:00}" : $"R{index + 1:00}";
            SpriteRenderer marker = CreateSquare($"{prefix}_{index + 1:00}", parent, positions[index], Vector2.one,
                color, square, -2);
            points[index] = marker.transform;
            var text = new GameObject("Label", typeof(TextMeshPro)).GetComponent<TextMeshPro>();
            text.transform.SetParent(marker.transform, false);
            text.font = font;
            text.text = label;
            text.fontSize = prefix == "Start" ? 4f : 3.3f;
            text.alignment = TextAlignmentOptions.Center;
            text.color = Color.white;
            text.rectTransform.sizeDelta = Vector2.one;
            text.GetComponent<MeshRenderer>().sortingOrder = -1;
        }

        return points;
    }


    // SerializedObject 배열에 실제 Unity 객체 참조 기록
    private static void SetReferences<T>(SerializedProperty property, T[] values) where T : UnityEngine.Object
    {
        // Inspector 배열 순서와 이미지 번호 순서 일치
        property.arraySize = values.Length;

        for (int index = 0; index < values.Length; index++)
        {
            property.GetArrayElementAtIndex(index).objectReferenceValue = values[index];
        }
    }


    // 맵 끝을 구분하는 사각형 외곽 표시
    private static void CreateBoundary(Transform parent, Sprite square)
    {
        // 이동 경계와 같은 가로 세로 크기의 외곽선 구성
        Color color = new Color32(38, 51, 70, 255);
        CreateSquare("BoundaryTop", parent, new Vector2(0f, 32.1f), new Vector2(64.4f, 0.2f), color, square, -1);
        CreateSquare("BoundaryBottom", parent, new Vector2(0f, -32.1f), new Vector2(64.4f, 0.2f), color, square, -1);
        CreateSquare("BoundaryLeft", parent, new Vector2(-32.1f, 0f), new Vector2(0.2f, 64f), color, square, -1);
        CreateSquare("BoundaryRight", parent, new Vector2(32.1f, 0f), new Vector2(0.2f, 64f), color, square, -1);
    }


    // 기존 카메라를 2D 플레이어 추적 카메라로 설정
    private static void ConfigureCamera()
    {
        // 씬 직접 편집 시에는 전체 맵이 보이는 시야 저장
        Camera camera = Camera.main;
        camera.orthographic = true;
        camera.orthographicSize = 34f;
        camera.transform.position = new Vector3(0f, 0f, -10f);
        camera.clearFlags = CameraClearFlags.SolidColor;
        camera.backgroundColor = new Color32(29, 37, 50, 255);
        camera.gameObject.AddComponent<WaitRoomCameraFollow>();
    }


    // 게임 씬에서 기존 증강 선택과 부활 UI를 사용할 Canvas 구성
    private static void CreateHud(TMP_FontAsset font)
    {
        // UI 입력과 해상도별 화면 배율 설정
        new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
        var canvasObject = new GameObject("GamePlayCanvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        Canvas canvas = canvasObject.GetComponent<Canvas>();
        canvas.renderMode = RenderMode.ScreenSpaceOverlay;
        CanvasScaler scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1280f, 720f);
        var countdown = new GameObject("RespawnCountdown", typeof(TextMeshProUGUI)).GetComponent<TextMeshProUGUI>();
        countdown.transform.SetParent(canvas.transform, false);
        // HP 숫자와 같은 글꼴과 검은 외곽선에 빨간 내부 색상 적용
        countdown.font = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>("Assets/Fonts/BlackHanSans-Regular SDF.asset");
        countdown.fontSharedMaterial = AssetDatabase.LoadAssetAtPath<Material>(
            "Assets/Fonts/BlackHanSans-Regular SDF - Black Outline.mat");
        countdown.fontStyle = FontStyles.Bold;
        countdown.characterSpacing = -10f;
        countdown.characterHorizontalScale = 0.9f;
        countdown.color = new Color32(255, 38, 38, 255);
        countdown.fontSize = 64f;
        countdown.alignment = TextAlignmentOptions.Midline;
        countdown.raycastTarget = false;
        countdown.rectTransform.sizeDelta = new Vector2(160f, 76f);
        countdown.gameObject.SetActive(false);
        var settings = new SerializedObject(canvasObject.AddComponent<GamePlayHud>());
        settings.FindProperty("canvas").objectReferenceValue = canvas;
        settings.FindProperty("font").objectReferenceValue = font;
        settings.FindProperty("respawnCountdown").objectReferenceValue = countdown;
        settings.FindProperty("rerollIcon").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Art/Augment/Reroll.png");
        settings.FindProperty("leaderboardPanel").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Art/GamePlay/Hud/LeaderboardPanel.png");
        settings.FindProperty("localRankRow").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Art/GamePlay/Hud/LocalRankRow.png");
        settings.FindProperty("timerPlate").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<Sprite>("Assets/Art/GamePlay/Hud/TimerPlate.png");
        settings.FindProperty("numberFont").objectReferenceValue = countdown.font;

        // 순위 순서대로 1위부터 3위 메달 연결
        SerializedProperty medals = settings.FindProperty("rankMedals");
        medals.arraySize = 3;

        for (int index = 0; index < medals.arraySize; index++)
        {
            medals.GetArrayElementAtIndex(index).objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<Sprite>($"Assets/Art/GamePlay/Hud/RankMedal{index + 1}.png");
        }

        settings.FindProperty("resultView").objectReferenceValue = CreateResultView(canvasObject, font, countdown, medals);
        settings.FindProperty("augmentCardLibrary").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<AugmentCardLibrary>("Assets/Settings/AugmentCardLibrary.asset");
        settings.ApplyModifiedPropertiesWithoutUndo();
    }


    // 경기 종료 결과창의 도감과 글자 및 아트 참조 연결
    private static MatchResultView CreateResultView(GameObject canvas, TMP_FontAsset font, TMP_Text numbers, SerializedProperty medals)
    {
        // HUD와 같은 Canvas에 두고 숫자 글꼴과 메달 공유
        MatchResultView view = canvas.AddComponent<MatchResultView>();
        var settings = new SerializedObject(view);
        settings.FindProperty("canvas").objectReferenceValue = canvas.transform;
        settings.FindProperty("font").objectReferenceValue = font;
        settings.FindProperty("numberFont").objectReferenceValue = numbers.font;
        settings.FindProperty("catalog").objectReferenceValue =
            AssetDatabase.LoadAssetAtPath<CharacterCatalog>("Assets/Prefabs/CharacterCatalog.prefab");

        foreach ((string property, string file) in new[] { ("tablePlate", "ResultTable"), ("podiumPlate", "ResultPodium"),
            ("fill", "ResultFill"), ("localRow", "ResultLocalRow"), ("lobbyButton", "LobbyButton") })
        {
            settings.FindProperty(property).objectReferenceValue =
                AssetDatabase.LoadAssetAtPath<Sprite>($"Assets/Art/GamePlay/Hud/{file}.png");
        }

        // HUD에 연결한 메달 순서를 결과창에도 동일하게 적용
        SerializedProperty resultMedals = settings.FindProperty("rankMedals");
        resultMedals.arraySize = medals.arraySize;

        for (int index = 0; index < medals.arraySize; index++)
        {
            resultMedals.GetArrayElementAtIndex(index).objectReferenceValue =
                medals.GetArrayElementAtIndex(index).objectReferenceValue;
        }

        settings.ApplyModifiedPropertiesWithoutUndo();
        return view;
    }


    // 기존 진입 씬에 게임 시작 경로 설정
    private static void ConfigureEntryScenes()
    {
        // 실제 실행 경로가 같은 게임 씬을 가리키도록 두 진입점에 경로 저장
        foreach (string path in new[] { "Assets/Scenes/Start.unity", "Assets/Scenes/MainMenu.unity" })
        {
            Scene scene = EditorSceneManager.OpenScene(path, OpenSceneMode.Single);

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                SharedSession session = root.GetComponentInChildren<SharedSession>(true);

                if (session == null)
                {
                    continue;
                }

                var settings = new SerializedObject(session);
                settings.FindProperty("gameScenePath").stringValue = ScenePath;
                settings.ApplyModifiedPropertiesWithoutUndo();
            }

            EditorSceneManager.SaveScene(scene);
        }
    }
}
