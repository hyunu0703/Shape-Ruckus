using UnityEngine;

/// <summary>
/// 원격 좌표 수신 간격에 맞춰 표시 속도를 조절하고 수신 재개 시 오차를 여러 프레임에 분산
/// </summary>
internal sealed class RemotePositionInterpolator
{
    // 송신 틱과 로컬 시계의 진행 오차를 조금씩 보정할 수신 시점 기준 예측 시간
    private const float TargetLead = 0.04f;
    private const float MaxLead = 0.09f;
    private const float ClockCorrectionRate = 0.03f;
    private float lead;

    // 통신 중단 중 예측 시간과 표시 오차 보정 시간
    private const float MaxPrediction = 0.16f;
    private const float CorrectionTime = 0.045f;

    // 통신 지연과 프레임 중단을 구분해 한 프레임의 최대 이동 시간과 수신 간격 추정 범위 제한
    private const float MaxFrameStep = 0.05f;
    private const float MaxInterval = 0.5f;
    private const float IntervalWeight = 0.35f;
    private const float ArrivalMargin = 0.06f;

    // 급회전 직후의 보정 속도 상한과 정지 오차를 해소할 때 사용할 최소 속도
    private const float CatchUpMultiplier = 1.2f;
    private const float StopCorrectionSpeed = 2f;

    // 수신 구간과 이전 프레임의 표시 위치
    private int newestTick;
    private double lastArrival;
    private double previousTime;
    private float expectedInterval;
    private Vector2 confirmed;
    private Vector2 movementSpeed;
    private Vector2 displayed;
    private Vector2 end;


    // 첫 표시와 부활 시에만 확정 위치로 즉시 이동
    internal void Reset(int tick, Vector2 position, double time)
    {
        // 첫 프레임은 확정 위치에 표시
        this.newestTick = tick;
        this.lastArrival = time;
        this.previousTime = time;
        this.expectedInterval = 0f;
        this.lead = TargetLead;
        this.confirmed = position;
        this.movementSpeed = Vector2.zero;
        this.displayed = position;
        this.end = position;
    }


    // 작성 시각에서 현재 화면까지의 이동을 추정하고 새 정보와의 차이만 부드럽게 보정
    internal Vector2 Advance(int tick, Vector2 position, Vector2 velocity, float tickDuration, double time,
        GamePlayMap map, Vector2 extents)
    {
        // 브라우저가 멈춘 시간을 한 프레임의 이동량으로 적용하지 않도록 제한
        float elapsed = Mathf.Clamp((float)(time - this.previousTime), 0f, MaxFrameStep);
        this.previousTime = time;

        // 늦은 과거 좌표를 무시하고 긴 수신 공백 뒤에도 기존 표시 위치 유지
        if (tick > this.newestTick)
        {
            Receive(tick, position, velocity, tickDuration, time, map, extents);
        }

        // 최신 좌표와 충돌 한계 안에서 실제 프레임 시간만큼 이동
        float sinceArrival = (float)(time - this.lastArrival);
        float duration = Mathf.Min(this.lead + sinceArrival, MaxPrediction);
        Vector2 target = LimitToPath(this.confirmed + this.movementSpeed * duration, this.confirmed, this.end);
        Vector2 next = LimitToPath(this.displayed + this.movementSpeed * elapsed, this.displayed, this.end);

        // 다음 좌표의 예상 수신 시각까지 남은 이동 거리를 나눠 조기 정지 방지
        float blend = 1f - Mathf.Exp(-elapsed / CorrectionTime);
        float speedLimit = Mathf.Max(StopCorrectionSpeed, this.movementSpeed.magnitude * CatchUpMultiplier);

        if (this.expectedInterval >= MaxPrediction && this.movementSpeed != Vector2.zero)
        {
            // 예상보다 늦어져도 예측 끝점에서 갑자기 멈추지 않도록 마지막 구간 감속
            float remaining = Mathf.Max(this.expectedInterval - sinceArrival, 0f) + ArrivalMargin;
            speedLimit = Mathf.Min(speedLimit, Vector2.Distance(this.displayed, this.end) / (remaining + elapsed));
        }

        this.displayed = Vector2.MoveTowards(this.displayed, Vector2.Lerp(next, target, blend), speedLimit * elapsed);
        return this.displayed;
    }


    // 새로 받은 좌표에서 다음 수신 간격과 벽을 넘지 않는 예측 끝점 갱신
    private void Receive(int tick, Vector2 position, Vector2 velocity, float tickDuration, double time,
        GamePlayMap map, Vector2 extents)
    {
        // 서로 다른 PC의 현재 틱을 비교하지 않고 동일 작성자의 두 좌표 사이 경과 시간만 사용
        float interval = (float)(time - this.lastArrival);
        float sourceInterval = (tick - this.newestTick) * tickDuration;
        float currentLead = this.expectedInterval > 0f ? this.lead + interval - sourceInterval : TargetLead;
        this.lead = Mathf.Clamp(Mathf.MoveTowards(currentLead, TargetLead, interval * ClockCorrectionRate), 0f, MaxLead);

        // 묶음 전송으로 늘어난 간격은 바로 반영하고 수신이 정상화되면 점차 축소
        this.expectedInterval = interval >= MaxPrediction
            ? Mathf.Min(interval, MaxInterval)
            : Mathf.Lerp(this.expectedInterval, interval, IntervalWeight);
        this.newestTick = tick;
        this.lastArrival = time;
        this.confirmed = position;
        this.movementSpeed = velocity;

        // 수신이 더 늦어져도 실제 속도로 예측할 수 있는 최대 거리까지만 이동
        Vector2 offset = velocity * MaxPrediction;
        this.end = map != null && offset != Vector2.zero
            ? map.ResolveMovement(position, offset, extents)
            : position + offset;
    }


    // 벽에 닿은 축만 멈추고 벽을 따라 움직이는 축은 기존 속도 유지
    private static Vector2 LimitToPath(Vector2 point, Vector2 start, Vector2 end)
    {
        // 맵에서 허용된 이동 끝점과 현재 위치 사이로 제한
        return Vector2.Max(Vector2.Min(start, end), Vector2.Min(Vector2.Max(start, end), point));
    }
}
