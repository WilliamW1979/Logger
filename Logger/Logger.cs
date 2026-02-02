using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;

public interface IEncryptor
{
    byte[] EncryptString(string Data, string Key);
}

public class Logger : IDisposable
{
    private static readonly TimeSpan ShutdownTimeout = TimeSpan.FromSeconds(5);
    private readonly string FilePath;
    private readonly string EncryptionKey;
    private readonly IEncryptor? Encryptor;
    private readonly bool EchoToConsole;
    private readonly TimeSpan? RetryTimeout;
    private static readonly bool IsDebug = CheckIfMainProgramDebug();
    private readonly ConcurrentQueue<string> LogQueue = new();
    private readonly Task WorkerTask;
    private readonly CancellationTokenSource Cts = new();
    private readonly SemaphoreSlim FileSemaphore = new(1, 1);

    public Logger(string Path, string Key = "", bool EchoToConsole = true, TimeSpan? RetryTimeout = null, IEncryptor? Encryptor = null)
    {
        FilePath = Path;
        EncryptionKey = Key;
        this.Encryptor = Encryptor;
        this.EchoToConsole = EchoToConsole;
        this.RetryTimeout = RetryTimeout;
        string DirectoryPath = System.IO.Path.GetDirectoryName(FilePath) ?? "";
        if (!string.IsNullOrEmpty(DirectoryPath) && !Directory.Exists(DirectoryPath))
            Directory.CreateDirectory(DirectoryPath);
        WorkerTask = Task.Run(ProcessQueueAsync);
    }

    private static bool CheckIfMainProgramDebug()
    {
        Assembly? main = Assembly.GetEntryAssembly();
        if (main == null) return false;
        DebuggableAttribute? da = main.GetCustomAttribute<DebuggableAttribute>();
        return da != null && da.IsJITTrackingEnabled && da.IsJITOptimizerDisabled;
    }

    public Task InfoAsync(string Message) => EnqueueAsync("[INFO] " + Message);
    public Task InformationAsync(string Message) => InfoAsync(Message);
    public Task WarnAsync(string Message) => EnqueueAsync("[WARN] " + Message);
    public Task WarningAsync(string Message) => WarnAsync(Message);
    public Task ErrorAsync(string Message) => EnqueueAsync("[ERROR] " + Message);
    public Task FatalAsync(string Message) => EnqueueAsync("[FATAL] " + Message);
    public Task DebugAsync(string Message) => IsDebug ? EnqueueAsync("[DEBUG] " + Message) : Task.CompletedTask;
    public void Info(string Message) => Enqueue("[INFO] " + Message);
    public void Information(string Message) => Info(Message);
    public void Warn(string Message) => Enqueue("[WARN] " + Message);
    public void Warning(string Message) => Warn(Message);
    public void Error(string Message) => Enqueue("[ERROR] " + Message);
    public void Fatal(string Message) => Enqueue("[FATAL] " + Message);
    public void Debug(string Message) { if (IsDebug) Enqueue("[DEBUG] " + Message); }

    private Task EnqueueAsync(string Message)
    {
        LogQueue.Enqueue(Message);
        return Task.CompletedTask;
    }

    private void Enqueue(string Message) => LogQueue.Enqueue(Message);

    private async Task ProcessQueueAsync()
    {
        while (!Cts.IsCancellationRequested || !LogQueue.IsEmpty)
        {
            if (LogQueue.IsEmpty) { await Task.Delay(10, Cts.Token).ContinueWith(_ => { }); continue; }
            await FileSemaphore.WaitAsync();
            try
            {
                StringBuilder Batch = new();
                while (LogQueue.TryDequeue(out string? message))
                {
                    string Timestamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff");
                    Batch.Append('[').Append(Timestamp).Append("] ").Append(message).Append(Environment.NewLine);
                }
                await WriteBatchAsync(Batch.ToString());
            }
            finally { FileSemaphore.Release(); }
        }
    }

    private async Task WriteBatchAsync(string content)
    {
        int delayMs = 25;
        Stopwatch elapsed = Stopwatch.StartNew();
        while (true)
        {
            try
            {
                if (Encryptor != null)
                {
                    byte[] EncryptedData = Encryptor.EncryptString(content, EncryptionKey);
                    await using FileStream fs = new(FilePath, FileMode.Append, FileAccess.Write, FileShare.Read, 4096, true);
                    await fs.WriteAsync(EncryptedData);
                }
                else
                    await File.AppendAllTextAsync(FilePath, content, Encoding.UTF8);
                if (EchoToConsole) Console.Write(content);
                return;
            }
            catch (IOException) when (CanRetry(elapsed.Elapsed))
            {
                await Task.Delay(delayMs);
                delayMs = Math.Min(delayMs * 2, 1000);
            }
            catch (Exception ex)
            {
                Console.Error.Write($"[LOGGER FAILURE] Could not write log batch after {elapsed.Elapsed.TotalSeconds:F1}s of retrying: {ex.Message}{Environment.NewLine}");
                return;
            }
        }
    }

    private bool CanRetry(TimeSpan elapsed) => Cts.IsCancellationRequested ? elapsed < ShutdownTimeout : RetryTimeout is null || elapsed < RetryTimeout;

    public async Task FlushAsync()
    {
        while (!LogQueue.IsEmpty)
            await Task.Delay(5);
        await FileSemaphore.WaitAsync();
        FileSemaphore.Release();
    }

    public void Flush()
    {
        while (!LogQueue.IsEmpty)
            Thread.Sleep(5);
        FileSemaphore.Wait();
        FileSemaphore.Release();
    }

    public void Dispose()
    {
        Cts.Cancel();
        WorkerTask.Wait();
        Cts.Dispose();
        FileSemaphore.Dispose();
    }
}