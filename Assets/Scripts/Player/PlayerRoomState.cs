using Fusion;
using UnityEngine;

/// <summary>
/// 개별 플레이어 식별 정보와 준비 상태 및 경험치 기반 성장과 증강 선택 관리
/// </summary>
public sealed class PlayerRoomState : NetworkBehaviour
{
    // 플레이어 식별 정보와 닉네임 동기화
    [Networked, OnChangedRender(nameof(OnIdentityChanged))]
    public PlayerRef Player { get; private set; }

    [Networked, OnChangedRender(nameof(OnIdentityChanged))]
    public NetworkString<_32> Nickname { get; private set; }

    // 빠른 매칭에서 봇을 식별하는 1부터 시작하는 슬롯 번호
    [Networked] private int BotSlotNumber { get; set; }
    internal bool IsBot => BotSlotNumber > 0;
    internal int BotSlot => BotSlotNumber - 1;
    internal bool IsLocalHuman => !IsBot && Player == Runner.LocalPlayer;

    // 플레이어 준비 상태 동기화
    [Networked, OnChangedRender(nameof(OnReadyChanged))]
    public NetworkBool IsReady { get; private set; }

    // 경기 진입 및 결과 확인 상태 동기화
    [Networked]
    public NetworkBool IsInGame { get; private set; }

    // 1~18레벨 도달에 필요한 누적 경험치 기준
    private static readonly int[] LevelThresholds = { 0, 1, 3, 5, 7, 9, 11, 14, 17, 20, 24, 28, 33, 38, 44, 50, 57, 64 };
    [Networked]
    public int Experience { get; private set; }

    // 획득 요청 직후 확정 전까지 경험치 게이지에만 먼저 반영하는 예측 획득량
    private const double ExperiencePredictionTimeout = 1.5;
    private int predictedExperienceBase;
    private int predictedExperience;
    private double experiencePredictionExpiresAt;
    private int DisplayExperience => Time.unscaledTimeAsDouble < this.experiencePredictionExpiresAt
        ? Mathf.Max(Experience, this.predictedExperienceBase + this.predictedExperience)
        : Experience;

    // 누적 경험치에서 파생되는 획득 점수
    private const int ScorePerExperience = 500;
    public int Score => (int)System.Math.Min((long)Experience * ScorePerExperience, int.MaxValue);

    // 레벨업 게이지 완주와 숫자 연출이 끝나는 네트워크 시점
    internal const float LevelUpFillDuration = 0.45f;
    internal const float LevelUpHoldDuration = 0.18f;
    internal const float LevelUpPopDuration = 0.30f;
    private const float LevelUpDuration = LevelUpFillDuration + LevelUpHoldDuration + LevelUpPopDuration;
    [Networked, OnChangedRender(nameof(OnConfirmedLevelChanged))]
    private int ConfirmedLevelIndex { get; set; }
    [Networked]
    private TickTimer LevelUpTimer { get; set; }

    // 기준 레벨별 확정 후보와 현재 선택창의 로컬 후보
    private const int AugmentSlotCount = 7;
    private static readonly StartingAugment[] StartingAugments =
    {
        new StartingAugment("파쇄포", 2800, 800, 3f, 1, 10f, bulletSize: 1f,
            healthGrowthPercent: 6, attackGrowthPercent: 4, usesTriangleBullet: true),
        new StartingAugment("산탄포", 2600, 400, 4f, 3, 12f, bulletSize: 0.5f,
            healthGrowthPercent: 5, attackGrowthPercent: 5, bulletSpreadAngle: 15f),
        new StartingAugment("속사포", 2200, 200, 5f, 5, 14f, bulletSize: 0.35f,
            healthGrowthPercent: 4, attackGrowthPercent: 6),
        new StartingAugment("저격포", 1800, 1100, 7f, 1, 16f, bulletSize: 0.3f,
            healthGrowthPercent: 3, attackGrowthPercent: 4)
    };
    private const int LaterAugmentOptionCount = 3;
    private static readonly int[] AugmentLevels = new int[AugmentSlotCount] { 1, 3, 6, 9, 12, 15, 18 };
    [Networked, Capacity(AugmentSlotCount)]
    private NetworkArray<int> SelectedAugments => default;
    private readonly int[] rerollOptions = new int[LaterAugmentOptionCount];
    private readonly bool[] usedRerolls = new bool[LaterAugmentOptionCount];
    private readonly int[] availableCandidates = new int[SilverAugmentCatalog.Count + GoldAugmentCatalog.Count + DiamondAugmentCatalog.Count];
    private int rerollLevel;
    private int lastAugmentSelectionFrame = -1;

