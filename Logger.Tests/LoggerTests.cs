using System.Text;
using Xunit;

namespace LoggerTests;

public class LoggerTests : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);
    private readonly string Dir = Path.Combine(Path.GetTempPath(), "LoggerTests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(Dir))
            Directory.Delete(Dir, true);
    }

    private string NewLogPath() => Path.Combine(Dir, Guid.NewGuid().ToString("N") + ".log");

    // Dispose() blocks, so run it on the thread pool and fail the test instead of hanging the run.
    private static Task DisposeWithTimeout(global::Logger logger) => Task.Run(logger.Dispose).WaitAsync(Timeout);

    [Fact]
    public async Task Dispose_WritesQueuedMessagesInOrder()
    {
        string path = NewLogPath();
        global::Logger logger = new(path);
        logger.Info("first");
        logger.Warn("second");
        logger.Error("third");

        await DisposeWithTimeout(logger);

        string[] lines = File.ReadAllLines(path);
        Assert.Equal(3, lines.Length);
        Assert.EndsWith("[INFO] first", lines[0]);
        Assert.EndsWith("[WARN] second", lines[1]);
        Assert.EndsWith("[ERROR] third", lines[2]);
    }

    [Fact]
    public async Task Dispose_WithEncryptor_WritesQueuedMessages()
    {
        string path = NewLogPath();
        global::Logger logger = new(path, "key", new PrefixEncryptor());
        logger.Fatal("boom");

        await DisposeWithTimeout(logger);

        string content = File.ReadAllText(path);
        Assert.StartsWith("key|", content);
        Assert.Contains("[FATAL] boom", content);
    }

    [Fact]
    public async Task Dispose_WritesEveryMessageFromConcurrentWriters()
    {
        string path = NewLogPath();
        global::Logger logger = new(path);
        Parallel.For(0, 4, writer =>
        {
            for (int i = 0; i < 250; i++)
                logger.Info($"writer {writer} message {i}");
        });

        await DisposeWithTimeout(logger);

        Assert.Equal(1000, File.ReadAllLines(path).Length);
    }

    [Fact]
    public async Task Dispose_CanBeCalledTwice()
    {
        string path = NewLogPath();
        global::Logger logger = new(path);
        logger.Info("once");

        await DisposeWithTimeout(logger);
        await DisposeWithTimeout(logger);

        Assert.Single(File.ReadAllLines(path));
    }

    [Fact]
    public async Task Flush_AfterDispose_ReturnsWithoutThrowing()
    {
        string path = NewLogPath();
        global::Logger logger = new(path);
        logger.Info("before dispose");
        await DisposeWithTimeout(logger);
        logger.Info("after dispose");

        await Task.Run(logger.Flush).WaitAsync(Timeout);
        await logger.FlushAsync().WaitAsync(Timeout);

        Assert.Single(File.ReadAllLines(path));
    }

    [Fact]
    public void Flush_ReturnsOnlyAfterQueuedMessagesAreWritten()
    {
        string path = NewLogPath();
        using global::Logger logger = new(path);
        for (int i = 0; i < 50; i++)
        {
            logger.Info("message " + i);
            logger.Flush();
            Assert.EndsWith("[INFO] message " + i, File.ReadAllLines(path)[^1]);
        }
    }

    [Fact]
    public async Task FlushAsync_ReturnsOnlyAfterQueuedMessagesAreWritten()
    {
        string path = NewLogPath();
        using global::Logger logger = new(path);
        for (int i = 0; i < 50; i++)
        {
            await logger.InfoAsync("message " + i);
            await logger.FlushAsync();
            Assert.EndsWith("[INFO] message " + i, File.ReadAllLines(path)[^1]);
        }
    }

    private sealed class PrefixEncryptor : IEncryptor
    {
        public byte[] EncryptString(string Data, string Key) => Encoding.UTF8.GetBytes(Key + "|" + Data);
    }
}
