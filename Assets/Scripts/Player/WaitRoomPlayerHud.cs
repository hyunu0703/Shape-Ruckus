using Fusion;
using TMPro;
using UnityEngine;

/// <summary>
/// 대기실 캐릭터와 경험치 박스의 체력과 피해 수치 및 캐릭터 정보와 박스 재생성 타이머 표시
/// </summary>
[DefaultExecutionOrder(20)]
public sealed class WaitRoomPlayerHud : MonoBehaviour
{
    // 상태 데이터와 월드 공간 표시 에셋
    [SerializeField] private WaitRoomPlayerHealth health;
    [SerializeField] private WaitRoomPlayerShooting shooting;
    [SerializeField] private PlayerRoomState player;
    [SerializeField] private string fixedNickname;
    [SerializeField] private Sprite barSprite;
    [SerializeField] private TMP_FontAsset nicknameFont;
    [SerializeField] private TMP_FontAsset healthFont;
    [SerializeField] private Material healthMaterialPreset;
    [SerializeField] private Material nicknameMaterialPreset;

    // 플레이어의 원형 레벨 배지 외형과 표시 객체
    [SerializeField] private Sprite levelDiscSprite;
    private WaitRoomLevelBadge levelBadge;

    // 캐릭터 대신 표시할 경험치 박스의 상태
    [SerializeField] private ExperienceBox experienceBox;

    // 체력바와 플레이어 공격 게이지의 가로 및 세로 배율
    [SerializeField] private Vector2 healthBarScale = new(1.3f, 1.2f);
    [SerializeField] private Vector2 attackGaugeScale = Vector2.one;
    private const float MinimumGaugeScale = 0.1f;

    // 캐릭터 기준 체력바 위치와 크기
    private const float HealthOffset = 0.87f;
    private const float RemoteHealthOffset = 0.74f;
    private const float BackgroundWidth = 1.50f;
    private const float BackgroundHeight = 0.22f;
    private const float FillWidth = 1.40f;
    private const float FillHeight = 0.14f;
    private const float HealthFontSize = 3.96f;
    private const float NumericCharacterSpacing = -10f;
    private const float NumericCharacterHorizontalScale = 0.9f;
    private static readonly Color BarBackground = new(0.08f, 0.12f, 0.16f);

    // 레벨업 시 HP 숫자의 최대 확대 배율
    private const float HealthPopPeakScale = 1.20f;

    // 예측 피해 취소와 회복 시 체력바가 튀지 않도록 올라가는 방향만 초당 비율로 보정
    private const float HealthBarRecoverySpeed = 1.5f;
    private float shownHealthFraction = 1f;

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
    private const float NicknameOffset = 1.35f;
    private const float NicknameFontSize = 2.8f;

    // 닉네임 위 피해 수치 표시 간격과 수명
    private const int MaxDamageLabels = 5;
    private const float DamageFontSize = 5f;
    private const float DamageOffset = DamageFontSize * (0.28f / 2.6f);
    private const float DamageSpacing = DamageFontSize * (0.26f / 2.6f);
    private const double DamageLifetime = 0.5;
    private const double DamageFadeTime = 0.35;
    private const float DamagePopTime = 0.14f;
    private const float DamagePopScale = 1.35f;
    private const float DamageShiftTime = 0.12f;
    private static readonly Color DamageColor = new(1f, 0.25f, 0.25f);

    // 상태를 적용할 표시 객체와 최신 닉네임
    private SpriteRenderer background;
    private SpriteRenderer fill;

    // 체력바 위 보호막과 사망 폭발 예고의 월드 표시
    private const int ExplosionSegments = 48;
    private const float ExplosionLineWidth = 0.045f;
    private SpriteRenderer shieldFill;
    private LineRenderer explosionRing;
    private readonly SpriteRenderer[] ammoParts = new SpriteRenderer[WaitRoomPlayerShooting.MaxSupportedAmmo];
    private readonly SpriteRenderer[] ammoFills = new SpriteRenderer[WaitRoomPlayerShooting.MaxSupportedAmmo];
    private TextMeshPro nicknameLabel;
    private TextMeshPro healthLabel;
    private NetworkString<_32> displayedNickname;
    private readonly DamageLabel[] damageLabels = new DamageLabel[MaxDamageLabels];
    private float damageAnchor = NicknameOffset;

