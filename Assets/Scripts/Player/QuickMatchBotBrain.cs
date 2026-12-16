using System.Collections.Generic;
using Fusion;
using UnityEngine;

/// <summary>
/// 빠른 매칭 봇의 시야, 행동 점수 평가, 이동 및 조준 명령 생성
/// </summary>
internal sealed class QuickMatchBotBrain : MonoBehaviour
{
    /// <summary>
    /// 상황에 따라 점수를 비교하는 경기 행동
    /// </summary>
    private enum Action
    {
        Explore,
        Fight,
        Retreat,
        Farm
    }

    /// <summary>
    /// 점수와 이동 목표 및 필요한 경우 공격 대상 보관
    /// </summary>
    private readonly struct Choice
    {
        // 점수 비교와 이동 및 사격에 사용하는 정보
        internal readonly Action Action;
        internal readonly float Score;
        internal readonly Vector2 Position;
        internal readonly NetworkBehaviour Target;


        // 평가한 행동에 실행할 목적지와 대상 연결
        internal Choice(Action action, float score, Vector2 position, NetworkBehaviour target = null)
        {
            // 현재 관측 시점 기준으로 후보 구성
            Action = action;
            Score = score;
            Position = position;
            Target = target;
        }
    }

    // 공유 캐릭터 규칙과 맵 정보
    private PlayerRoomState player;
    private WaitRoomPlayerHealth health;
    private WaitRoomPlayerShooting shooting;
    private GamePlayMap map;

    // 관측 후보와 최근 시야 기억
    private const float SightRange = 14f;
    private const float FarmRange = 16f;
    private const float RememberSeconds = 1.8f;
    private readonly List<WaitRoomPlayerHealth> players = new(SharedSession.MaxPlayers);
    private readonly List<ExperienceBox> boxes = new();
    private Vector2 lastSeenPosition;
    private double rememberUntil;

    // 행동 재평가 간격과 기존 행동을 유지하는 점수 보정
    private const float DecisionInterval = 0.32f;
    private const float SlotStagger = 0.025f;
    private const float SwitchMargin = 0.10f;
    private const float PreferredRange = 0.78f;
    private const float RetreatHealthThreshold = 0.45f;
    private const float ExploreScore = 0.26f;
    private const float FightBaseScore = 0.42f;
    private const float FarmBaseScore = 0.34f;
    private Choice selected;
    private double nextDecision;
    private int exploreIndex;
    private bool hasDecision;
    private bool wasReady;

    // 경로 장애 감시 및 반복 실패한 목표의 일시 제외
    private const float GoalMoveThreshold = 0.9f;
    private const float WaypointTolerance = 0.12f;
    private const float StuckInterval = 0.7f;
    private const float StuckDistance = 0.22f;
    private const float AvoidSeconds = 2f;
    private readonly List<Vector2> waypoints = new(24);
    private Vector2 plannedGoal;
    private Vector2 progressOrigin;
    private double checkProgressAt;
    private const int FailedGoalCapacity = 8;
    private readonly List<(Vector2 Position, NetworkBehaviourId Target, double ExpiresAt)> failedGoals = new(FailedGoalCapacity);


    // 같은 전투 프리팹의 상태와 이동 및 사격 입력 경계 연결
    private void Awake()
    {
        // 봇 전용 프리팹의 필수 전투 구성 확인
        if (!TryGetComponent(out this.player) || !TryGetComponent(out this.health) || !TryGetComponent(out this.shooting))
        {
            Debug.LogError("QuickMatchBotBrain의 플레이어 상태, 체력 또는 사격 참조 누락", this);
            enabled = false;
        }
    }


