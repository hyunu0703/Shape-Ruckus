using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// 대기실 캐릭터 위에 체력과 닉네임 및 로컬 탄약을 표시
/// </summary>
[DefaultExecutionOrder(20)]
public sealed class WaitRoomPlayerHud : MonoBehaviour
{
    // 상태 데이터와 월드 공간 표시 에셋
    [SerializeField] private WaitRoomPlayerHealth health;
    [SerializeField] private WaitRoomPlayerShooting shooting;
    [SerializeField] private PlayerRoomState player;
    [SerializeField] private Sprite barSprite;
    [SerializeField] private TMP_FontAsset nicknameFont;

    // 캐릭터 기준 체력바 위치와 크기
    private const float HealthOffset = 0.87f;
    private const float BackgroundWidth = 1.50f;
    private const float BackgroundHeight = 0.22f;
    private const float FillWidth = 1.40f;
    private const float FillHeight = 0.14f;
    private const float HealthFontSize = 2.6f;
    private const float HealthTextOutline = 0.20f;
    private static readonly Color BarBackground = new(0.08f, 0.12f, 0.16f);

    // 탄약 칸 위치와 채움 색상
    private const float AmmoOffset = 0.62f;
    private const float AmmoWidth = 0.34f;
    private const float AmmoHeight = 0.09f;
    private const float AmmoGap = 0.05f;
    private const float AmmoFillWidth = 0.31f;
    private const float AmmoFillHeight = 0.065f;
    private static readonly Color AmmoReady = new(1f, 0.65f, 0.20f);
    private static readonly Color AmmoCharging = new(0.62f, 0.62f, 0.62f);
    private static readonly Color AmmoEmpty = new(0.24f, 0.28f, 0.34f);

    // 닉네임 위치와 최대 글자 크기
    private const float NicknameOffset = 1.20f;
    private const float NicknameFontSize = 2.6f;

    // 상태를 적용할 표시 객체와 최신 닉네임
    private SpriteRenderer background;
    private SpriteRenderer fill;
    private readonly SpriteRenderer[] ammoParts = new SpriteRenderer[WaitRoomPlayerShooting.MaxAmmo];
    private readonly SpriteRenderer[] ammoFills = new SpriteRenderer[WaitRoomPlayerShooting.MaxAmmo];
    private TextMeshPro nicknameLabel;
    private TextMeshPro healthLabel;
    private NetworkString<_32> displayedNickname;


    // 대기실 외형 위에 상태 표시 구성
    private void Awake()
    {
        // 상태나 표시 에셋 참조가 빠진 경우 이 컴포넌트만 중단
        if (this.health == null || this.shooting == null || this.player == null ||
            this.barSprite == null || this.nicknameFont == null)
        {
            Debug.LogError("WaitRoomPlayerHud의 상태 또는 표시 에셋 참조 누락", this);
            enabled = false;
            return;
        }

        // 어두운 테두리와 왼쪽에 고정된 초록 게이지 생성
        this.background = CreateBarPart("Health Background", BarBackground, 2);
        this.background.transform.localPosition = new Vector3(0f, HealthOffset, 0f);
        this.background.transform.localScale = new Vector3(BackgroundWidth, BackgroundHeight, 1f);
        this.fill = CreateBarPart("Health Fill", new Color(0.43f, 0.92f, 0.28f), 3);
        this.healthLabel = CreateLabel("Health Value", HealthOffset, HealthFontSize);
        this.healthLabel.color = Color.white;
        this.healthLabel.fontStyle = FontStyles.Bold;
        this.healthLabel.outlineColor = Color.black;
        this.healthLabel.outlineWidth = HealthTextOutline;
        this.nicknameLabel = CreateLabel("Player Nickname", NicknameOffset, NicknameFontSize);
    }