    /// <summary>
    /// 재사용하는 피해 텍스트와 사라질 시간
    /// </summary>
    private struct DamageLabel
    {
        // 화면 표시 객체와 보정할 탄환 식별자 및 종료 시각
        public TextMeshPro Text;
        public int ShotId;
        public int Damage;
        public double ExpiresAt;
    }


    // 대기실 외형 위에 상태 표시 구성
    private void Awake()
    {
        // 상태나 표시 에셋 참조가 빠진 경우 이 컴포넌트만 중단
        bool isBoxHud = this.experienceBox != null;
        bool isFixedTarget = !string.IsNullOrWhiteSpace(this.fixedNickname);

        if (this.barSprite == null || this.nicknameFont == null ||
            this.healthFont == null || this.healthMaterialPreset == null ||
            (!isBoxHud && (this.health == null || this.nicknameMaterialPreset == null || (!isFixedTarget && (this.shooting == null || this.player == null)))))
        {
            Debug.LogError("WaitRoomPlayerHud의 상태 또는 표시 에셋 참조 누락", this);
            enabled = false;
            return;
        }

        // 어두운 테두리와 왼쪽에 고정된 초록 게이지 생성
        this.background = CreateBarPart("Health Background", BarBackground, 2);
        this.background.transform.localPosition = new Vector3(0f, HealthOffset, 0f);
        this.fill = CreateBarPart("Health Fill", new Color(0.43f, 0.92f, 0.28f), 3);

        if (!isBoxHud)
        {
            // 초록 체력 위에 흰 보호막을 겹치도록 표시 순서 설정
            this.shieldFill = CreateBarPart("Shield Fill", Color.white, 4);
            this.shieldFill.enabled = false;
            var warning = new GameObject("Explosion Warning");
            warning.transform.SetParent(transform, false);
            this.explosionRing = warning.AddComponent<LineRenderer>();
            this.explosionRing.sharedMaterial = this.fill.sharedMaterial;
            this.explosionRing.useWorldSpace = false;
            this.explosionRing.loop = true;
            this.explosionRing.widthMultiplier = ExplosionLineWidth;
            this.explosionRing.positionCount = ExplosionSegments;
            this.explosionRing.sortingOrder = 5;
            this.explosionRing.startColor = new Color(1f, 0.35f, 0.1f);
            this.explosionRing.endColor = this.explosionRing.startColor;
            this.explosionRing.enabled = false;

            for (int index = 0; index < ExplosionSegments; index++)
            {
                float angle = index * Mathf.PI * 2f / ExplosionSegments;
                this.explosionRing.SetPosition(index, new Vector3(Mathf.Cos(angle), Mathf.Sin(angle), 0f) *
                    SilverAugmentCatalog.ExplosionRadius);
            }
        }

        // 모든 대상의 체력 수치에 공통 폰트와 외곽선 적용
        this.healthLabel = CreateLabel("Health Value", HealthOffset, HealthFontSize);
        this.healthLabel.font = this.healthFont;
        this.healthLabel.fontSharedMaterial = this.healthMaterialPreset;
        this.healthLabel.fontStyle = FontStyles.Bold;
        this.healthLabel.color = Color.white;
        this.healthLabel.characterSpacing = NumericCharacterSpacing;
        this.healthLabel.characterHorizontalScale = NumericCharacterHorizontalScale;
        this.healthLabel.alignment = TextAlignmentOptions.MidlineGeoAligned;

        // 상자 피해 숫자의 기준 높이 설정
        if (isBoxHud)
        {
            this.damageAnchor = RemoteHealthOffset;
            return;
        }

        // 닉네임 전용 폰트와 체력 수치와 같은 두께의 검은 외곽선 적용
        this.nicknameLabel = CreateLabel("Player Nickname", NicknameOffset, NicknameFontSize);
        this.nicknameLabel.fontSharedMaterial = this.nicknameMaterialPreset;
        this.nicknameLabel.color = Color.white;
        this.nicknameLabel.fontStyle = FontStyles.Bold;
        this.nicknameLabel.text = this.fixedNickname ?? string.Empty;

        // 플레이어만 체력바 옆에 레벨 배지 표시
        if (this.player != null)
        {
            if (this.levelDiscSprite == null)
            {
                Debug.LogError("WaitRoomPlayerHud의 레벨 배지 스프라이트 참조 누락", this);
                return;
            }

            this.levelBadge = new WaitRoomLevelBadge(transform, this.healthLabel, this.levelDiscSprite);
        }
    }


