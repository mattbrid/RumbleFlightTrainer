using MelonLoader;

namespace RumbleFlightTrainer;

// Informational console output. It prints only with the hidden General.DebugLogging setting on; warnings and errors always print.
internal static class TrainerLog
{
    private static MelonLogger.Instance? logger;

    public static bool Debug { get; set; }

    public static void Init(MelonLogger.Instance instance) => logger = instance;

    public static void Info(string message)
    {
        if (Debug)
            logger?.Msg(message);
    }
}
