using System.Collections.Generic;
using UnityEngine;

/// <summary>
/// 바위 충돌을 반영한 공용 이동 격자와 봇의 우회 경로 계산
/// </summary>
internal sealed class GamePlayBotNavigation
{
    // 정적 맵과 봇 몸체가 들어가는 격자 및 연결 정보
    private const float CellSize = 2f;
    private const int EndpointSearchRadius = 2;
    private static readonly Vector2Int[] Neighbors = { Vector2Int.right, Vector2Int.up, Vector2Int.left, Vector2Int.down };
    private readonly GamePlayMap map;
    private readonly Vector2 clearance;
    private readonly int width;
    private readonly float spacing;
    private readonly float gridMin;
    private readonly bool[] walkable;
    private readonly byte[] links;

    // 순차적으로 처리하는 경로 탐색의 재사용 작업 공간
    private readonly Queue<int> frontier;
    private readonly int[] previous;


    // 현재 맵에 몸체 크기를 반영한 이동 격자 구성
    internal GamePlayBotNavigation(GamePlayMap map, Vector2 clearance)
    {
        // 플레이어 이동 경계 안에 격자 중심 배치
        this.map = map;
        this.clearance = clearance;
        this.width = Mathf.CeilToInt(map.HalfSize * 2f / CellSize);
        this.spacing = map.HalfSize * 2f / this.width;
        this.gridMin = -map.HalfSize + this.spacing * 0.5f;
        this.walkable = new bool[this.width * this.width];
        this.links = new byte[this.walkable.Length];
        this.frontier = new Queue<int>(this.walkable.Length);
        this.previous = new int[this.walkable.Length];

        // 위치 통과 가능 여부를 먼저 계산하고 인접한 칸 사이의 이동 확인
        for (int index = 0; index < this.walkable.Length; index++)
        {
            Vector2 position = GetCenter(index);
            Vector2 limit = Vector2.one * map.HalfSize - clearance;
            this.walkable[index] = Mathf.Abs(position.x) <= limit.x && Mathf.Abs(position.y) <= limit.y &&
                map.IsBotSegmentClear(position, position, clearance);
        }

        for (int index = 0; index < this.walkable.Length; index++)
        {
            if (!this.walkable[index])
            {
                continue;
            }

            for (int direction = 0; direction < Neighbors.Length / 2; direction++)
            {
                int adjacent = GetAdjacent(index, direction);

                if (adjacent >= 0 && this.walkable[adjacent] &&
                    map.IsBotSegmentClear(GetCenter(index), GetCenter(adjacent), clearance))
                {
                    this.links[index] |= (byte)(1 << direction);
                    this.links[adjacent] |= (byte)(1 << (direction + Neighbors.Length / 2));
                }
            }
        }
    }


    // 현재 위치부터 목적지까지의 이동 지점을 역순으로 저장
    internal bool BuildPath(Vector2 from, Vector2 destination, List<Vector2> waypoints)
    {
        // 바위에 막히지 않은 목표까지 바로 이동
        waypoints.Clear();
        Vector2 limit = Vector2.one * this.map.HalfSize - this.clearance;
        destination = Vector2.Max(-limit, Vector2.Min(limit, destination));

        if (this.map.IsBotSegmentClear(from, destination, this.clearance))
        {
            waypoints.Add(destination);
            return true;
        }

        // 현재 위치와 목적지에 직접 연결되는 가까운 격자점 검색
        int start = FindEndpoint(from);
        int end = FindEndpoint(destination);

        if (start < 0 || end < 0)
        {
            return false;
        }

        // 연결된 격자만 방문하여 최단 칸 수 경로 계산
        this.frontier.Clear();
        System.Array.Fill(this.previous, -1);
        this.previous[start] = start;
        this.frontier.Enqueue(start);

        while (this.frontier.Count > 0 && this.previous[end] < 0)
        {
            int current = this.frontier.Dequeue();

            for (int direction = 0; direction < Neighbors.Length; direction++)
            {
                if ((this.links[current] & (1 << direction)) == 0)
                {
                    continue;
                }

                int adjacent = GetAdjacent(current, direction);

                if (this.previous[adjacent] < 0)
                {
                    this.previous[adjacent] = current;
                    this.frontier.Enqueue(adjacent);
                }
            }
        }

        if (this.previous[end] < 0)
        {
            return false;
        }

        // 현재 칸부터 읽을 수 있도록 목적지부터 역순으로 보존
        waypoints.Add(destination);

        for (int index = end; index != start; index = this.previous[index])
        {
            waypoints.Add(GetCenter(index));
        }

        waypoints.Add(GetCenter(start));
        return true;
    }


    // 위치와 직접 연결되는 가장 가까운 통과 가능 칸 조회
    private int FindEndpoint(Vector2 position)
    {
        // 바위 맞은편에 있는 더 가까운 칸을 시작점으로 삼지 않도록 선분 검사
        int centerX = Mathf.RoundToInt((position.x - this.gridMin) / this.spacing);
        int centerY = Mathf.RoundToInt((position.y - this.gridMin) / this.spacing);
        int best = -1;
        float bestDistance = float.PositiveInfinity;

        for (int y = Mathf.Max(0, centerY - EndpointSearchRadius); y <= Mathf.Min(this.width - 1, centerY + EndpointSearchRadius); y++)
        {
            for (int x = Mathf.Max(0, centerX - EndpointSearchRadius); x <= Mathf.Min(this.width - 1, centerX + EndpointSearchRadius); x++)
            {
                int index = y * this.width + x;
                Vector2 center = GetCenter(index);
                float distance = (center - position).sqrMagnitude;

                if (this.walkable[index] && distance < bestDistance &&
                    this.map.IsBotSegmentClear(position, center, this.clearance))
                {
                    best = index;
                    bestDistance = distance;
                }
            }
        }

        return best;
    }


    // 인접점 좌표를 범위 안의 격자 인덱스로 변환
    private int GetAdjacent(int index, int direction)
    {
        // 행 경계를 넘어 반대편 칸에 연결되는 경우 차단
        Vector2Int offset = Neighbors[direction];
        int x = index % this.width + offset.x;
        int y = index / this.width + offset.y;
        return x >= 0 && x < this.width && y >= 0 && y < this.width ? y * this.width + x : -1;
    }


    // 격자 인덱스를 월드 이동 지점으로 변환
    private Vector2 GetCenter(int index)
    {
        // 셀 중심에 현재 맵의 좌하단 원점 반영
        return new Vector2(this.gridMin + index % this.width * this.spacing,
            this.gridMin + index / this.width * this.spacing);
    }
}