    internal bool BlocksCombatInput => this.lastAugmentSelectionFrame == Time.frameCount || GetPendingAugmentLevel() != 0;
    internal event System.Action AugmentSelectionChanged;
    internal StartingAugment SelectedStartingAugment => GetStartingAugment(SelectedAugments[0]);

    // 선택 원본에서 파생되는 실버 일시 효과 소유자
    internal SilverAugmentState SilverAugments { get; private set; }

    // 골드 일시 효과와 경기 중 영구 체력 성장 중첩
    internal GoldAugmentState GoldAugments { get; private set; }
    [Networked]
    internal int FeastStacks { get; private set; }

    // 다이아 일시 효과와 영구 공격 성장 및 상대별 방어 상태
    internal DiamondAugmentState DiamondAugments { get; private set; }
    [Networked]
    internal int AdaptationStacks { get; private set; }
    [Networked]
    internal NetworkBehaviourId DuelTarget { get; private set; }
    [Networked]
    private TickTimer DuelTimer { get; set; }
    [Networked]
    internal NetworkBool IsSurrounded { get; private set; }

    // 상태 권한 승계 후에도 이어지는 캐릭터 단위 증강 발동 시각
    [Networked, Capacity((int)AugmentCooldown.Count)]
    private NetworkArray<double> AugmentReadyTimes => default;

    // 도달한 레벨에 따른 최대 체력 및 공격력 상승률
    private const int BonusLevelInterval = 3;
    private const int BonusGrowthMultiplier = 2;
    private const int DefaultHealthGrowthPercent = 10;
    private const int DefaultAttackGrowthPercent = 5;
    private const int PercentScale = 100;
    private WaitRoomPlayerHealth health;

    // 로컬 데이터 등록과 해제에 사용하는 참조
    private SharedSession session;
    private PlayerRef registeredPlayer;


    /// <summary>
    /// 캐릭터 단위 증강 재사용 대기시간의 동기화 인덱스
    /// </summary>
    internal enum AugmentCooldown
    {
        FirstAid,
        CyclicBarrier,
        ShieldAfterglow,
        AbsorptionEmber,
        Riposte,
        SwitchFire,
        EmergencyBarrier,
        EmergencyReload,
        ShieldBreaker,
        ShieldRetaliation,
        SkillBarrier,
        GoldCombatCycle,
        FinalRound,
        ShieldCapacitor,
        SecondWind,
        DiamondCombatCycle,
        HuntingChain,
        Count
    }


    /// <summary>
    /// 카드 이름과 직업별 기본 전투 값
    /// </summary>
    internal readonly struct StartingAugment
    {
        // 화면과 전투에서 공유하는 직업 정의
        internal readonly string Name;
        internal readonly int Health;
        internal readonly int Damage;
        internal readonly float Range;
        internal readonly int BulletCount;
        internal readonly float BulletSpeed;
        internal readonly float BulletSize;
        internal readonly float BulletSpreadAngle;
        internal readonly bool UsesTriangleBullet;
        internal readonly float CameraSizeOverride;

        // 일반 레벨에서 적용할 직업별 능력치 증가율
        internal readonly int HealthGrowthPercent;
        internal readonly int AttackGrowthPercent;


        // 직업 정의 구성
        internal StartingAugment(string name, int health, int damage, float range, int bulletCount, float bulletSpeed,
            float bulletSize, int healthGrowthPercent, int attackGrowthPercent, float cameraSizeOverride = 0f,
            float bulletSpreadAngle = 0f, bool usesTriangleBullet = false)
        {
            // 카드 순서에 대응하는 기본 값 보관
            Name = name;
            Health = health;
            Damage = damage;
            Range = range;
            BulletCount = bulletCount;
            BulletSpeed = bulletSpeed;
            BulletSize = bulletSize;
            BulletSpreadAngle = bulletSpreadAngle;
            UsesTriangleBullet = usesTriangleBullet;
            CameraSizeOverride = cameraSizeOverride;

            // 보너스 레벨 계산의 기준이 되는 증가율 보관
            HealthGrowthPercent = healthGrowthPercent;
            AttackGrowthPercent = attackGrowthPercent;
        }
    }


    // 카드 번호와 동기화된 선택 번호에 공통 적용할 정의 조회
    internal static StartingAugment GetStartingAugment(int option)
    {
        // 미선택 값과 범위를 벗어난 번호는 빈 정의로 처리
        return option >= 1 && option <= StartingAugments.Length ? StartingAugments[option - 1] : default;
    }


