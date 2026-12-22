namespace Kar
{
    public enum TabLifecycleState
    {
        Active,
        Inactive,
        Background,
        Sleeping
    }

    public static class TabLifecyclePolicy
    {
        public static readonly TimeSpan BackgroundAfterIdle = TimeSpan.FromMinutes(5);
        public static readonly TimeSpan SleepAfterIdle = TimeSpan.FromMinutes(30);

        public static TabLifecycleState GetState(bool isSelected, TimeSpan idle)
        {
            if (isSelected)
            {
                return TabLifecycleState.Active;
            }

            if (idle < TimeSpan.Zero)
            {
                idle = TimeSpan.Zero;
            }

            if (idle >= SleepAfterIdle)
            {
                return TabLifecycleState.Sleeping;
            }

            return idle >= BackgroundAfterIdle
                ? TabLifecycleState.Background
                : TabLifecycleState.Inactive;
        }
    }
}
