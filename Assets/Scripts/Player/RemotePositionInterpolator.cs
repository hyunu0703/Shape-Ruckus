using UnityEngine;

/// <summary>
/// 원격 캐릭터 위치를 작성자 틱 순서로 보관하고 일정한 속도의 재생 시점으로 보간
/// </summary>
internal sealed class RemotePositionInterpolator
{
    // 수신한 작성자 틱과 좌표의 고정 크기 원형 버퍼
    private const int Capacity = 32;
    private readonly int[] ticks = new int[Capacity];
    private readonly Vector2[] positions = new Vector2[Capacity];
    private int count;
    private int newest;

    // 수신 시점의 흔들림을 흡수하는 여유 틱과 명중 검증 기록 안에 머물 최대 추가 지연 및 여유 감소 속도
    private const double SafetyTicks = 1.0;
    private const double MaxExtraDelayTicks = 8.0;
    private const double LeadRecoveryPerTick = 0.01;
    private double minimumLead;

    // 재생 시점의 오차를 속도 조절로 줄이는 범위와 즉시 맞출 최대 오차
    private const double CorrectionPerTick = 0.05;
    private const double MaxSlowdown = 0.2;
    private const double MaxSpeedup = 0.5;
    private const double SnapTicks = 32.0;
    private double playbackTick;
    private double previousTime;


    // 새 생명 구간이나 권한 전환 시점의 좌표만 남기고 이전 기록 폐기
    internal void Reset(int tick, Vector2 position)
    {
        // 다음 재생 시점을 새 기록 기준으로 다시 계산하도록 초기화
        this.count = 1;
        this.newest = 0;
        this.ticks[0] = tick;
        this.positions[0] = position;
        this.minimumLead = double.PositiveInfinity;
        this.playbackTick = double.NegativeInfinity;
    }


    // 아직 기록하지 않은 작성자 틱의 좌표 추가
    internal void Add(int tick, Vector2 position)
    {
        // 권한 승계 등으로 틱 기준이 크게 되돌아간 경우 새 기준으로 재시작
        int difference = tick - this.ticks[this.newest];

        if (difference < -SnapTicks)
        {
            Reset(tick, position);
            return;
        }

        if (difference <= 0)
        {
            return;
        }

        // 가장 오래된 기록을 덮어쓰며 최근 구간 유지
        this.newest = (this.newest + 1) % Capacity;
        this.ticks[this.newest] = tick;
        this.positions[this.newest] = position;
        this.count = Mathf.Min(this.count + 1, Capacity);
    }


    // 틱 단위의 실제 시각까지 재생 시점을 진행하고 해당 시점의 좌표 계산
    internal Vector2 Advance(double remoteTick, double time)
    {
        // 표시를 건너뛴 프레임의 시간까지 포함한 경과 틱 계산
        double elapsedTicks = time - this.previousTime;
        this.previousTime = time;

        // 가장 늦게 도착한 기록도 재생 전에 확보되도록 최근 최소 여유 추적
        int newestTick = this.ticks[this.newest];
        this.minimumLead = System.Math.Min(newestTick - remoteTick, this.minimumLead + LeadRecoveryPerTick * elapsedTicks);
        double target = remoteTick + System.Math.Max(-MaxExtraDelayTicks, System.Math.Min(0.0, this.minimumLead - SafetyTicks));
        double error = target - this.playbackTick;

        // 작은 오차는 속도로 흡수하고 첫 표시나 긴 중단만 즉시 이동
        if (System.Math.Abs(error) > SnapTicks)
        {
            this.playbackTick = target;
        }
        else
        {
            double correction = System.Math.Max(-MaxSlowdown, System.Math.Min(MaxSpeedup, error * CorrectionPerTick));
            this.playbackTick += elapsedTicks * (1.0 + correction);
        }

        // 수신이 멈추면 마지막 좌표에서 대기하고 재개 후 빠른 재생으로 복귀
        this.playbackTick = System.Math.Min(this.playbackTick, newestTick);
        return Sample();
    }


    // 재생 시점을 둘러싼 두 기록 사이의 좌표 계산
    private Vector2 Sample()
    {
        // 재생 시점이 최신 기록 근처이므로 최신 기록부터 역순 탐색
        int next = this.newest;

        for (int offset = 1; offset < this.count; offset++)
        {
            int previous = (this.newest - offset + Capacity) % Capacity;

            if (this.ticks[previous] <= this.playbackTick)
            {
                float alpha = (float)((this.playbackTick - this.ticks[previous]) / (this.ticks[next] - this.ticks[previous]));
                return Vector2.Lerp(this.positions[previous], this.positions[next], alpha);
            }

            next = previous;
        }

        // 보관 구간보다 이른 시점에는 가장 오래된 좌표 사용
        return this.positions[next];
    }
}
