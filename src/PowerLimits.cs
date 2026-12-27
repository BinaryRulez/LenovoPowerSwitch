using System;
using System.Collections.Generic;
using System.Linq;

namespace LenovoPowerSwitch
{
    /// <summary>The limits of the custom mode, with the identifiers of the firmware (LENOVO_OTHER_METHOD).</summary>
    internal enum PowerLimit : uint
    {
        CpuBoost = 0x01010000,
        CpuSustained = 0x01020000,
        /// <summary>Can be written, but always reads 0 on some models.</summary>
        CpuPeak = 0x01030000,
        CpuTemperature = 0x01040000,
        WholeChip = 0x01050000,
        /// <summary>While the graphics card is busy.</summary>
        CpuInGame = 0x01060000,
        CpuBoostTime = 0x01070000,
        GpuDynamicBoost = 0x02010000,
        GpuPower = 0x02020000,
        GpuTemperature = 0x02030000,
        /// <summary>Added to the total power of the graphics card on mains power.</summary>
        GpuOffsetOnMains = 0x02040000,
        /// <summary>What the graphics card may give to the processor.</summary>
        GpuToCpu = 0x020B0000,
    }

    /// <summary>What the firmware says about one limit: the values allowed in custom mode, and the ones of the factory modes.</summary>
    internal sealed class PowerRange
    {
        public PowerLimit Limit;
        public int Min, Max, Step;
        /// <summary>The only values allowed; empty when every step is.</summary>
        public int[] Values = new int[0];
        public Dictionary<PowerMode, int> Factory = new Dictionary<PowerMode, int>();

        /// <summary>The nearest value that is allowed.</summary>
        public int Snap(int value)
        {
            value = Math.Max(Min, Math.Min(Max, value));
            var allowed = Values.Where(v => v >= Min && v <= Max).ToArray();
            if (allowed.Length > 0) return allowed.OrderBy(v => Math.Abs(v - value)).First();
            int step = Math.Max(1, Step);
            value = Min + (int)Math.Round((value - Min) / (double)step, MidpointRounding.AwayFromZero) * step;
            return value > Max ? value - step : value;
        }
    }

    internal static class PowerPlan
    {
        /// <summary>The limits that the user can change in the "Perso" mode, in display order: every one that
        /// differs between the factory modes, so that nothing hidden depends on the mode copied.</summary>
        public static readonly PowerLimit[] Adjustable =
        {
            PowerLimit.GpuPower, PowerLimit.GpuTemperature, PowerLimit.GpuDynamicBoost, PowerLimit.GpuOffsetOnMains, PowerLimit.GpuToCpu,
            PowerLimit.CpuInGame, PowerLimit.CpuSustained, PowerLimit.CpuBoost, PowerLimit.CpuPeak,
        };

        /// <summary>The value of each limit for a target, always one that the firmware allows.</summary>
        public static Dictionary<PowerLimit, int> For(Target target, IEnumerable<PowerRange> ranges)
        {
            var all = ranges.ToDictionary(r => r.Limit);
            var plan = new Dictionary<PowerLimit, int>();
            foreach (var range in all.Values)
            {
                if (range.Max <= range.Min || !range.Factory.TryGetValue(target.PowerSource, out int value)) continue;
                if (value < 0 || value == 0 && range.Limit < PowerLimit.GpuDynamicBoost) continue; // no limit given for the processor
                if (target.Mode == PowerMode.Custom && target.Power != null && target.Power.TryGetValue(range.Limit, out int chosen)) value = chosen;
                plan[range.Limit] = range.Snap(value);
            }
            if (target.Mode == PowerMode.Custom)
            {
                AtLeast(plan, all, PowerLimit.CpuBoost, PowerLimit.CpuSustained);
                AtLeast(plan, all, PowerLimit.CpuPeak, PowerLimit.CpuBoost);
            }
            return plan;
        }

        private static void AtLeast(Dictionary<PowerLimit, int> plan, Dictionary<PowerLimit, PowerRange> ranges, PowerLimit limit, PowerLimit other)
        {
            if (plan.TryGetValue(limit, out int value) && plan.TryGetValue(other, out int least) && value < least) plan[limit] = ranges[limit].Snap(least);
        }
    }
}