    // 상태 권한 이동 틱에서 행동을 평가하고 경로 방향 반환
    internal Vector2 ReadMovement(SharedSession session, Vector2 bodyExtents)
    {
        // 사망 중 행동 중단 전에 누적 증강을 틱마다 하나씩 선택
        if (enabled)
        {
            this.player.SelectBotAugment();
        }

        // 정지와 승계 시 이전 생명의 목표 및 경로 폐기
        if (!enabled || session == null || session.CurrentMap == null || !session.IsCombatActive ||
            !this.player.IsBot || !this.player.Object.HasStateAuthority || this.health.IsDead || this.health.IsStunned)
        {
            if (this.wasReady)
            {
                ClearDecision();
            }

            return Vector2.zero;
        }

        // 슬롯별 첫 판단 시점 분산
        this.map = session.CurrentMap;
        double now = this.player.Runner.SimulationTime;

        if (!this.wasReady)
        {
            this.wasReady = true;
            this.nextDecision = now + this.player.BotSlot * SlotStagger;
        }

        if (now >= this.nextDecision)
        {
            Evaluate(now);
            this.nextDecision = now + DecisionInterval;
        }

        return this.hasDecision ? FollowPath(bodyExtents, now) : Vector2.zero;
    }


    // 새 점사의 목표와 조준 방향 조회
    internal bool TryGetAimDirection(out Vector2 direction, out NetworkBehaviour target)
    {
        // 후퇴와 탐색 및 경험치 획득 중에는 새 공격 보류
        direction = Vector2.zero;
        target = null;

        if (!this.wasReady || !this.hasDecision ||
            (this.selected.Action != Action.Fight && this.selected.Action != Action.Farm) ||
            !TryGetVisibleAim(this.selected.Target, this.shooting.AttackRange, out Vector2 aim))
        {
            return false;
        }

        direction = aim.normalized;
        target = this.selected.Target;
        return true;
    }


    // 발사 당시 대상과 방향을 기준으로 예약탄의 사선 확인
    internal bool CanContinueBurst(NetworkBehaviour target, Vector2 direction, float range)
    {
        // 사망과 은폐 및 사선 차단에만 현재 예약탄 취소
        if (!TryGetVisibleAim(target, range, out Vector2 aim))
        {
            return false;
        }

        // 목표가 이동해도 발사 방향을 고정하고 실제 발사 위치에서 그 방향에 새로 들어온 바위 확인
        Vector2 origin = this.health.CombatPosition;
        return this.map.IsBotSegmentClear(origin, origin + direction * aim.magnitude, Vector2.zero);
    }


    // 전투 대상의 현재 조준점과 사거리 및 시야 검증
    private bool TryGetVisibleAim(NetworkBehaviour target, float range, out Vector2 aim)
    {
        // 스폰이 끝난 현재 대상의 렌더 명중 범위 사용
        aim = Vector2.zero;

        if (this.map == null || target == null || target.Object == null || !target.Object.IsValid)
        {
            return false;
        }

        Bounds bounds;

        if (target is WaitRoomPlayerHealth enemy)
        {
            // 최신 전투 좌표가 엄폐 뒤로 바뀐 뒤 보간 외형에 예약탄을 발사하는 경우 차단
            if (!enemy.TryGetHitBounds(out bounds) || enemy.IsConcealedInBush || enemy.IsFrozen ||
                !this.map.IsBotSegmentClear(this.health.CombatPosition, enemy.CombatPosition, Vector2.zero))
            {
                return false;
            }
        }
        else if (target is not ExperienceBox box || !box.TryGetHitBounds(out bounds))
        {
            return false;
        }

        // 탄환이 실제로 생성되는 네트워크 위치에서 조준
        Vector2 origin = this.health.CombatPosition;
        aim = (Vector2)bounds.center - origin;
        return aim != Vector2.zero && aim.sqrMagnitude <= range * range &&
            this.map.IsBotSegmentClear(origin, bounds.center, Vector2.zero);
    }

    // 사망과 네트워크 권한 전환에 필요한 로컬 판단 초기화
    internal void ClearDecision()
    {
        // 이전 소유자가 관측한 상대와 실패 경로를 새 생명에 전달하지 않도록 정리
        this.wasReady = false;
        this.hasDecision = false;
        this.selected = default;
        this.rememberUntil = 0;
        this.failedGoals.Clear();
        this.waypoints.Clear();
    }


