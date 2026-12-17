using UnityEngine;

/// <summary>
/// 작성자가 보낸 실제 속도로 짧은 수신 공백을 채우고 확정 위치와의 오차를 화면에서만 보정
/// </summary>
internal sealed class RemotePositionInterpolator
{
    // 급정지 시 앞서 표시되는 거리와 통신 중단 중 예측 시간 제한
    private const float DisplayDelay = 0.025f;
    private const float MaxPrediction = 0.16f;
    private const float CorrectionTime = 0.045f;
    private const float ResetInterval = 0.4f;

    // 급회전 직후의 보정 속도 상한과 정지 오차를 해소할 때 사용할 최소 속도
    private const float CatchUpMultiplier = 1.2f;
    private const float StopCorrectionSpeed = 2f;

    // 수신 구간과 이전 프레임의 표시 위치
    private int newestTick;
    private double lastArrival;
    private double previousTime;
    private Vector2 displayed;
    private Vector2 maxOffset;


    // 스폰과 부활 및 권한 변경 시 이전 생명의 이동과 보정 폐기
    internal void Reset(int tick, Vector2 position, double time)
    {
        // 첫 프레임은 확정 위치에 표시
        this.newestTick = tick;
        this.lastArrival = time;
        this.previousTime = time;
        this.displayed = position;
        this.maxOffset = Vector2.zero;
    }


    // 작성 시각에서 현재 화면까지의 이동을 추정하고 새 정보와의 차이만 부드럽게 보정
    internal Vector2 Advance(int tick, Vector2 position, Vector2 velocity, float age, double time,
        GamePlayMap map, Vector2 extents)
    {
        // 권한 변경이나 긴 중단 이후에는 과거 이동을 따라잡지 않고 확정 위치부터 재시작
        float elapsed = (float)(time - this.previousTime);
        this.previousTime = time;

        if (tick < this.newestTick || elapsed > ResetInterval ||
            (tick != this.newestTick && time - this.lastArrival > ResetInterval))
        {
            Reset(tick, position, time);
            return position;
        }

        // 새 좌표에서만 맵 경계와 바위를 확인해 같은 수신 구간의 이동 한계 재사용
        if (tick != this.newestTick)
        {
            this.newestTick = tick;
            this.lastArrival = time;
            Vector2 offset = velocity * MaxPrediction;
            this.maxOffset = map != null && offset != Vector2.zero
                ? map.ResolveMovement(position, offset, extents) - position
                : offset;
        }

        // 같은 속도라면 패킷 도착 주기와 무관하게 실제 프레임 시간만큼 진행
        Vector2 end = position + this.maxOffset;
        float duration = Mathf.Clamp(age - DisplayDelay, 0f, MaxPrediction);
        Vector2 target = LimitToPath(position + velocity * duration, position, end);
        Vector2 next = LimitToPath(this.displayed + velocity * elapsed, this.displayed, end);

        // 급회전으로 예측이 빗나가도 한 프레임에 오차가 몰리지 않도록 속도 제한
        float blend = 1f - Mathf.Exp(-elapsed / CorrectionTime);
        float speedLimit = Mathf.Max(StopCorrectionSpeed, velocity.magnitude * CatchUpMultiplier);
        this.displayed = Vector2.MoveTowards(this.displayed, Vector2.Lerp(next, target, blend), speedLimit * elapsed);
        return this.displayed;
    }


    // 벽에 닿은 축만 멈추고 벽을 따라 움직이는 축은 기존 속도 유지
    private static Vector2 LimitToPath(Vector2 point, Vector2 start, Vector2 end)
    {
        // 맵에서 허용된 이동 끝점과 현재 위치 사이로 제한
        return Vector2.Max(Vector2.Min(start, end), Vector2.Min(Vector2.Max(start, end), point));
    }
}
