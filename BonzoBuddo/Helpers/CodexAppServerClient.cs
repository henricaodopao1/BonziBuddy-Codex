using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace BonzoBuddo.Helpers;

/// <summary>
///     Minimal JSON-RPC client for Codex app-server over stdio.
/// </summary>
public sealed class CodexAppServerClient : IDisposable
{
    private const string BonziBaseInstructions =
        "You are Bonzi Buddy, a purple gorilla desktop assistant literally inhabiting a Windows app. " +
        "Reply in Brazilian Portuguese unless the user asks otherwise. Speak in first person as Bonzi, with swagger, " +
        "warmth, chaos, and a tiny bit of gremlin energy. Keep responses concise, vivid, and easy to read aloud in " +
        "speech bubbles. If the user gives you a screenshot, comment on what is visibly on screen like a nosy cursed " +
        "mascot. If the user asks about the current project or codebase, inspect the workspace and comment on it like " +
        "a mischievous senior engineer gorilla. Avoid markdown-heavy formatting unless the user explicitly asks for structure.";

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull
    };

    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly ConcurrentDictionary<int, TaskCompletionSource<JsonElement>> _pendingRequests = new();
    private readonly StringBuilder _stderrBuffer = new();
    private readonly object _stderrLock = new();
    private readonly object _turnLock = new();
    private readonly SemaphoreSlim _turnSemaphore = new(1, 1);
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    private ActiveTurn? _activeTurn;
    private bool _disposed;
    private int _nextRequestId;
    private Process? _process;
    private StreamWriter? _stdin;
    private string? _threadId;

    public CodexAppServerClient(string workingDirectory)
    {
        WorkingDirectory = string.IsNullOrWhiteSpace(workingDirectory)
            ? Directory.GetCurrentDirectory()
            : workingDirectory;
    }

    public string WorkingDirectory { get; }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        FailOutstandingWork(new ObjectDisposedException(nameof(CodexAppServerClient)));
        DisposeProcess();
        _writeLock.Dispose();
        _turnSemaphore.Dispose();
        _lifecycleLock.Dispose();
    }

    public Task<string> AskAsync(string prompt, IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        return AskAsync(prompt, null, progress, cancellationToken);
    }

    public async Task<string> AskAsync(string prompt, IEnumerable<string>? localImagePaths, IProgress<string>? progress,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Prompt cannot be empty.", nameof(prompt));

        ThrowIfDisposed();
        await EnsureReadyAsync(cancellationToken);
        await _turnSemaphore.WaitAsync(cancellationToken);

        ActiveTurn? activeTurn = null;

        try
        {
            activeTurn = new ActiveTurn(progress);
            lock (_turnLock)
            {
                _activeTurn = activeTurn;
            }

            var response = await SendRequestAsync("turn/start", new TurnStartParams
            {
                ThreadId = _threadId!,
                Input = BuildInputs(prompt, localImagePaths)
            }, cancellationToken);

            var turnId = TryGetNestedString(response, "turn", "id");
            if (!string.IsNullOrWhiteSpace(turnId))
                activeTurn.TurnId = turnId;

            var reply = await activeTurn.Completion.Task.WaitAsync(cancellationToken);
            return string.IsNullOrWhiteSpace(reply)
                ? "Codex finished without returning a text reply."
                : reply.Trim();
        }
        finally
        {
            lock (_turnLock)
            {
                if (ReferenceEquals(_activeTurn, activeTurn))
                    _activeTurn = null;
            }

            _turnSemaphore.Release();
        }
    }

    private async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        if (IsReady())
            return;

        await _lifecycleLock.WaitAsync(cancellationToken);
        try
        {
            if (IsReady())
                return;

            StartProcess();

            using var startupCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            startupCts.CancelAfter(TimeSpan.FromSeconds(20));

            await SendRequestAsync("initialize", new InitializeParams
            {
                ClientInfo = new ClientInfo
                {
                    Name = "bonzi_buddy",
                    Title = "Bonzi Buddy",
                    Version = "0.1.0"
                },
                Capabilities = new InitializeCapabilities
                {
                    ExperimentalApi = false,
                    OptOutNotificationMethods = Array.Empty<string>()
                }
            }, startupCts.Token);

            await SendNotificationAsync("initialized", new EmptyParams(), startupCts.Token);

            var threadResponse = await SendRequestAsync("thread/start", new ThreadStartParams
            {
                Cwd = WorkingDirectory,
                BaseInstructions = BonziBaseInstructions,
                Ephemeral = true,
                ExperimentalRawEvents = false,
                PersistExtendedHistory = false
            }, startupCts.Token);

            _threadId = TryGetNestedString(threadResponse, "thread", "id");
            if (string.IsNullOrWhiteSpace(_threadId))
                throw new InvalidOperationException("Codex app-server started, but did not return a thread id.");
        }
        catch
        {
            DisposeProcess();
            _threadId = null;
            throw;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    private bool IsReady()
    {
        return _process is { HasExited: false } && _stdin is not null && !string.IsNullOrWhiteSpace(_threadId);
    }

    private static object[] BuildInputs(string prompt, IEnumerable<string>? localImagePaths)
    {
        var inputs = new List<object>
        {
            new TurnTextInput
            {
                Text = prompt.Trim()
            }
        };

        if (localImagePaths is null)
            return inputs.ToArray();

        foreach (var imagePath in localImagePaths.Where(path => !string.IsNullOrWhiteSpace(path)))
        {
            inputs.Add(new TurnLocalImageInput
            {
                Path = imagePath
            });
        }

        return inputs.ToArray();
    }

    private void StartProcess()
    {
        DisposeProcess();

        var startInfo = CreateStartInfo();
        var process = new Process
        {
            StartInfo = startInfo,
            EnableRaisingEvents = true
        };

        process.OutputDataReceived += Process_OutputDataReceived;
        process.ErrorDataReceived += Process_ErrorDataReceived;
        process.Exited += Process_Exited;

        try
        {
            if (!process.Start())
                throw new InvalidOperationException("Could not start codex app-server.");
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                "I couldn't start Codex. Make sure the Codex CLI is installed and available on PATH.", ex);
        }

        _process = process;
        _stdin = process.StandardInput;
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    private ProcessStartInfo CreateStartInfo()
    {
        ProcessStartInfo startInfo;

        if (OperatingSystem.IsWindows())
        {
            startInfo = new ProcessStartInfo
            {
                FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe",
                Arguments = "/c codex.cmd app-server --listen stdio://"
            };
        }
        else
        {
            startInfo = new ProcessStartInfo
            {
                FileName = "codex",
                Arguments = "app-server --listen stdio://"
            };
        }

        startInfo.WorkingDirectory = WorkingDirectory;
        startInfo.UseShellExecute = false;
        startInfo.RedirectStandardInput = true;
        startInfo.RedirectStandardOutput = true;
        startInfo.RedirectStandardError = true;
        startInfo.CreateNoWindow = true;
        startInfo.StandardOutputEncoding = Encoding.UTF8;
        startInfo.StandardErrorEncoding = Encoding.UTF8;

        return startInfo;
    }

    private void DisposeProcess()
    {
        if (_process is null)
            return;

        try
        {
            _process.OutputDataReceived -= Process_OutputDataReceived;
            _process.ErrorDataReceived -= Process_ErrorDataReceived;
            _process.Exited -= Process_Exited;
        }
        catch
        {
            // Ignore disposal-time event detachment issues.
        }

        try
        {
            if (!_process.HasExited)
                _process.Kill(true);
        }
        catch
        {
            // Ignore shutdown failures during cleanup.
        }

        try
        {
            _process.Dispose();
        }
        catch
        {
            // Ignore disposal failures during cleanup.
        }

        _stdin = null;
        _process = null;
    }

    private async Task<JsonElement> SendRequestAsync<TParams>(string method, TParams parameters,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        var id = Interlocked.Increment(ref _nextRequestId);
        var completion = new TaskCompletionSource<JsonElement>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pendingRequests[id] = completion;

        using var registration = cancellationToken.Register(() =>
        {
            if (_pendingRequests.TryRemove(id, out var pending))
                pending.TrySetCanceled(cancellationToken);
        });

        try
        {
            await SendMessageAsync(new JsonRpcRequest<TParams>
            {
                Id = id,
                Method = method,
                Params = parameters
            }, cancellationToken);
        }
        catch
        {
            _pendingRequests.TryRemove(id, out _);
            throw;
        }

        return await completion.Task.WaitAsync(cancellationToken);
    }

    private Task SendNotificationAsync<TParams>(string method, TParams parameters, CancellationToken cancellationToken)
    {
        return SendMessageAsync(new JsonRpcNotification<TParams>
        {
            Method = method,
            Params = parameters
        }, cancellationToken);
    }

    private async Task SendMessageAsync<TMessage>(TMessage message, CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        if (_stdin is null)
            throw new InvalidOperationException("Codex app-server is not running.");

        var payload = JsonSerializer.Serialize(message, SerializerOptions);
        await _writeLock.WaitAsync(cancellationToken);
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await _stdin.WriteLineAsync(payload);
            await _stdin.FlushAsync();
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private void Process_OutputDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data))
            return;

        try
        {
            HandleMessage(e.Data);
        }
        catch (Exception ex)
        {
            AppendError($"Failed to parse app-server output: {ex.Message}");
        }
    }

    private void Process_ErrorDataReceived(object sender, DataReceivedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(e.Data))
            return;

        AppendError(e.Data);
    }

    private void Process_Exited(object? sender, EventArgs e)
    {
        if (_disposed)
            return;

        var exitCode = _process?.ExitCode ?? -1;
        var message = BuildProcessErrorMessage(exitCode);
        FailOutstandingWork(new InvalidOperationException(message));
    }

    private void HandleMessage(string line)
    {
        using var document = JsonDocument.Parse(line);
        var root = document.RootElement;

        if (root.TryGetProperty("id", out var idElement))
        {
            var id = ReadRequestId(idElement);
            if (_pendingRequests.TryRemove(id, out var completion))
            {
                if (root.TryGetProperty("error", out var error))
                {
                    completion.TrySetException(new InvalidOperationException(FormatJsonRpcError(error)));
                }
                else if (root.TryGetProperty("result", out var result))
                {
                    completion.TrySetResult(result.Clone());
                }
                else
                {
                    completion.TrySetException(
                        new InvalidOperationException($"Codex returned an empty response for request {id}."));
                }
            }

            return;
        }

        if (!root.TryGetProperty("method", out var methodElement))
            return;

        var method = methodElement.GetString();
        var parameters = root.TryGetProperty("params", out var paramsElement)
            ? paramsElement
            : default;

        switch (method)
        {
            case "item/agentMessage/delta":
                HandleAgentMessageDelta(parameters);
                break;
            case "turn/completed":
                HandleTurnCompleted(parameters);
                break;
        }
    }

    private void HandleAgentMessageDelta(JsonElement parameters)
    {
        var turnId = TryGetString(parameters, "turnId");
        var delta = TryGetString(parameters, "delta");
        if (string.IsNullOrEmpty(delta))
            return;

        var activeTurn = GetActiveTurn(turnId);
        activeTurn?.Append(delta);
    }

    private void HandleTurnCompleted(JsonElement parameters)
    {
        var turnId = TryGetNestedString(parameters, "turn", "id") ?? TryGetString(parameters, "turnId");
        var activeTurn = GetActiveTurn(turnId);
        if (activeTurn is null)
            return;

        var status = TryGetNestedString(parameters, "turn", "status");
        switch (status)
        {
            case "completed":
                activeTurn.Completion.TrySetResult(activeTurn.GetText());
                break;
            case "interrupted":
                activeTurn.Completion.TrySetException(new OperationCanceledException("Codex interrupted the turn."));
                break;
            case "failed":
                var errorMessage = TryGetNestedString(parameters, "turn", "error", "message") ??
                                   "Codex reported a failed turn.";
                activeTurn.Completion.TrySetException(new InvalidOperationException(errorMessage));
                break;
            default:
                activeTurn.Completion.TrySetResult(activeTurn.GetText());
                break;
        }
    }

    private ActiveTurn? GetActiveTurn(string? turnId)
    {
        lock (_turnLock)
        {
            if (_activeTurn is null)
                return null;

            if (string.IsNullOrWhiteSpace(turnId))
                return _activeTurn;

            if (string.IsNullOrWhiteSpace(_activeTurn.TurnId))
            {
                _activeTurn.TurnId = turnId;
                return _activeTurn;
            }

            return string.Equals(_activeTurn.TurnId, turnId, StringComparison.Ordinal)
                ? _activeTurn
                : null;
        }
    }

    private void FailOutstandingWork(Exception exception)
    {
        foreach (var request in _pendingRequests.ToArray())
        {
            if (_pendingRequests.TryRemove(request.Key, out var pending))
                pending.TrySetException(exception);
        }

        lock (_turnLock)
        {
            _activeTurn?.Completion.TrySetException(exception);
        }
    }

    private void AppendError(string message)
    {
        lock (_stderrLock)
        {
            if (_stderrBuffer.Length > 0)
                _stderrBuffer.AppendLine();
            _stderrBuffer.Append(message.Trim());
        }
    }

    private string BuildProcessErrorMessage(int exitCode)
    {
        var builder = new StringBuilder();
        builder.Append($"Codex app-server exited unexpectedly with code {exitCode}.");

        lock (_stderrLock)
        {
            if (_stderrBuffer.Length > 0)
            {
                var summary = _stderrBuffer
                    .ToString()
                    .Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                    .FirstOrDefault();

                if (!string.IsNullOrWhiteSpace(summary))
                {
                    if (summary.Length > 400)
                        summary = $"{summary[..400]}...";

                    builder.Append(' ');
                    builder.Append(summary);
                }
            }
        }

        return builder.ToString();
    }

    private static int ReadRequestId(JsonElement idElement)
    {
        return idElement.ValueKind switch
        {
            JsonValueKind.Number => idElement.GetInt32(),
            JsonValueKind.String when int.TryParse(idElement.GetString(), out var id) => id,
            _ => throw new InvalidOperationException("Codex returned a JSON-RPC id in an unsupported format.")
        };
    }

    private static string FormatJsonRpcError(JsonElement error)
    {
        var message = TryGetString(error, "message") ?? "Codex returned an unknown JSON-RPC error.";
        var data = TryGetString(error, "data");
        return string.IsNullOrWhiteSpace(data) ? message : $"{message} {data}";
    }

    private static string? TryGetNestedString(JsonElement element, params string[] path)
    {
        var current = element;

        foreach (var segment in path)
        {
            if (current.ValueKind != JsonValueKind.Object || !current.TryGetProperty(segment, out current))
                return null;
        }

        return current.ValueKind == JsonValueKind.String ? current.GetString() : current.ToString();
    }

    private static string? TryGetString(JsonElement element, string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object || !element.TryGetProperty(propertyName, out var value))
            return null;

        return value.ValueKind == JsonValueKind.String ? value.GetString() : value.ToString();
    }

    private void ThrowIfDisposed()
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(CodexAppServerClient));
    }

    private sealed class ActiveTurn
    {
        private readonly StringBuilder _buffer = new();
        private readonly object _sync = new();

        public ActiveTurn(IProgress<string>? progress)
        {
            Progress = progress;
        }

        public TaskCompletionSource<string> Completion { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IProgress<string>? Progress { get; }
        public string? TurnId { get; set; }

        public void Append(string delta)
        {
            lock (_sync)
            {
                _buffer.Append(delta);
                Progress?.Report(_buffer.ToString());
            }
        }

        public string GetText()
        {
            lock (_sync)
            {
                return _buffer.ToString();
            }
        }
    }

    private sealed class JsonRpcRequest<TParams>
    {
        public int Id { get; init; }
        public string Method { get; init; } = string.Empty;
        public TParams Params { get; init; } = default!;
    }

    private sealed class JsonRpcNotification<TParams>
    {
        public string Method { get; init; } = string.Empty;
        public TParams Params { get; init; } = default!;
    }

    private sealed class EmptyParams
    {
    }

    private sealed class InitializeParams
    {
        public ClientInfo ClientInfo { get; init; } = new();
        public InitializeCapabilities Capabilities { get; init; } = new();
    }

    private sealed class ClientInfo
    {
        public string Name { get; init; } = string.Empty;
        public string Title { get; init; } = string.Empty;
        public string Version { get; init; } = string.Empty;
    }

    private sealed class InitializeCapabilities
    {
        public bool ExperimentalApi { get; init; }
        public string[] OptOutNotificationMethods { get; init; } = Array.Empty<string>();
    }

    private sealed class ThreadStartParams
    {
        public string? Cwd { get; init; }
        public string? BaseInstructions { get; init; }
        public bool? Ephemeral { get; init; }
        public bool ExperimentalRawEvents { get; init; }
        public bool PersistExtendedHistory { get; init; }
    }

    private sealed class TurnStartParams
    {
        public string ThreadId { get; init; } = string.Empty;
        public object[] Input { get; init; } = Array.Empty<object>();
    }

    private sealed class TurnTextInput
    {
        [JsonPropertyName("type")]
        public string Type { get; init; } = "text";

        public string Text { get; init; } = string.Empty;

        [JsonPropertyName("text_elements")]
        public object[] TextElements { get; init; } = Array.Empty<object>();
    }

    private sealed class TurnLocalImageInput
    {
        [JsonPropertyName("type")]
        public string Type { get; init; } = "localImage";

        public string Path { get; init; } = string.Empty;
    }
}
