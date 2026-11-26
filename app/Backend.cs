using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace WiiUDownloader;

/// <summary>Talks to wiiu-backend.exe with one JSON object per line.</summary>
public sealed class Backend : IDisposable
{
    private readonly Process _process;
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pending = new();
    private readonly object _writeLock = new();
    private int _nextId;

    /// <summary>Raised on a background thread.</summary>
    public event Action<JsonElement>? Event;

    public Backend()
    {
        var utf8 = new UTF8Encoding(false);
        _process = Process.Start(new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "wiiu-backend.exe"))
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = utf8,
            StandardOutputEncoding = utf8,
        }) ?? throw new InvalidOperationException("Could not start the download backend.");
        _ = Task.Run(ReadLoop);
    }

    public Task<JsonElement> Call(string method, object? parameters = null)
    {
        var id = Interlocked.Increment(ref _nextId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = completion;
        try
        {
            var line = JsonSerializer.Serialize(new { id, method, @params = parameters });
            lock (_writeLock)
            {
                _process.StandardInput.Write(line + "\n");
                _process.StandardInput.Flush();
            }
        }
        catch (IOException e)
        {
            _pending.TryRemove(id, out _);
            completion.TrySetException(e);
        }
        return completion.Task;
    }

    public async Task<T> Call<T>(string method, object? parameters = null) =>
        (await Call(method, parameters)).Deserialize<T>()
        ?? throw new InvalidOperationException($"Empty answer to {method}.");

    private async Task ReadLoop()
    {
        while (await _process.StandardOutput.ReadLineAsync() is { } line)
        {
            try
            {
                using var document = JsonDocument.Parse(line);
                var root = document.RootElement.Clone();
                if (root.TryGetProperty("event", out _))
                {
                    Event?.Invoke(root);
                    continue;
                }
                if (!_pending.TryRemove(root.GetProperty("id").GetInt32(), out var completion)) continue;
                if (root.TryGetProperty("error", out var error))
                    completion.TrySetException(new InvalidOperationException(error.GetString()));
                else
                    completion.TrySetResult(root.GetProperty("result"));
            }
            catch (JsonException e)
            {
                Debug.WriteLine(e);
            }
        }

        foreach (var id in _pending.Keys)
            if (_pending.TryRemove(id, out var completion))
                completion.TrySetException(new InvalidOperationException("The download backend stopped."));
    }

    public void Dispose()
    {
        try
        {
            _process.StandardInput.Close();
            if (!_process.WaitForExit(1500)) _process.Kill();
        }
        catch (Exception e) when (e is IOException or InvalidOperationException)
        {
            Debug.WriteLine(e);
        }
        _process.Dispose();
    }
}