    // 체력 컴포넌트의 피해 표시와 보정 구독
    private void OnEnable()
    {
        // HUD가 표시하는 대상의 피해 통지만 구독
        if (this.experienceBox != null)
        {
            this.experienceBox.DamageDisplayed += ShowDamage;
        }
        else if (this.health != null)
        {
            this.health.DamageDisplayed += ShowDamage;
        }
    }


    // 피해 표시 구독과 남아 있는 텍스트 정리
    private void OnDisable()
    {
        // 비활성화된 HUD에 후속 피해 이벤트 전달 차단
        if (this.experienceBox != null)
        {
            this.experienceBox.DamageDisplayed -= ShowDamage;
        }
        else if (this.health != null)
        {
            this.health.DamageDisplayed -= ShowDamage;
        }

        UpdateDamageLabels(false, 0f);
        this.levelBadge?.SetVisible(false);

        if (this.shieldFill != null)
        {
            this.shieldFill.enabled = false;
            this.explosionRing.enabled = false;
        }

        // 비활성화 시 진행 중이던 숫자 확대 초기화
        if (this.healthLabel != null)
        {
            this.healthLabel.rectTransform.localScale = Vector3.one;
        }
    }


    // 최신 체력과 탄약 및 닉네임 반영
    private void LateUpdate()
    {
        // 모든 대상의 체력바에 인스펙터 배율 적용
        var healthScale = Vector2.Max(this.healthBarScale, Vector2.one * MinimumGaugeScale);

        // 파괴된 박스는 체력바 대신 재생성 타이머를 표시하고 마지막 피해 숫자는 수명만큼 유지
        if (this.experienceBox != null)
        {
            int currentHealth = this.experienceBox.CurrentHealth;

            if (currentHealth > 0)
            {
                UpdateHealthBar(true, currentHealth, currentHealth / (float)ExperienceBox.MaxHealth,
                    RemoteHealthOffset, healthScale);
            }
            else
            {
                UpdateRespawnTimer(this.experienceBox.RespawnSeconds);
            }

            UpdateDamageLabels(this.experienceBox.IsAvailable, this.damageAnchor);
            return;
        }

        // 전투 씬의 사망 폭발 예고와 플레이어 HUD 갱신
        UpdateExplosionWarning();

        // 몸체와 동일한 은신 조건으로 닉네임과 체력 및 경험치 배지 표시 제어
        bool showHud = this.health.IsInWaitRoom && !this.health.IsDead && !this.health.IsPredictedDead &&
            !this.health.IsHiddenInBush;
        bool hasLocalControl = this.shooting != null && this.shooting.HasLocalControl;
        bool showAmmo = showHud && hasLocalControl;
        this.nicknameLabel.enabled = showHud;
        var ammoScale = Vector2.Max(this.attackGaugeScale, Vector2.one * MinimumGaugeScale);
        UpdateAmmo(showAmmo, ammoScale);

        // 로컬과 상대의 체력바 높이를 따로 적용하고 닉네임 간격 유지
        float healthHeightIncrease = BackgroundHeight * Mathf.Max(0f, healthScale.y - 1f) * 0.5f;
        float ammoHeightIncrease = AmmoHeight * Mathf.Max(0f, ammoScale.y - 1f) * 0.5f;
        float healthOffset = showAmmo ? HealthOffset + healthHeightIncrease + ammoHeightIncrease : RemoteHealthOffset;

        // 숨김 중에는 네트워크 상태를 읽지 않고 가득 찬 값으로 두어 다시 표시할 때 현재 체력까지 즉시 감소
        if (!showHud)
        {
            this.shownHealthFraction = 1f;
        }
        else
        {
            // 피해는 즉시 줄여 반응성을 유지하고 예측 취소나 회복만 부드럽게 채움
            float targetFraction = this.health.DisplayHealthFraction;
            this.shownHealthFraction = targetFraction < this.shownHealthFraction
                ? targetFraction
                : Mathf.MoveTowards(this.shownHealthFraction, targetFraction, HealthBarRecoverySpeed * Time.deltaTime);
        }

        UpdateHealthBar(showHud, showHud ? this.health.DisplayHealth : 0,
            showHud ? this.shownHealthFraction : 0f, healthOffset, healthScale);
        UpdateShieldBar(showHud, healthOffset, healthScale);
        this.levelBadge?.SetVisible(showHud);

        // 본인 은신 상태에 캐릭터와 같은 배율을 적용하고 피격 노출 및 풀 이탈 시 복구
        float opacity = hasLocalControl && this.health.IsConcealedInBush
            ? WaitRoomPlayerMovement.ConcealedAlphaScale : 1f;
        UpdateStatusOpacity(opacity);

        if (!showHud)
        {
            UpdateDamageLabels(false, 0f);
            return;
        }

        this.damageAnchor = healthOffset + (NicknameOffset - HealthOffset) + healthHeightIncrease;
        this.nicknameLabel.transform.localPosition = new Vector3(0f, this.damageAnchor, 0f);
        UpdateDamageLabels(true, this.damageAnchor);

        // 고정 닉네임을 쓰는 허수아비는 플레이어 이름 동기화 생략
        if (this.player == null)
        {
            return;
        }

        // 레벨 숫자와 같은 타이밍에 HP 전용 최대 배율 적용
        if (this.levelBadge != null)
        {
            this.player.GetLevelProgress(out int level, out float progress, out float? levelUpRemaining);
            float popAmount = this.levelBadge.UpdateDisplay(level, progress, levelUpRemaining,
                new Vector2(-BackgroundWidth * healthScale.x * 0.5f, healthOffset), hasLocalControl);
            this.healthLabel.rectTransform.localScale = Vector3.one * Mathf.Lerp(1f, HealthPopPeakScale, popAmount);
        }

        // 네트워크 닉네임이 도착하거나 바뀔 때만 표시 문자열 변환
        NetworkString<_32> nickname = this.player.Nickname;

        if (!this.displayedNickname.Equals(nickname))
        {
            this.displayedNickname = nickname;
            this.nicknameLabel.text = nickname.ToString();
        }
    }