    // 관측한 전투 환경을 점수로 바꿔 현재 행동 선택
    private void Evaluate(double now)
    {
        // 자신의 체력과 탄약 및 관측 가능한 가장 가까운 전투 상대 조회
        Vector2 origin = this.health.CombatPosition;
        for (int index = this.failedGoals.Count - 1; index >= 0; index--)
        {
            if (this.failedGoals[index].ExpiresAt <= now)
            {
                this.failedGoals.RemoveAt(index);
            }
        }

        WaitRoomPlayerHealth threat = FindVisibleEnemies(origin, out WaitRoomPlayerHealth attackTarget);
        float healthFraction = (float)this.health.CurrentHealth / Mathf.Max(1, this.health.MaxHealth);
        bool hasAmmo = this.shooting.AmmoCount > 0;
        Vector2 explore = GetExplorePosition(origin, now);
        var best = new Choice(Action.Explore, ExploreScore, explore);

        if (threat != null)
        {
            // 접근 실패한 상대도 후퇴 판단에 사용할 위협으로 기억
            this.lastSeenPosition = threat.CombatPosition;
            this.rememberUntil = now + RememberSeconds;
        }

        if (hasAmmo && attackTarget != null)
        {
            // 우회가 막힌 대상도 현재 사거리 안이면 제자리 사격 허용
            Vector2 targetPosition = attackTarget.CombatPosition;
            float distance = Vector2.Distance(origin, targetPosition);
            float proximity = 1f - Mathf.Clamp01(distance / SightRange);
            float score = FightBaseScore + healthFraction * 0.20f + proximity * 0.16f;
            bool shouldApproach = distance > this.shooting.AttackRange * PreferredRange &&
                !IsAvoided(targetPosition, attackTarget);
            Consider(ref best, new Choice(Action.Fight, score, shouldApproach ? targetPosition : origin, attackTarget));
        }

        // 바위 뒤로 적이 사라져도 탄약과 체력이 부족하면 후퇴 유지
        if ((!hasAmmo || healthFraction < RetreatHealthThreshold) && now < this.rememberUntil)
        {
            float proximity = 1f - Mathf.Clamp01(Vector2.Distance(origin, this.lastSeenPosition) / SightRange);
            float score = 0.55f + (1f - healthFraction) * 0.28f + proximity * 0.18f + (hasAmmo ? 0f : 0.18f);
            Vector2 cover = this.hasDecision && this.selected.Action == Action.Retreat && threat == null
                ? this.selected.Position
                : FindRetreatPosition(origin, this.lastSeenPosition);
            Consider(ref best, new Choice(Action.Retreat, score, cover));
        }

        // 안전하게 획득할 수 있는 드랍이나 파괴 가능한 가까운 상자 비교
        FindFarmChoice(ref best, origin, threat, hasAmmo);

        // 목적이나 대상이 바뀌면 기존 경로의 재사용 중단
        if (!this.hasDecision || best.Action != this.selected.Action || best.Target != this.selected.Target)
        {
            this.waypoints.Clear();
            this.checkProgressAt = 0;
        }

        this.selected = best;
        this.hasDecision = true;
    }


    // 관측한 위협과 실제 교전 후보를 한 번의 순회에서 조회
    private WaitRoomPlayerHealth FindVisibleEnemies(Vector2 origin, out WaitRoomPlayerHealth attackTarget)
    {
        // 네트워크 권한이나 본인 화면의 은신 표시와 별개로 대상의 은신 상태 검사
        this.players.Clear();
        this.player.Runner.GetAllBehaviours(this.players);
        WaitRoomPlayerHealth closest = null;
        float sightDistance = SightRange * SightRange;
        float nearest = sightDistance;
        float nearestAttack = sightDistance;
        float range = this.shooting.AttackRange;
        attackTarget = null;

        foreach (WaitRoomPlayerHealth candidate in this.players)
        {
            if (candidate == null || candidate == this.health || !candidate.IsPlayer || !candidate.TryGetHitBounds(out _) ||
                candidate.IsConcealedInBush || candidate.IsFrozen)
            {
                continue;
            }

            Vector2 position = candidate.CombatPosition;
            float distance = (position - origin).sqrMagnitude;

            if (distance >= Mathf.Max(nearest, nearestAttack) || !this.map.IsBotSegmentClear(origin, position, Vector2.zero))
            {
                continue;
            }

            if (distance < nearest)
            {
                closest = candidate;
                nearest = distance;
            }

            // 경로 재시도가 금지된 대상은 사거리 밖에 있을 때만 교전 후보에서 제외
            if (distance < nearestAttack && (distance <= range * range || !IsAvoided(position, candidate)))
            {
                attackTarget = candidate;
                nearestAttack = distance;
            }
        }

        return closest;
    }