    // 전투 캐릭터의 증강 실행 상태 연결
    private void Awake()
    {
        // 로비 전용 플레이어는 체력과 전투 증강 상태 생성 제외
        if (TryGetComponent(out this.health))
        {
            SilverAugments = new SilverAugmentState(this, this.health);
            GoldAugments = new GoldAugmentState(this, this.health, GetComponent<WaitRoomPlayerShooting>());
            DiamondAugments = new DiamondAugmentState(this, this.health, GetComponent<WaitRoomPlayerShooting>());
        }
    }


    // 로컬 스폰 이전의 초기 네트워크 데이터 설정
    public void Initialize(PlayerRef player)
    {
        // 로컬 입장 콜백에서 받은 식별자로 닉네임과 방장 자동 준비 데이터 구성
        Player = player;
        Nickname = SharedSession.Instance.Nickname;
        IsReady = Runner.IsSharedModeMasterClient && SharedSession.Instance.RoomState != null &&
            SharedSession.Instance.RoomState.IsMasterSettled;
    }


    // 접속 플레이어 등록 없이 경기 슬롯과 표시 이름 설정
    internal void InitializeBot(int slot, int displayNumber)
    {
        // 생성 권한의 접속 번호와 무관한 참가자 식별 정보
        BotSlotNumber = slot + 1;
        Nickname = $"AI {displayNumber:00}";
    }


    // 보유 후보 중 하나를 기존 증강 적용 경로로 확정
    internal void SelectBotAugment()
    {
        // 슬롯별 시작 직업 분산 및 후속 증강 선택 잠금 해제
        int level = GetPendingAugmentLevel();

        if (level > 0)
        {
            int option = BotSlot % GetAugmentOptionCount(level) + 1;
            TrySelectAugment(level, option);
        }
    }


    // 경기 경계에서 성장과 전투 상태 초기화
    internal void ResetProgress(bool isInGame)
    {
        // 원격 참가자의 상태 변경 차단
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority)
        {
            return;
        }

        Experience = 0;
        ConfirmedLevelIndex = 0;
        LevelUpTimer = TickTimer.None;
        FeastStacks = 0;
        AdaptationStacks = 0;
        DuelTarget = default;
        DuelTimer = TickTimer.None;
        IsSurrounded = false;
        IsReady = false;
        IsInGame = isInGame;
        // 새 경기 경계에서만 이전 증강의 발동 제한 만료
        AugmentReadyTimes.Clear();
        var selected = SelectedAugments;

        for (int index = 0; index < AugmentSlotCount; index++)
        {
            selected.Set(index, 0);
        }