    // 체력바와 닉네임 및 경험치 배지의 투명도 갱신
    private void UpdateStatusOpacity(float alpha)
    {
        // 기존 색상과 게이지 너비를 유지하고 투명도만 교체
        SetBarOpacity(this.background, alpha);
        SetBarOpacity(this.fill, alpha);
        SetBarOpacity(this.shieldFill, alpha);
        this.healthLabel.alpha = alpha;
        this.nicknameLabel.alpha = alpha;
        this.levelBadge?.SetOpacity(alpha);
    }


    // 게이지 스프라이트의 색상을 유지한 채 투명도 적용
    private static void SetBarOpacity(SpriteRenderer bar, float alpha)
    {
        // 매번 기준 투명도를 지정해 은신 중 반복 갱신에 따른 누적 감소 방지
        Color color = bar.color;
        color.a = alpha;
        bar.color = color;
    }


    // 체력바 오른쪽에 겹치는 흰 보호막 표시
    private void UpdateShieldBar(bool showHud, float height, Vector2 scale)
    {
        // 명중 예측에 사용한 보호막과 같은 표시값 조회
        int shield = showHud ? this.health.DisplayShield : 0;
        this.shieldFill.enabled = shield > 0;

        if (shield <= 0)
        {
            return;
        }

        // 최대 체력 기준 너비와 오른쪽 끝 고정으로 왼쪽부터 보호막 소모 표시
        float fullWidth = FillWidth * scale.x;
        float width = fullWidth * Mathf.Clamp01(shield / (float)this.health.MaxHealth);
        this.shieldFill.transform.localPosition = new Vector3((fullWidth - width) * 0.5f, height, 0f);
        this.shieldFill.transform.localScale = new Vector3(width, FillHeight * scale.y, 1f);
    }


    // 사망 중에도 폭발 범위와 예고 진행 표시
    private void UpdateExplosionWarning()
    {
        // 네트워크 예고 시간이 남아 있는 동안 사망 위치에 원형 경고 유지
        float? remaining = this.health.ExplosionRemaining;
        this.explosionRing.enabled = remaining.HasValue && remaining.Value > 0f;

        if (!this.explosionRing.enabled)
        {
            return;
        }

        this.explosionRing.transform.position = this.health.ExplosionPosition;
        float progress = 1f - Mathf.Clamp01(remaining.Value / SilverAugmentCatalog.ExplosionDelay);
        Color color = Color.Lerp(new Color(1f, 0.65f, 0.1f), Color.red, progress);
        this.explosionRing.startColor = color;
        this.explosionRing.endColor = color;
    }


