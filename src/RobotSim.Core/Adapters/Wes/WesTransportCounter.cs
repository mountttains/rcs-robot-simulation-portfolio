namespace RobotSim.Core.Adapters.Wes;

internal static class WesTransportCounter
{
    public static void IncrementSaturating(ref long counter)
    {
        while (true)
        {
            long current = Interlocked.Read(ref counter);
            if (current == long.MaxValue)
            {
                return;
            }

            if (Interlocked.CompareExchange(
                    ref counter,
                    current + 1,
                    current) == current)
            {
                return;
            }
        }
    }
}