        // 이전 후보와 일시 효과를 새 경기 기준으로 재생성
        this.rerollLevel = 0;
        this.lastAugmentSelectionFrame = -1;
        SilverAugments = new SilverAugmentState(this, this.health);
        GoldAugments = new GoldAugmentState(this, this.health, GetComponent<WaitRoomPlayerShooting>());
        DiamondAugments = new DiamondAugmentState(this, this.health, GetComponent<WaitRoomPlayerShooting>());
        this.health.ResetForMatch();
        GetComponent<WaitRoomPlayerShooting>().ResetForMatch();
        AugmentSelectionChanged?.Invoke();
    }


    // 공유 시뮬레이션 시간 기준의 다음 증강 발동 시각 조회
    internal double GetAugmentReadyAt(AugmentCooldown augment)
    {
        // 이전 마스터가 기록한 시각도 같은 증강 슬롯에서 조회
        return AugmentReadyTimes[(int)augment];
    }


    // 증강 효과 소유자의 다음 발동 시각 확정
    internal void SetAugmentReadyAt(AugmentCooldown augment, double readyAt)
    {
        // 현재 상태 권한만 네트워크 대기시간에 반영
        if (Object.HasStateAuthority)
        {
            AugmentReadyTimes.Set((int)augment, readyAt);
        }
    }


    // 박스가 확정한 경험치 한 개를 획득자의 상태에 누적
    internal void AddExperience()
    {
        // 플레이어 상태 권한에서만 경험치 변경
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority || Experience == int.MaxValue ||
            (this.session != null && !this.session.IsCombatActive))
        {
            return;
        }

        // 경험치를 먼저 쌓고 다음 레벨 기준을 충족하면 연출 시간 확보
        Experience++;
        TryScheduleLevelUp();
    }


    // 이 화면에서 경험치 획득을 요청한 직후 게이지 표시만 먼저 증가
    internal void PredictExperience()
    {
        // 상태 권한의 확정값을 바꾸지 않고 만료되었거나 이미 확정된 이전 예측은 새 기준으로 다시 시작
        if (Time.unscaledTimeAsDouble >= this.experiencePredictionExpiresAt ||
            Experience >= this.predictedExperienceBase + this.predictedExperience)
        {
            this.predictedExperienceBase = Experience;
            this.predictedExperience = 0;
        }

        // 획득 요청마다 한 개씩 누적하고 응답이 없으면 기한 후 확정값으로 복귀
        this.predictedExperience++;
        this.experiencePredictionExpiresAt = Time.unscaledTimeAsDouble + ExperiencePredictionTimeout;
    }


    // 다음 레벨을 한 번에 하나씩 확정하도록 예약
    private void TryScheduleLevelUp()
    {
        // 진행 중에 추가 경험치를 얻어도 기존 확정 시각 유지
        int nextLevelIndex = ConfirmedLevelIndex + 1;

        if (LevelUpTimer.IsRunning || nextLevelIndex >= LevelThresholds.Length ||
            Experience < LevelThresholds[nextLevelIndex])
        {
            return;
        }

        // 연출 전체 시간을 포함하도록 다음 네트워크 틱으로 올림
        int delayTicks = Mathf.CeilToInt(LevelUpDuration / Runner.DeltaTime);
        LevelUpTimer = TickTimer.CreateFromTicks(Runner, delayTicks);
    }


    // 레벨 숫자 연출이 끝나는 틱에 레벨 확정 및 최대 체력 상승
    public override void FixedUpdateNetwork()
    {
        // 상태 권한에서만 예약된 레벨업 처리
        if (!Object.HasStateAuthority || (this.session != null && !this.session.IsCombatActive) || !LevelUpTimer.Expired(Runner))
        {
            return;
        }

        // 확정 레벨을 공격력 계산에 반영하고 같은 틱에서 최대 체력 갱신
        LevelUpTimer = TickTimer.None;
        ConfirmedLevelIndex++;
        int level = ConfirmedLevelIndex + 1;

        if (this.health != null)
        {
            if (SelectedStartingAugment.Health > 0)
            {
                // 레벨 기본 체력에 실버와 골드 체력 증가율을 한 번만 합산
                RefreshMaxHealth();
            }
            else
            {
                this.health.IncreaseMaxHealth(CalculateStatGrowth(this.health.MaxHealth, DefaultHealthGrowthPercent, level));
            }
        }

        // 연출 중 쌓인 경험치가 다음 레벨 기준도 충족하면 이어서 예약
        TryScheduleLevelUp();
    }


    // 선택 가능한 가장 이른 기준 레벨 조회
    internal int GetPendingAugmentLevel()
    {
        // 레벨업이 연속으로 확정되어도 앞선 미선택 슬롯부터 표시
        int level = ConfirmedLevelIndex + 1;

        for (int slot = 0; slot < AugmentLevels.Length && AugmentLevels[slot] <= level; slot++)
        {
            if (SelectedAugments[slot] == 0)
            {
                return AugmentLevels[slot];
            }
        }

        return 0;
    }


    // 시작과 이후 레벨의 카드 개수 제공
    internal static int GetAugmentOptionCount(int level)
    {
        // 시작 단계는 네 칸, 이후 단계는 세 칸 표시
        return level == AugmentLevels[0] ? StartingAugments.Length : LaterAugmentOptionCount;
    }


    // 시작 선택 이후의 증강 레벨에만 리롤 제공
    internal static bool HasAugmentReroll(int level)
    {
        // 첫 기준 레벨을 제외한 선택 레벨 확인
        return System.Array.IndexOf(AugmentLevels, level) > 0;
    }


    // 현재 선택창의 카드 위치에 해당하는 후보 번호 조회
    internal int GetAugmentOption(int level, int option)
    {
        // 시작 직업의 고정 순서를 유지하고 이후 선택창에는 같은 등급의 무작위 후보 제공
        if (level == AugmentLevels[0])
        {
            return option;
        }

        EnsureAugmentOptions(level);
        return this.rerollOptions[option - 1];
    }


    // 현재 레벨에서 해당 카드의 리롤 사용 여부 조회
    internal bool HasRerolledAugment(int level, int option)
    {
        // 무작위 초기 후보와 별개로 카드별 한 번 사용 여부 확인
        return level == this.rerollLevel && this.usedRerolls[option - 1];
    }


    // 시작 선택 이후에 지정한 카드의 후보를 한 번만 교체
    internal bool TryRerollAugment(int level, int option, out int candidate)
    {
        // 현재 열린 레벨에서 리롤을 사용하지 않은 카드만 처리
        candidate = 0;

        if (!HasAugmentReroll(level) || !CanUseAugmentOption(level, option) || HasRerolledAugment(level, option))
        {
            return false;
        }

        // 현재 선택창의 등급을 유지하며 표시 중인 카드와 기보유 증강 제외
        EnsureAugmentOptions(level);
        candidate = DrawAugmentCandidate(level);

        if (candidate == 0)
        {
            return false;
        }

        this.rerollOptions[option - 1] = candidate;
        this.usedRerolls[option - 1] = true;
        return true;
    }


    // 새 선택 레벨에 지정된 등급의 후보 세 장을 한 번만 추첨
    private void EnsureAugmentOptions(int level)
    {
        // UI 재연결과 일반 갱신에서 기존 후보 및 리롤 사용 상태 유지
        if (this.rerollLevel == level)
        {
            return;
        }

        this.rerollLevel = level;
        System.Array.Clear(this.rerollOptions, 0, this.rerollOptions.Length);
        System.Array.Clear(this.usedRerolls, 0, this.usedRerolls.Length);

        for (int index = 0; index < this.rerollOptions.Length; index++)
        {
            // 레벨별 고정 등급에서 각 카드 추첨
            this.rerollOptions[index] = DrawAugmentCandidate(level);
        }
    }


    // 레벨별 등급과 보유 여부 및 직업 조건을 반영한 후보 균등 추첨
    private int DrawAugmentCandidate(int level)
    {
        // 이미 보이는 카드와 선택한 증강 및 즉발 직업의 투사체 속도 증강 제외
        int count = 0;

        for (int index = 0; index < this.availableCandidates.Length; index++)
        {
            int candidate = index < SilverAugmentCatalog.Count ? index + 1 :
                index < SilverAugmentCatalog.Count + GoldAugmentCatalog.Count
                    ? GoldAugmentCatalog.FirstId + index - SilverAugmentCatalog.Count
                    : DiamondAugmentCatalog.FirstId + index - SilverAugmentCatalog.Count - GoldAugmentCatalog.Count;

            // 최초 추첨과 리롤 모두 레벨에 지정된 등급만 허용
            bool matchesGrade = level switch
            {
                3 or 6 => SilverAugmentCatalog.IsValid(candidate),
                9 or 15 => GoldAugmentCatalog.IsValid(candidate),
                12 or 18 => DiamondAugmentCatalog.IsValid(candidate),
                _ => false
            };

            if (!matchesGrade)
            {
                continue;
            }

            if (!IsSelectableAugment(candidate) || HasAugment(candidate) ||
                System.Array.IndexOf(this.rerollOptions, candidate) >= 0)
            {
                continue;
            }

            this.availableCandidates[count++] = candidate;
        }

        return count > 0 ? this.availableCandidates[Random.Range(0, count)] : 0;
    }


    // 시작 직업 슬롯을 제외한 네트워크 선택 원본 조회
    internal bool HasSilverAugment(SilverAugmentCatalog.Id id)
    {
        // 등급별 식별자를 공통 보유 원본으로 전달
        return SilverAugmentCatalog.IsValid((int)id) && HasAugment((int)id);
    }


    // 골드 보유 여부를 공통 선택 원본에서 조회
    internal bool HasGoldAugment(GoldAugmentCatalog.Id id)
    {
        // 실버와 겹치지 않는 골드 식별자 범위 확인
        return GoldAugmentCatalog.IsValid((int)id) && HasAugment((int)id);
    }


    // 다이아 보유 여부를 공통 선택 원본에서 조회
    internal bool HasDiamondAugment(DiamondAugmentCatalog.Id id)
    {
        // 다른 등급과 겹치지 않는 식별자 범위 확인
        return DiamondAugmentCatalog.IsValid((int)id) && HasAugment((int)id);
    }


    // 직업과 구현 상태에 따른 실제 선택 가능 여부 조회
    internal bool IsSelectableAugment(int candidate)
    {
        // 즉발 직업의 무효 효과와 최대 게이지가 충돌하는 조합 제외
        if (SilverAugmentCatalog.IsValid(candidate))
        {
            // 도달할 수 없는 거리 조건의 카드 제외와 장거리 사격 조합 반영
            if (candidate == (int)SilverAugmentCatalog.Id.DistanceAdvantage)
            {
                float range = SelectedStartingAugment.Range +
                    (HasGoldAugment(GoldAugmentCatalog.Id.LongRange) ? GoldAugmentCatalog.RangeBonus : 0f);
                return range >= SilverAugmentCatalog.FarRange;
            }

            return candidate != (int)SilverAugmentCatalog.Id.SteadyAim || !SelectedStartingAugment.UsesTriangleBullet;
        }

        if (GoldAugmentCatalog.IsValid(candidate))
        {
            return GoldAugmentCatalog.IsSelectable(candidate) &&
                (candidate != (int)GoldAugmentCatalog.Id.ReserveMagazine || !HasDiamondAugment(DiamondAugmentCatalog.Id.SingleRound));
        }

        if (!DiamondAugmentCatalog.IsSelectable(candidate))
        {
            return false;
        }

        if (candidate == (int)DiamondAugmentCatalog.Id.SingleRound && HasGoldAugment(GoldAugmentCatalog.Id.ReserveMagazine))
        {
            return false;
        }

        if (candidate == (int)DiamondAugmentCatalog.Id.TwinProjectiles && SelectedStartingAugment.UsesTriangleBullet)
        {
            return false;
        }

        // 최대 두 명의 대전 설정에서는 다인전 전용 효과 제외
        return candidate != (int)DiamondAugmentCatalog.Id.BreakEncirclement || Runner.GameMode == GameMode.Single || Runner.SessionInfo == null ||
            Runner.SessionInfo.MaxPlayers <= 0 || Runner.SessionInfo.MaxPlayers > DiamondAugmentCatalog.EncirclementEnemies;
    }


    // 승인된 일반 공격 명중의 영구 공격 성장 적용
    internal void AddAdaptationStack()
    {
        // 경기 중 최대 30회까지 기본 공격력 기준의 증가분 누적
        if (Object.HasStateAuthority && HasDiamondAugment(DiamondAugmentCatalog.Id.CombatAdaptation))
        {
            AdaptationStacks = Mathf.Min(DiamondAugmentCatalog.AdaptationMaxStacks, AdaptationStacks + 1);
        }
    }


    // 승인된 결투 대상을 일정 시간 복제
    internal void StartDuel(NetworkBehaviourId target)
    {
        // 피해 대상의 상태 권한도 읽을 수 있는 결투 원본 생성
        if (Object.HasStateAuthority && HasDiamondAugment(DiamondAugmentCatalog.Id.DuelDeclaration))
        {
            DuelTarget = target;
            DuelTimer = TickTimer.CreateFromSeconds(Runner, DiamondAugmentCatalog.DuelDuration);
        }
    }


    // 다른 플레이어 공격과 사망 시 결투 해제
    internal void ClearDuel()
    {
        // 상태 권한에서만 네트워크 결투 원본 변경
        if (Object != null && Object.IsValid && Object.HasStateAuthority)
        {
            DuelTarget = default;
            DuelTimer = TickTimer.None;
        }
    }


    // 현재 상대에 대한 유효한 결투 여부 조회
    internal bool IsDuelAgainst(NetworkBehaviourId target)
    {
        // 만료된 결투가 원격 피해 계산에 남지 않도록 타이머까지 확인
        return Object != null && Object.IsValid && DuelTarget == target && DuelTimer.IsRunning && !DuelTimer.Expired(Runner);
    }


    // 포위 조건을 피해 계산과 이동 및 자원 상태에 공유
    internal void SetSurrounded(bool surrounded)
    {
        // 현재 플레이어의 상태 권한에서만 조건 원본 변경
        if (Object != null && Object.IsValid && Object.HasStateAuthority)
        {
            IsSurrounded = surrounded;
        }
    }


    // 등급과 무관한 증강 보유 여부 조회
    internal bool HasAugment(int candidate)
    {
        // 초기화 전과 미선택 번호의 네트워크 배열 접근 차단
        if (Object == null || !Object.IsValid || candidate == 0)
        {
            return false;
        }

        for (int slot = 1; slot < AugmentSlotCount; slot++)
        {
            if (SelectedAugments[slot] == candidate)
            {
                return true;
            }
        }

        return false;
    }


    // 증강 증가분을 제외한 현재 레벨의 직업 최대 체력 조회
    internal int GetBaseMaxHealth()
    {
        // 포식 성장 기준을 선택 시점 체력이 아닌 레벨 성장 원본에 고정
        var starting = SelectedStartingAugment;
        return CalculateGrownStat(starting.Health, starting.HealthGrowthPercent);
    }


    // 레벨 기본 체력과 실버 및 골드 체력 보너스 합산
    internal void RefreshMaxHealth()
    {
        // 체력 원본 변경은 기존 체력 API에서 잃은 체력량을 유지하며 처리
        float bonus = HasSilverAugment(SilverAugmentCatalog.Id.SturdyFoundation) ? SilverAugmentCatalog.MaxHealthBonus : 0f;
        bonus += FeastStacks * GoldAugmentCatalog.FeastHealthPerStack;
        this.health.SetMaxHealth(Mathf.RoundToInt(GetBaseMaxHealth() * (1f + bonus)));
    }


    // 승인된 처치의 영구 체력 중첩을 상한 이내로 적용
    internal void AddFeastStack()
    {
        // 상태 권한과 실제 보유 여부 및 최대 중첩 확인
        if (!Object.HasStateAuthority || !HasGoldAugment(GoldAugmentCatalog.Id.FeastGrowth) ||
            FeastStacks >= GoldAugmentCatalog.FeastMaxStacks)
        {
            return;
        }

        FeastStacks++;
        RefreshMaxHealth();
    }


    // 현재 증강창에서 고른 후보 번호 확정
    internal bool TrySelectAugment(int level, int option)
    {
        // 로컬 상태 권한과 현재 열린 레벨 및 카드 범위 검증
        if (!CanUseAugmentOption(level, option))
        {
            return false;
        }

        // 시작 직업의 기본 체력에 이미 확정된 레벨 성장 적용
        int candidate = GetAugmentOption(level, option);

        if (level == AugmentLevels[0])
        {
            if (this.health == null)
            {
                Debug.LogError("시작 증강 적용에 필요한 체력 컴포넌트 누락", this);
                return false;
            }

            var augment = GetStartingAugment(candidate);
            this.health.SetMaxHealth(CalculateGrownStat(augment.Health, augment.HealthGrowthPercent));
        }
        else if (SilverAugments == null || GoldAugments == null || DiamondAugments == null ||
            !IsSelectableAugment(candidate) || HasAugment(candidate))
        {
            // 실버와 골드 모두 미보유이면서 현재 구현된 후보만 확정
            return false;
        }

        // 카드 위치의 최신 후보 번호를 동기화하고 같은 프레임의 추가 입력 차단
        var selectedAugments = SelectedAugments;
        selectedAugments.Set(System.Array.IndexOf(AugmentLevels, level), candidate);

        if (level != AugmentLevels[0])
        {
            if (SilverAugmentCatalog.IsValid(candidate))
            {
                SilverAugments.OnSelected((SilverAugmentCatalog.Id)candidate, Runner.SimulationTime);
            }
            else if (GoldAugmentCatalog.IsValid(candidate))
            {
                GoldAugments.OnSelected((GoldAugmentCatalog.Id)candidate);
            }
            else
            {
                DiamondAugments.OnSelected((DiamondAugmentCatalog.Id)candidate, Runner.SimulationTime);
            }
        }

        this.lastAugmentSelectionFrame = Time.frameCount;
        AugmentSelectionChanged?.Invoke();
        return true;
    }


    // 카드 선택과 리롤에 공통으로 적용할 입력 조건 확인
    private bool CanUseAugmentOption(int level, int option)
    {
        // 현재 선택 레벨과 로컬 플레이어 상태 권한 확인
        return this.session != null && !this.session.IsSceneLoading &&
            (this.session.CurrentScreen == SharedSession.Screen.Room ||
             (this.session.CurrentScreen == SharedSession.Screen.Game && this.session.RoomState != null && !this.session.RoomState.HasEnded)) &&
            Object != null && Object.IsValid && Object.HasStateAuthority && (IsLocalHuman || IsBot) &&
            this.lastAugmentSelectionFrame != Time.frameCount && level > 0 && level == GetPendingAugmentLevel() &&
            option >= 1 && option <= GetAugmentOptionCount(level);
    }


    // 레벨 확정 시 구독 중인 증강창 갱신
    private void OnConfirmedLevelChanged()
    {
        // Fusion 렌더 단계에서 현재 선택 가능 레벨 재조회 요청
        AugmentSelectionChanged?.Invoke();
    }


    // 기본 탄환 피해에 현재 레벨까지의 공격력 상승 누적
    internal int GetAttackDamage(int baseDamage)
    {
        // 직업 확정 전에는 기존 성장률 사용
        int growthPercent = SelectedStartingAugment.AttackGrowthPercent;
        int grownDamage = CalculateGrownStat(baseDamage, growthPercent > 0 ? growthPercent : DefaultAttackGrowthPercent);
        return Mathf.RoundToInt(grownDamage * (1f + AdaptationStacks * DiamondAugmentCatalog.AdaptationPerStack));
    }


    // 기본 능력치에 확정 레벨까지의 상승량 누적
    private int CalculateGrownStat(int stat, int baseGrowthPercent)
    {
        // 각 레벨 직전의 정수 능력치를 기준으로 다음 상승량 계산
        int level = ConfirmedLevelIndex + 1;

        for (int reachedLevel = 2; reachedLevel <= level; reachedLevel++)
        {
            stat += CalculateStatGrowth(stat, baseGrowthPercent, reachedLevel);
        }

        return stat;
    }


    // 정수 능력치에 적용할 상승량 계산
    private static int CalculateStatGrowth(int stat, int baseGrowthPercent, int level)
    {
        // 3의 배수 레벨에서 일반 증가율을 두 배로 적용
        int growthPercent = level % BonusLevelInterval == 0 ? baseGrowthPercent * BonusGrowthMultiplier : baseGrowthPercent;

        // 증가량을 반올림한 뒤 정수 상한 이내로 제한
        long roundedGrowth = ((long)stat * growthPercent + PercentScale / 2) / PercentScale;
        return (int)System.Math.Min(roundedGrowth, int.MaxValue - stat);
    }


    // 확정 레벨과 경험치 진행률 및 레벨업까지 남은 시간 조회
    internal void GetLevelProgress(out int level, out float progress, out float? levelUpRemaining)
    {
        // 확정 레벨 기준으로 확정 전 획득 예측을 포함한 경험치 표시를 계산하고 배지에 공통 타이머 전달
        int levelIndex = ConfirmedLevelIndex;
        level = levelIndex + 1;
        progress = levelIndex == LevelThresholds.Length - 1 ? 1f :
            Mathf.Clamp01((DisplayExperience - LevelThresholds[levelIndex]) /
                (float)(LevelThresholds[levelIndex + 1] - LevelThresholds[levelIndex]));
        levelUpRemaining = LevelUpTimer.IsRunning ? (LevelUpTimer.RemainingTime(Runner) ?? 0f) : null;
    }


    // 네트워크 부착 완료 후 플레이어 사전에 등록
    public override void Spawned()
    {
        // 전투 캐릭터에만 있는 체력 컴포넌트 확인
        TryGetComponent(out this.health);

        // 디스폰 이후에도 등록을 해제할 수 있도록 세션과 플레이어 식별자 보관
        this.session = SharedSession.Instance;

        if (!IsBot)
        {
            EnsureHostReady();
            OnIdentityChanged();
        }
    }


    // 늦게 복제된 식별자와 닉네임을 플레이어 사전 및 화면에 반영
    private void OnIdentityChanged()
    {
        // 디스폰 이후와 봇의 접속 플레이어 등록 차단
        if (this.session == null || IsBot)
        {
            return;
        }

        // 이전 식별자의 등록을 정리한 뒤 최신 닉네임으로 화면 갱신 요청
        if (this.registeredPlayer != Player)
        {
            this.session.UnregisterPlayer(this.registeredPlayer, this);
        }

        this.registeredPlayer = Player;
        this.session.RegisterPlayer(this);
    }


    // 디스폰 시 저장된 식별자로 기존 UI 데이터 제거
    public override void Despawned(NetworkRunner runner, bool hasState)
    {
        // 네트워크 상태가 해제된 뒤에도 저장한 식별자로 이전 등록 제거
        if (this.session != null)
        {
            this.session.UnregisterPlayer(this.registeredPlayer, this);
        }

        // 이전 세션으로 후속 변경이 전달되지 않도록 참조 해제
        this.session = null;
    }


    // 최초 등록과 방장 변경 시 자신의 준비 상태를 네트워크에 반영
    public void EnsureHostReady()
    {
        if (Object == null || !Object.IsValid || !Object.HasStateAuthority ||
            Runner == null || !Runner.IsRunning || Player != Runner.LocalPlayer ||
            this.session == null || this.session.RoomState == null || !this.session.RoomState.IsMasterSettled ||
            !Runner.IsSharedModeMasterClient || IsReady)
        {
            return;
        }

        IsReady = true;
        OnReadyChanged();
    }


    // 방장을 제외한 자신의 유효한 State Authority 데이터만 변경
    public void ToggleReady()
    {
        // 방 대기실 상태와 작업 잠금 및 자신의 State Authority를 모두 검사
        if (this.session == null ||
            this.session.CurrentScreen != SharedSession.Screen.Room ||
            this.session.IsBusy ||
            this.session.IsSceneLoading ||
            Object == null ||
            !Object.IsValid ||
            !Object.HasStateAuthority ||
            Player != Runner.LocalPlayer ||
            Runner.IsSharedModeMasterClient)
        {
            return;
        }

        // 권한이 있는 준비 값만 반전하고 로컬 화면에 즉시 변경 통지
        IsReady = !IsReady;
        OnReadyChanged();
    }


    // 준비 상태 변화에 따른 전체 클라이언트 UI 갱신 요청
    private void OnReadyChanged()
    {
        // 복제된 준비 상태 변경을 연결된 세션의 UI 갱신 이벤트로 전달
        if (this.session != null)
        {
            this.session.NotifyChanged();
        }
    }
}