    // 공통 체력바 크기와 남은 체력 수치 갱신
    private void UpdateHealthBar(bool showBar, int healthValue, float healthFraction, float height, Vector2 scale)
    {
        // 숨긴 체력바의 표시 상태만 갱신
        this.background.enabled = showBar;
        this.healthLabel.enabled = showBar;
        this.fill.enabled = showBar && healthFraction > 0f;

        if (!showBar)
        {
            return;
        }

        // 왼쪽 끝을 고정하고 오른쪽 끝부터 체력 감소 표시
        float fullWidth = FillWidth * scale.x;
        float width = fullWidth * healthFraction;
        float backgroundHeight = BackgroundHeight * scale.y;
        this.background.transform.localScale = new Vector3(BackgroundWidth * scale.x, backgroundHeight, 1f);
        this.background.transform.localPosition = new Vector3(0f, height, 0f);
        // 체력바 윗변에 숫자의 시각적 중심 정렬
        this.healthLabel.transform.localPosition = new Vector3(0f, height + backgroundHeight * 0.5f, 0f);
        this.fill.transform.localPosition = new Vector3((width - fullWidth) * 0.5f, height, 0f);
        this.fill.transform.localScale = new Vector3(width, FillHeight * scale.y, 1f);
        this.healthLabel.SetText("{0:0}", healthValue);
    }


    // 파괴된 박스 자리에 재생성까지 남은 초 표시
    private void UpdateRespawnTimer(int seconds)
    {
        // 체력바를 숨기고 같은 폰트와 크기를 위해 체력 숫자 텍스트 재사용
        this.background.enabled = false;
        this.fill.enabled = false;
        this.healthLabel.enabled = seconds > 0;

        if (seconds <= 0)
        {
            return;
        }

        // 박스 중심에 남은 초 배치
        this.healthLabel.transform.localPosition = Vector3.zero;
        this.healthLabel.SetText("{0:0}", seconds);
    }


    // 새 피해 수치 추가 또는 같은 탄환의 기존 표시 보정
    private void ShowDamage(int shotId, int damage, bool isCorrection)
    {
        // 이미 표시 중인 숫자만 수정하고 팝업 애니메이션 재시작 방지
        if (isCorrection)
        {
            CorrectDamageLabel(shotId, damage);
            return;
        }

        // 확정 피해가 없는 일반 명중은 숫자 표시 제외
        if (damage <= 0 && shotId == 0)
        {
            return;
        }

        // 다섯 번째 표시를 재사용하고 기존 피해 수치를 한 칸씩 위로 이동
        DamageLabel label = this.damageLabels[MaxDamageLabels - 1];

        for (int index = MaxDamageLabels - 1; index > 0; index--)
        {
            this.damageLabels[index] = this.damageLabels[index - 1];
        }

        if (label.Text == null)
        {
            label.Text = CreateLabel("Damage Value", 0f, DamageFontSize);
            label.Text.font = this.healthFont;
            label.Text.fontSharedMaterial = this.healthMaterialPreset;
            label.Text.fontStyle = FontStyles.Bold;
            label.Text.characterSpacing = NumericCharacterSpacing;
            label.Text.characterHorizontalScale = NumericCharacterHorizontalScale;
        }

        // 첫 줄에서 큰 빨간색 숫자로 시작하고 기존 숫자는 다음 프레임부터 이동
        label.Text.SetText("-{0:0}", damage);
        label.Text.color = DamageColor;
        label.Text.transform.localPosition = new Vector3(0f, this.damageAnchor + DamageOffset, 0f);
        label.Text.transform.localScale = Vector3.one * DamagePopScale;
        label.ShotId = shotId;
        label.Damage = damage;
        label.ExpiresAt = Time.timeAsDouble + DamageLifetime;
        this.damageLabels[0] = label;
    }


