using System.Collections.Generic;

namespace Unity.MP_FPS.Cards
{
    internal sealed class ProjectileEmissionBudget
    {
        private const int TargetProjectilesPerSecond = 24;
        private const int MinimumEmissionPercent = 45;
        private readonly Queue<(uint Tick, double Time, int Count)> m_Shots = new();
        private readonly Dictionary<uint, byte> m_EmissionByTick = new();
        private int m_ProjectileCount;

        public byte RecordShot(uint tick, double time, int count)
        {
            while (m_Shots.Count > 0 && time - m_Shots.Peek().Time >= 1d)
            {
                var expired = m_Shots.Dequeue();
                m_ProjectileCount -= expired.Count;
                m_EmissionByTick.Remove(expired.Tick);
            }

            if (m_EmissionByTick.TryGetValue(tick, out byte predictedEmission))
                return predictedEmission;

            m_ProjectileCount += count;
            byte emission = (byte)System.Math.Clamp(100 * TargetProjectilesPerSecond /
                System.Math.Max(1, m_ProjectileCount), MinimumEmissionPercent, 100);
            m_Shots.Enqueue((tick, time, count));
            m_EmissionByTick.Add(tick, emission);
            return emission;
        }
    }
}
