using System;

namespace FoodBuffOverlay
{
    internal enum FoodBuffCondition { Unavailable, Active, Expiring, Missing }

    // Only the condition and rounded seconds affect a displayed countdown.
    internal readonly struct FoodBuffDisplay
    {
        public FoodBuffCondition Condition { get; }
        public int Seconds { get; }
        public bool IsWarning => Condition == FoodBuffCondition.Missing || Condition == FoodBuffCondition.Expiring;

        public FoodBuffDisplay(FoodBuffCondition condition, int seconds = 0)
        {
            Condition = condition;
            Seconds = seconds;
        }

        public static FoodBuffDisplay FromRemaining(TimeSpan remaining, int warningMinutes)
        {
            var condition = remaining <= TimeSpan.FromMinutes(warningMinutes)
                ? FoodBuffCondition.Expiring : FoodBuffCondition.Active;
            return new FoodBuffDisplay(condition, Math.Max(0, (int)Math.Ceiling(remaining.TotalSeconds)));
        }
    }

    internal sealed class FoodBuffState
    {
        private static readonly FoodBuffState unavailable = new FoodBuffState();
        private static readonly FoodBuffState missing = new FoodBuffState { Condition = FoodBuffCondition.Missing };
        public FoodBuffCondition Condition { get; private set; }
        public TimeSpan Remaining { get; private set; }
        public DateTime SampledAtUtc { get; private set; }

        public static FoodBuffState Unavailable() => unavailable;
        public static FoodBuffState Missing() => missing;
        public static FoodBuffState FromRemaining(TimeSpan remaining, int warningMinutes)
        {
            if (remaining < TimeSpan.Zero) remaining = TimeSpan.Zero;
            return new FoodBuffState
            {
                Remaining = remaining,
                SampledAtUtc = DateTime.UtcNow,
                Condition = remaining <= TimeSpan.FromMinutes(warningMinutes)
                    ? FoodBuffCondition.Expiring : FoodBuffCondition.Active
            };
        }

        public FoodBuffDisplay At(DateTime utcNow, int warningMinutes)
        {
            if (Condition != FoodBuffCondition.Active && Condition != FoodBuffCondition.Expiring)
                return new FoodBuffDisplay(Condition);
            return FoodBuffDisplay.FromRemaining(Remaining - (utcNow - SampledAtUtc), warningMinutes);
        }
    }
}