    // 같은 탄환으로 생성한 팝업을 확정 피해로 교체
    private void CorrectDamageLabel(int shotId, int damage)
    {
        // 재사용되거나 만료된 표시에는 지연 응답으로 새 팝업 생성 방지
        for (int index = 0; index < this.damageLabels.Length; index++)
        {
            ref DamageLabel label = ref this.damageLabels[index];

            if (label.ShotId != shotId || label.ExpiresAt <= Time.timeAsDouble)
            {
                continue;
            }

            label.ShotId = 0;

            if (label.Damage != damage)
            {
                label.Damage = damage;
                label.Text.SetText("-{0:0}", damage);
            }

            return;
        }
    }


    // 최신 피해는 아래에 두고 만료 직전 투명도 감소
    private void UpdateDamageLabels(bool showHud, float nicknameOffset)
    {
        // 아직 생성되지 않은 칸은 건너뛰고 기존 칸은 수명에 맞춰 표시
        double now = Time.timeAsDouble;
        int visibleIndex = 0;

        for (int index = 0; index < this.damageLabels.Length; index++)
        {
            DamageLabel label = this.damageLabels[index];

            if (label.Text == null)
            {
                continue;
            }

            double remaining = label.ExpiresAt - now;
            label.Text.enabled = showHud && remaining > 0.0 && label.Damage > 0;

            if (label.Text.enabled)
            {
                // 피해 숫자의 크기와 투명도 및 위치 갱신
                float pop = Mathf.Clamp01((float)(1.0 - (DamageLifetime - remaining) / DamagePopTime));
                var color = DamageColor;
                color.a = Mathf.Clamp01((float)(remaining / DamageFadeTime));
                label.Text.color = color;
                label.Text.transform.localScale = Vector3.one * Mathf.Lerp(1f, DamagePopScale, pop * pop);
                float targetY = nicknameOffset + DamageOffset + visibleIndex * DamageSpacing;
                visibleIndex++;
                float speed = DamageSpacing / DamageShiftTime;
                float y = Mathf.MoveTowards(label.Text.transform.localPosition.y, targetY, speed * Time.deltaTime);
                label.Text.transform.localPosition = new Vector3(0f, y, 0f);
            }
        }
    }


    // 로컬 탄약의 칸별 표시 갱신
    private void UpdateAmmo(bool showAmmo, Vector2 scale)
    {
        // 완충된 칸 수와 다음 한 칸의 진행률로 각 너비 계산
        int readyAmmo = showAmmo ? this.shooting.AmmoCount : 0;
        float ammo = showAmmo ? readyAmmo + this.shooting.ReloadProgress : 0f;
        int capacity = showAmmo ? this.shooting.AmmoCapacity : WaitRoomPlayerShooting.MaxAmmo;

        // 로컬 캐릭터에게 필요한 칸만 첫 표시 시 생성
        for (int index = 0; index < this.ammoParts.Length; index++)
        {
            SpriteRenderer part = this.ammoParts[index];

            if (part == null)
            {
                if (!showAmmo || index >= capacity)
                {
                    continue;
                }

                part = CreateBarPart($"Ammo Slot {index + 1}", AmmoEmpty, 2);
                this.ammoParts[index] = part;
                this.ammoFills[index] = CreateBarPart($"Ammo Fill {index + 1}", AmmoCharging, 3);
            }

            // 충전 중에는 회색으로 채우고 완충된 칸은 주황색으로 표시
            SpriteRenderer ammoFill = this.ammoFills[index];
            float x = (index - (capacity - 1) * 0.5f) * (AmmoWidth + AmmoGap) * scale.x;
            part.transform.localPosition = new Vector3(x, AmmoOffset, 0f);
            part.transform.localScale = new Vector3(AmmoWidth * scale.x, AmmoHeight * scale.y, 1f);
            float fullWidth = AmmoFillWidth * scale.x;
            float width = fullWidth * Mathf.Clamp01(ammo - index);
            float xOffset = (width - fullWidth) * 0.5f;
            part.enabled = showAmmo && index < capacity;
            ammoFill.enabled = showAmmo && index < capacity && width > 0f;
            ammoFill.color = index < readyAmmo ? AmmoReady : AmmoCharging;
            ammoFill.transform.localPosition = part.transform.localPosition + new Vector3(xOffset, 0f, 0f);
            ammoFill.transform.localScale = new Vector3(width, AmmoFillHeight * scale.y, 1f);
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
