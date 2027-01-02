namespace SidecarProto;

/// <summary>Writes timestamped, tagged console lines.</summary>
internal static class Log
{
    private static readonly Lock s_gate = new();

    /// <summary>Writes one line under a component tag.</summary>
    public static void Write(string tag, string message)
    {
        lock (s_gate)
        {
            Console.WriteLine($"{DateTimeOffset.UtcNow:HH:mm:ss.fff} [{tag}] {message}");
        }
    }
}
