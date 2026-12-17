using System;
using UnityEngine;

/// <summary>
/// 원격 캐릭터 위치를 작성자 틱 순서로 보관하고 수신 간격에 맞춰 보간
/// </summary>
internal sealed class RemotePositionInterpolator
{
    // 수신한 작성자 틱과 좌표의 고정 크기 원형 버퍼
    private const int Capacity = 32;
    private readonly int[] ticks = new int[Capacity];
    private readonly Vector2[] positions = new Vector2[Capacity];
    private int count;
    private int newest;

    // 최근 수신 간격에 맞춘 여유와 일시적인 지연 이후의 회복 속도
    private const double SafetyTicks = 0.5;
    private const double MaxDelayTicks = 4.0;
    private const double DelayRecoveryPerTick = 0.05;
    private double delayTicks;
    private double lastArrival;

    // 재생 시점의 오차를 속도 조절로 줄이는 범위와 즉시 맞출 최대 오차
    private const double CorrectionPerTick = 0.1;
    private const double MaxSlowdown = 0.2;
    private const double MaxSpeedup = 0.5;
    private const int SnapTicks = 12;
    private double playbackTick;
    private double previousTime;
    private double speed;


    // 새 생명 구간이나 권한 전환 시점의 좌표만 남기고 이전 기록 폐기
    internal void Reset(int tick, Vector2 position, double time)
    {
        // 다음 재생 시점을 새 기록 기준으로 다시 계산하도록 초기화
        this.count = 1;
        this.newest = 0;
        this.ticks[0] = tick;
        this.positions[0] = position;
        this.delayTicks = SafetyTicks;
        this.playbackTick = tick;
        this.lastArrival = time;
        this.previousTime = time;
        this.speed = 1.0;
    }


    // 수신한 작성자 틱 기준으로 재생 시각을 진행하고 현재 프레임의 좌표 계산
    internal Vector2 Advance(int tick, Vector2 position, double time)
    {
        // 긴 중단이나 작성자 시계 변경 이후 낡은 구간 재생 차단
        int difference = tick - this.ticks[this.newest];

        if (difference < -SnapTicks || difference > SnapTicks)
        {
            Reset(tick, position, time);
            return position;
        }

        // 다음 좌표가 늦을 때 마지막 반 틱에서 감속해 멈춤과 범위 밖 이동 방지
        double elapsed = time - this.previousTime;
        this.previousTime = time;
        double step = elapsed * this.speed;
        double remaining = this.ticks[this.newest] - this.playbackTick;
        this.playbackTick += difference > 0 ? step : Math.Min(step, remaining * step / (SafetyTicks + step));

        if (difference > 0)
        {
            Add(tick, position, time);
        }

        this.playbackTick = Math.Min(this.playbackTick, this.ticks[this.newest]);
        return Sample();
    }


    // 새로운 좌표가 도착할 때만 수신 간격과 재생 속도 갱신
    private void Add(int tick, Vector2 position, double time)
    {
        // 작성 간격과 실제 도착 간격 중 긴 쪽을 확보하고 통신 회복 시 여유 축소
        double interval = time - this.lastArrival;
        this.lastArrival = time;
        double required = Math.Max(interval, tick - this.ticks[this.newest]) + SafetyTicks;
        this.delayTicks = Math.Min(MaxDelayTicks, Math.Max(required, this.delayTicks - interval * DelayRecoveryPerTick));

        // 가장 오래된 기록을 덮어쓰며 최근 구간 유지
        this.newest = (this.newest + 1) % Capacity;
        this.ticks[this.newest] = tick;
        this.positions[this.newest] = position;
        this.count = Mathf.Min(this.count + 1, Capacity);

        // 최초 두 좌표는 첫 위치부터 연결하고 이후 오차는 역주행 없이 속도로 흡수
        if (this.count == 2)
        {
            this.playbackTick = tick - this.delayTicks;
        }

        double error = tick - this.delayTicks - this.playbackTick;
        this.speed = 1.0 + Math.Max(-MaxSlowdown, Math.Min(MaxSpeedup, error * CorrectionPerTick));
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