    // 최신 체력과 탄약 및 닉네임 반영
    private void LateUpdate()
    {
        // 대기실에서만 표시하고 로컬 캐릭터에만 탄약 표시
        bool showHud = this.health.IsInWaitRoom;
        this.background.enabled = showHud;
        this.nicknameLabel.enabled = showHud;
        this.healthLabel.enabled = showHud;
        UpdateAmmo(showHud && this.shooting.HasLocalControl);

        if (!showHud)
        {
            this.fill.enabled = false;
            return;
        }

        // 왼쪽 끝을 고정하고 오른쪽 끝부터 체력 감소 표시
        float width = FillWidth * this.health.HealthFraction;
        this.fill.enabled = width > 0f;
        this.fill.transform.localPosition = new Vector3((width - FillWidth) * 0.5f, HealthOffset, 0f);
        this.fill.transform.localScale = new Vector3(width, FillHeight, 1f);
        this.healthLabel.SetText("{0:0}", this.health.CurrentHealth);

        // 네트워크 닉네임이 도착하거나 바뀔 때만 표시 문자열 변환
        NetworkString<_32> nickname = this.player.Nickname;

        if (!this.displayedNickname.Equals(nickname))
        {
            this.displayedNickname = nickname;
            this.nicknameLabel.text = nickname.ToString();
        }
    }


    // 로컬 탄약의 칸별 표시 갱신
    private void UpdateAmmo(bool showAmmo)
    {
        // 완충된 칸 수와 다음 한 칸의 진행률로 각 너비 계산
        int readyAmmo = showAmmo ? this.shooting.AmmoCount : 0;
        float ammo = showAmmo ? readyAmmo + this.shooting.ReloadProgress : 0f;

        // 로컬 캐릭터에게 필요한 칸만 첫 표시 시 생성
        for (int index = 0; index < this.ammoParts.Length; index++)
        {
            SpriteRenderer part = this.ammoParts[index];

            if (part == null)
            {
                if (!showAmmo)
                {
                    continue;
                }

                part = CreateBarPart($"Ammo Slot {index + 1}", AmmoEmpty, 2);
                float x = (index - (this.ammoParts.Length - 1) * 0.5f) * (AmmoWidth + AmmoGap);
                part.transform.localPosition = new Vector3(x, AmmoOffset, 0f);
                part.transform.localScale = new Vector3(AmmoWidth, AmmoHeight, 1f);
                this.ammoParts[index] = part;
                this.ammoFills[index] = CreateBarPart($"Ammo Fill {index + 1}", AmmoCharging, 3);
            }

            // 충전 중에는 회색으로 채우고 완충된 칸은 주황색으로 표시
            SpriteRenderer ammoFill = this.ammoFills[index];
            float width = AmmoFillWidth * Mathf.Clamp01(ammo - index);
            float xOffset = (width - AmmoFillWidth) * 0.5f;
            part.enabled = showAmmo;
            ammoFill.enabled = showAmmo && width > 0f;
            ammoFill.color = index < readyAmmo ? AmmoReady : AmmoCharging;
            ammoFill.transform.localPosition = part.transform.localPosition + new Vector3(xOffset, 0f, 0f);
            ammoFill.transform.localScale = new Vector3(width, AmmoFillHeight, 1f);
        }
    }


    // 캐릭터 기준 높이에 가운데 정렬 텍스트 구성
    private TextMeshPro CreateLabel(string labelName, float height, float fontSize)
    {
        // 체력 수치와 닉네임에 기존 폰트와 표시 순서 적용
        var label = new GameObject(labelName);
        label.transform.SetParent(transform, false);
        label.transform.localPosition = new Vector3(0f, height, 0f);
        var text = label.AddComponent<TextMeshPro>();
        text.font = this.nicknameFont;
        text.fontSize = fontSize;
        text.alignment = TextAlignmentOptions.Center;
        text.textWrappingMode = TextWrappingModes.NoWrap;
        text.richText = false;
        text.sortingOrder = 4;
        text.text = string.Empty;
        text.enabled = false;
        return text;
    }


    // 캐릭터를 따라갈 게이지 스프라이트 생성
    private SpriteRenderer CreateBarPart(string partName, Color color, int sortingOrder)
    {
        // 첫 체력 갱신 전 잘못된 크기로 표시되지 않도록 숨김
        var part = new GameObject(partName);
        part.transform.SetParent(transform, false);
        var render = part.AddComponent<SpriteRenderer>();
        render.sprite = this.barSprite;
        render.color = color;
        render.sortingOrder = sortingOrder;
        render.enabled = false;
        return render;
    }
}
