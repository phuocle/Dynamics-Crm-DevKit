using System.Collections.Concurrent;

namespace DynamicsCrm.DevKit.TestMCP;

internal static class TestServerState
{
    public const string InstructionsToken = "DEVKIT-MCP-4444";
    public const string DynamicToolName = "test_mcp_dynamic_ping";
    public const string CounterResourceUri = "test://counter";

    // Valid 64x64 solid teal PNG
    public const string TealPngBase64 =
        "iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAYAAACqaXHeAAAAAXNSR0IArs4c6QAAAARnQU1BAACxjwv8YQUAAAAJcEhZcwAADsMAAA7DAcdvqGQAAACKSURBVHhe5cgxAQAACMAgo9tcAywCBw8zu0dLaBKahCahSWgSmoQmoUloEpqEJqFJaBKahCahSWgSmoQmoUloEpqEJqFJaBKahCahSWgSmoQmoUloEpqEJqFJaBKahCahSWgSmoQmoUloEpqEJqFJaBKahCahSWgSmoQmoUloEpqEJqFJaBKaBOYBeD7x0lEGOjEAAAAASUVORK5CYII=";

    public const string TealPngDataUri = "data:image/png;base64," + TealPngBase64;

    public static readonly byte[] TealPngBytes = Convert.FromBase64String(TealPngBase64);

    private static int _counter;
    private static DateTime _counterUpdatedAtUtc = DateTime.UtcNow;

    public static ConcurrentDictionary<string, byte> SubscribedResources { get; } = new(StringComparer.OrdinalIgnoreCase);

    public static (int Value, DateTime UpdatedAtUtc) GetCounter() =>
        (Volatile.Read(ref _counter), _counterUpdatedAtUtc);

    public static (int Value, DateTime UpdatedAtUtc) BumpCounter()
    {
        var next = Interlocked.Increment(ref _counter);
        _counterUpdatedAtUtc = DateTime.UtcNow;
        return (next, _counterUpdatedAtUtc);
    }

    public static byte[] CreateSampleWavBytes()
    {
        const int sampleRate = 8000;
        const int sampleCount = 2000; // 0.25s at 8kHz, 8-bit mono PCM
        const short numChannels = 1;
        const short bitsPerSample = 8;
        const int byteRate = sampleRate * numChannels * (bitsPerSample / 8);
        const short blockAlign = numChannels * (bitsPerSample / 8);

        using var ms = new MemoryStream(44 + sampleCount);
        using var writer = new BinaryWriter(ms);

        writer.Write("RIFF"u8);
        writer.Write(36 + sampleCount);
        writer.Write("WAVE"u8);

        writer.Write("fmt "u8);
        writer.Write(16);
        writer.Write((short)1); // PCM
        writer.Write(numChannels);
        writer.Write(sampleRate);
        writer.Write(byteRate);
        writer.Write(blockAlign);
        writer.Write(bitsPerSample);

        writer.Write("data"u8);
        writer.Write(sampleCount);

        for (var i = 0; i < sampleCount; i++)
        {
            var angle = 2.0 * Math.PI * 440.0 * i / sampleRate;
            var sample = (byte)(128 + (int)(60.0 * Math.Sin(angle)));
            writer.Write(sample);
        }

        return ms.ToArray();
    }
}