    // 박스와 드랍에서 획득 가치가 높은 후보 선택
    private void FindFarmChoice(ref Choice best, Vector2 origin, WaitRoomPlayerHealth enemy, bool hasAmmo)
    {
        // 전투 거리와 탄약을 반영해 바로 줍는 경험치에 우선권 부여
        this.boxes.Clear();
        this.player.Runner.GetAllBehaviours(this.boxes);
        float attackRange = this.shooting.AttackRange * PreferredRange;

        foreach (ExperienceBox box in this.boxes)
        {
            if (box == null)
            {
                continue;
            }

            if (box.TryGetExperiencePosition(out Vector2 drop))
            {
                float distance = Vector2.Distance(origin, drop);

                if (distance < FarmRange && !IsAvoided(drop, null))
                {
                    float score = 0.62f - distance / FarmRange * 0.23f - (enemy != null ? 0.14f : 0f);
                    Consider(ref best, new Choice(Action.Farm, score, drop));
                }

                continue;
            }

            if (!hasAmmo || !box.TryGetHitBounds(out Bounds bounds))
            {
                continue;
            }

            Vector2 position = bounds.center;
            float boxDistance = Vector2.Distance(origin, position);

            if (boxDistance < FarmRange && !IsAvoided(position, box))
            {
                bool hasLine = this.map.IsBotSegmentClear(origin, position, Vector2.zero);
                float score = FarmBaseScore + (1f - boxDistance / FarmRange) * 0.24f - (enemy != null ? 0.24f : 0f);
                Vector2 goal = hasLine && boxDistance <= attackRange ? origin : position;
                Consider(ref best, new Choice(Action.Farm, score, goal, box));
            }
        }
    }


    // 이전 행동의 점수 우대를 포함해 최고 점수 후보 비교
    private void Consider(ref Choice best, Choice candidate)
    {
        // 같은 목표나 행동을 유지할 때 작은 점수 변동에 의한 전환 방지
        if (GetAdjustedScore(candidate) > GetAdjustedScore(best))
        {
            best = candidate;
        }
    }


    // 직전 틱의 행동과 대상에 선택 유지 보정 적용
    private float GetAdjustedScore(Choice candidate)
    {
        // 대상이 사라지면 후보에서 빠지므로 유지 점수도 적용되지 않음
        bool sameChoice = this.hasDecision && candidate.Action == this.selected.Action &&
            candidate.Target == this.selected.Target;
        return candidate.Score + (sameChoice ? SwitchMargin : 0f);
    }


    // 짧은 시야 기억 또는 맵에 배치된 시작점을 탐색 지점으로 사용
    private Vector2 GetExplorePosition(Vector2 origin, double now)
    {
        // 마지막 관측 지점에 도달했거나 접근이 막히면 다음 탐색 지점 선택
        if (now < this.rememberUntil && (this.lastSeenPosition - origin).sqrMagnitude > 1f &&
            !IsAvoided(this.lastSeenPosition, null))
        {
            return this.lastSeenPosition;
        }

        Vector2 point = this.map.GetStartPosition(this.player.BotSlot + this.exploreIndex);

        if ((point - origin).sqrMagnitude < 1f || IsAvoided(point, null))
        {
            this.exploreIndex = (this.exploreIndex + 1) % this.map.StartCount;
            point = this.map.GetStartPosition(this.player.BotSlot + this.exploreIndex);
        }

        return point;
    }


