namespace RobotSim.Core.Adapters.Wes;

internal static class WesTransportLifecycleValidation
{
    private const int MaxErrorLength = 512;

    public static void EnsureRunning(
        Task? loop,
        string serviceName)
    {
        if (loop is null || loop.IsCompleted)
        {
            throw new InvalidOperationException(
                $"{serviceName}后台循环已意外结束。");
        }
    }

    public static string FormatLoopError(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);
        return FormatDiagnostic(
            $"{exception.GetType().Name}: {exception.Message}",
            "WES 后台循环发生未知异常。");
    }

    public static string FormatDiagnostic(
        string? value,
        string fallback)
    {
        string message = WesProtocolText.NormalizeDiagnostic(
            value,
            fallback);
        return message.Length <= MaxErrorLength
            ? message
            : message[..MaxErrorLength];
    }
}