    // 위협과 먼 쪽의 가까운 맵 지점 중 바위가 시야를 막는 위치 우선
    private Vector2 FindRetreatPosition(Vector2 origin, Vector2 threat)
    {
        // 도달 비용을 반영해 장거리 후퇴와 직전 실패 지점 반복 방지
        Vector2 best = origin;
        float bestScore = float.NegativeInfinity;

        for (int index = 0; index < this.map.StartCount; index++)
        {
            Vector2 point = this.map.GetStartPosition(index);

            if (IsAvoided(point, null) || (point - origin).sqrMagnitude < 1f)
            {
                continue;
            }

            float coverBonus = this.map.IsBotSegmentClear(threat, point, Vector2.zero) ? 0f : 4f;
            float score = Vector2.Distance(threat, point) - Vector2.Distance(origin, point) + coverBonus;

            if (score > bestScore)
            {
                bestScore = score;
                best = point;
            }
        }

        return best;
    }


    // 기존 이동 충돌을 거칠 다음 경로 지점의 입력 방향 계산
    private Vector2 FollowPath(Vector2 bodyExtents, double now)
    {
        // 제자리 교전과 도착한 지점의 이동 입력 중지
        Vector2 origin = this.health.CombatPosition;
        Vector2 goal = this.selected.Position;

        if ((goal - origin).sqrMagnitude <= WaypointTolerance * WaypointTolerance)
        {
            this.checkProgressAt = 0;
            this.waypoints.Clear();
            return Vector2.zero;
        }

        // 모서리와 격자의 허용 오차에서 진전이 없으면 목표를 잠시 포기
        if (this.checkProgressAt == 0 || now >= this.checkProgressAt)
        {
            if (this.checkProgressAt > 0 && (origin - this.progressOrigin).sqrMagnitude < StuckDistance * StuckDistance)
            {
                AvoidCurrentGoal(goal, now);
                return Vector2.zero;
            }

            this.progressOrigin = origin;
            this.checkProgressAt = now + StuckInterval;
        }

        // 유효 경로 재사용과 큰 목표 이동에만 우회 재계산
        if (this.waypoints.Count == 0 || (goal - this.plannedGoal).sqrMagnitude >= GoalMoveThreshold * GoalMoveThreshold)
        {
            this.plannedGoal = goal;

            if (this.map.IsBotSegmentClear(origin, goal, bodyExtents))
            {
                this.waypoints.Clear();
                this.waypoints.Add(goal);
            }
            else if (!this.map.GetBotNavigation(bodyExtents).BuildPath(origin, goal, this.waypoints))
            {
                AvoidCurrentGoal(goal, now);
                return Vector2.zero;
            }
        }

        while (this.waypoints.Count > 0)
        {
            int last = this.waypoints.Count - 1;
            Vector2 offset = this.waypoints[last] - origin;

            if (offset.sqrMagnitude > WaypointTolerance * WaypointTolerance)
            {
                return Vector2.ClampMagnitude(offset / WaypointTolerance, 1f);
            }

            this.waypoints.RemoveAt(last);
        }

        return Vector2.zero;
    }


    // 도달 실패를 기록하고 다음 틱에 다른 행동 후보 탐색
    private void AvoidCurrentGoal(Vector2 goal, double now)
    {
        // 동일한 벽 앞에서 경로를 다시 요청하는 반복 방지
        if (this.failedGoals.Count == FailedGoalCapacity)
        {
            this.failedGoals.RemoveAt(0);
        }

        NetworkBehaviour target = this.selected.Target;
        this.failedGoals.Add((goal, target != null && target.Object != null && target.Object.IsValid ? target.Id : default,
            now + AvoidSeconds));
        this.hasDecision = false;
        this.nextDecision = now;
        this.checkProgressAt = 0;
        this.waypoints.Clear();
    }


    // 최근 실패한 대상 또는 같은 맵 위치의 일시 제외 여부 확인
    private bool IsAvoided(Vector2 position, NetworkBehaviour candidate)
    {
        // 움직이는 대상은 개별 식별자로 확인하고 탐색 목표는 이전 실패 위치로 확인
        NetworkBehaviourId candidateId = candidate != null ? candidate.Id : default;

        foreach (var failure in this.failedGoals)
        {
            if (candidateId != default && failure.Target != default
                ? candidateId == failure.Target
                : (position - failure.Position).sqrMagnitude < 1f)
            {
                return true;
            }
        }

        return false;
    }
}
