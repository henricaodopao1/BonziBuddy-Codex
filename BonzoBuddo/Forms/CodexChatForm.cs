using BonzoBuddo.BonziAI.Speech;
using BonzoBuddo.Helpers;

namespace BonzoBuddo.Forms;

/// <summary>
///     Bonzi's control room for Codex prompts, project commentary, and opt-in screen watching.
/// </summary>
public sealed class CodexChatForm : Form
{
    private readonly Button _askButton;
    private readonly Bonzi _bonzi;
    private readonly Button _clearButton;
    private readonly CodexAppServerClient _codexClient;
    private readonly BonziHelper _helper;
    private readonly NumericUpDown _intervalBox;
    private readonly TextBox _logBox;
    private readonly TextBox _promptBox;
    private readonly Button _reviewProjectButton;
    private readonly Button _snapshotButton;
    private readonly Label _statusLabel;
    private readonly Label _watchLabel;
    private readonly Button _watchToggleButton;
    private readonly System.Windows.Forms.Timer _watchTimer;

    private string? _lastWatchReply;
    private bool _requestInFlight;
    private bool _watchModeEnabled;

    public CodexChatForm(BonziHelper helper, Bonzi bonzi)
    {
        _helper = helper;
        _bonzi = bonzi;
        _codexClient = new CodexAppServerClient(ResolveWorkingDirectory());
        _watchTimer = new System.Windows.Forms.Timer();
        _watchTimer.Tick += watchTimer_Tick;

        Text = "Ask Codex";
        Name = nameof(CodexChatForm);
        StartPosition = FormStartPosition.CenterScreen;
        MinimumSize = new Size(840, 620);
        ClientSize = new Size(1040, 760);
        Font = new Font("Comic Sans MS", 10.2F, FontStyle.Regular, GraphicsUnit.Point);

        var introLabel = new Label
        {
            AutoSize = false,
            Location = new Point(16, 12),
            Size = new Size(988, 56),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Text =
                "Bonzi can ask Codex for help, roast your repo, and watch your screen if you explicitly enable it."
        };

        var workingDirectoryLabel = new Label
        {
            AutoSize = false,
            Location = new Point(16, 72),
            Size = new Size(988, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Text = $"Workspace: {_codexClient.WorkingDirectory}"
        };

        var promptLabel = new Label
        {
            AutoSize = true,
            Location = new Point(16, 112),
            Text = "Prompt Bonzi"
        };

        _promptBox = new TextBox
        {
            AcceptsReturn = true,
            AcceptsTab = true,
            Location = new Point(16, 140),
            Multiline = true,
            ScrollBars = ScrollBars.Vertical,
            Size = new Size(988, 140),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            PlaceholderText =
                "Tell Bonzi what to do. Ctrl+Enter asks immediately. This same prompt can also steer screen watch comments."
        };
        _promptBox.KeyDown += PromptBox_KeyDown;

        _askButton = new Button
        {
            Location = new Point(16, 296),
            Size = new Size(180, 48),
            Text = "Ask Bonzi",
            Anchor = AnchorStyles.Top | AnchorStyles.Left
        };
        _askButton.Click += askButton_Click;

        _reviewProjectButton = new Button
        {
            Location = new Point(212, 296),
            Size = new Size(210, 48),
            Text = "Roast This Repo",
            Anchor = AnchorStyles.Top | AnchorStyles.Left
        };
        _reviewProjectButton.Click += reviewProjectButton_Click;

        _snapshotButton = new Button
        {
            Location = new Point(438, 296),
            Size = new Size(180, 48),
            Text = "Comment On Screen",
            Anchor = AnchorStyles.Top | AnchorStyles.Left
        };
        _snapshotButton.Click += snapshotButton_Click;

        _clearButton = new Button
        {
            Location = new Point(634, 296),
            Size = new Size(140, 48),
            Text = "Clear Log",
            Anchor = AnchorStyles.Top | AnchorStyles.Left
        };
        _clearButton.Click += clearButton_Click;

        _watchToggleButton = new Button
        {
            Location = new Point(16, 372),
            Size = new Size(180, 48),
            Text = "Start Watching",
            Anchor = AnchorStyles.Top | AnchorStyles.Left
        };
        _watchToggleButton.Click += watchToggleButton_Click;

        var intervalLabel = new Label
        {
            AutoSize = true,
            Location = new Point(214, 383),
            Text = "Every"
        };

        _intervalBox = new NumericUpDown
        {
            Location = new Point(268, 378),
            Size = new Size(80, 32),
            Minimum = 10,
            Maximum = 300,
            Value = 25,
            Anchor = AnchorStyles.Top | AnchorStyles.Left
        };
        _intervalBox.ValueChanged += intervalBox_ValueChanged;

        var secondsLabel = new Label
        {
            AutoSize = true,
            Location = new Point(362, 383),
            Text = "seconds"
        };

        _watchLabel = new Label
        {
            AutoSize = false,
            Location = new Point(438, 372),
            Size = new Size(566, 52),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Text =
                "Watch mode is off. When enabled, Bonzi captures your screen on an interval and comments on what he sees."
        };

        _statusLabel = new Label
        {
            AutoSize = false,
            Location = new Point(16, 438),
            Size = new Size(988, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Text = "Ready."
        };

        var logLabel = new Label
        {
            AutoSize = true,
            Location = new Point(16, 478),
            Text = "Bonzi Transcript"
        };

        _logBox = new TextBox
        {
            Location = new Point(16, 506),
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Vertical,
            Size = new Size(988, 220),
            Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right
        };

        Controls.AddRange(new Control[]
        {
            introLabel,
            workingDirectoryLabel,
            promptLabel,
            _promptBox,
            _askButton,
            _reviewProjectButton,
            _snapshotButton,
            _clearButton,
            _watchToggleButton,
            intervalLabel,
            _intervalBox,
            secondsLabel,
            _watchLabel,
            _statusLabel,
            logLabel,
            _logBox
        });

        UpdateWatchStateUi();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        _watchTimer.Stop();
        _codexClient.Dispose();
        base.OnFormClosed(e);
    }

    public void LaunchWorkspaceReview()
    {
        if (InvokeRequired)
        {
            Invoke(new Action(LaunchWorkspaceReview));
            return;
        }

        _promptBox.Text =
            "Olha esse workspace inteiro e me faz um comentario curto, engracado e util sobre o projeto, em voz de Bonzi. Se achar algo torto, aponta.";
        _ = SendPromptAsync(_promptBox.Text);
    }

    public void StartWatching()
    {
        if (InvokeRequired)
        {
            Invoke(new Action(StartWatching));
            return;
        }

        _watchModeEnabled = true;
        ApplyWatchInterval();
        UpdateWatchStateUi();
        AppendLog("Watch mode enabled.");
    }

    public void StartWatchingSilently()
    {
        if (InvokeRequired)
        {
            Invoke(new Action(StartWatchingSilently));
            return;
        }

        _watchModeEnabled = true;
        ApplyWatchInterval();
        UpdateWatchStateUi();
    }

    public void SetWatchIntervalSeconds(decimal seconds)
    {
        if (InvokeRequired)
        {
            Invoke(new Action<decimal>(SetWatchIntervalSeconds), seconds);
            return;
        }

        var clamped = Math.Max(_intervalBox.Minimum, Math.Min(_intervalBox.Maximum, seconds));
        _intervalBox.Value = clamped;
        ApplyWatchInterval();
        UpdateWatchStateUi();
    }

    public void StopWatching()
    {
        if (InvokeRequired)
        {
            Invoke(new Action(StopWatching));
            return;
        }

        _watchModeEnabled = false;
        _watchTimer.Stop();
        UpdateWatchStateUi();
        AppendLog("Watch mode disabled.");
    }

    private void clearButton_Click(object? sender, EventArgs e)
    {
        if (_requestInFlight)
            return;

        _logBox.Clear();
        _statusLabel.Text = "Ready.";
    }

    private async void askButton_Click(object? sender, EventArgs e)
    {
        await SendPromptAsync(_promptBox.Text);
    }

    private async void reviewProjectButton_Click(object? sender, EventArgs e)
    {
        await SendPromptAsync(
            "Inspeciona o workspace atual e me entrega um comentario curto, afiado e util sobre o codigo como se voce fosse um gorila senior debochado, mas prestativo.");
    }

    private async void snapshotButton_Click(object? sender, EventArgs e)
    {
        await CommentOnScreenAsync(true);
    }

    private void watchToggleButton_Click(object? sender, EventArgs e)
    {
        if (_watchModeEnabled)
            StopWatching();
        else
            StartWatching();
    }

    private void intervalBox_ValueChanged(object? sender, EventArgs e)
    {
        ApplyWatchInterval();
        UpdateWatchStateUi();
    }

    private async void watchTimer_Tick(object? sender, EventArgs e)
    {
        await CommentOnScreenAsync(false);
    }

    private async Task SendPromptAsync(string? promptText)
    {
        var prompt = string.IsNullOrWhiteSpace(promptText)
            ? "Me diz alguma coisa util e caotica, em voz de Bonzi."
            : promptText.Trim();

        var reply = await RunCodexRequestAsync(prompt, null, "Asking Bonzi...", "Bonzi is talking...");
        if (reply is null)
            return;

        AppendLog($"You: {prompt}");
        AppendLog($"Bonzi: {reply}");
        SpeakReply(reply);
    }

    private async Task CommentOnScreenAsync(bool manual)
    {
        if (_requestInFlight)
            return;

        var screenshotDirectory = Path.Combine(Path.GetTempPath(), "BonzoBuddo", "watch");
        var imagePath = ScreenWatchHelper.CaptureVirtualScreen(screenshotDirectory);
        var userPrompt = _promptBox.Text.Trim();

        var prompt = manual
            ? BuildScreenPrompt(
                "Modo vigia opt-in ativado pelo usuario. Olha essa screenshot da tela e comenta o que voce esta vendo de um jeito curto, divertido e observador. Uma ou duas frases no maximo.",
                userPrompt)
            : BuildScreenPrompt(
                "Modo vigia opt-in ativado pelo usuario. Olha a screenshot atual da tela do usuario e comenta rapidamente o que mudou, o que chama atencao ou o que parece importante. Uma frase so, no maximo.",
                userPrompt);

        var status = manual ? "Bonzi is looking at the screen..." : "Watch mode captured a screen.";
        var reply = await RunCodexRequestAsync(prompt, new[] { imagePath }, status, "Bonzi is watching...");
        if (reply is null)
            return;

        AppendLog($"{(manual ? "Screen check" : "Watch mode")}: {reply}");
        if (manual || ShouldSpeakWatchReply(reply))
            SpeakReply(reply);
    }

    private async Task<string?> RunCodexRequestAsync(string prompt, IEnumerable<string>? imagePaths, string statusText,
        string streamingStatusText)
    {
        if (_requestInFlight)
            return null;

        _requestInFlight = true;
        SetBusyState(true);
        _statusLabel.Text = statusText;

        try
        {
            _helper.Stop();
            _helper.Play("Think");
            _helper.Speak(Phrases.Prompts(_bonzi.Data?.Name ?? "friend")["PreCodex"]);

            var progress = new Progress<string>(text =>
            {
                _statusLabel.Text = streamingStatusText;
                if (!string.IsNullOrWhiteSpace(text))
                    UpdateLiveTranscript(text);
            });

            var reply = await _codexClient.AskAsync(prompt, imagePaths, progress);
            _statusLabel.Text = "Bonzi is done.";
            return reply;
        }
        catch (Exception ex)
        {
            _statusLabel.Text = "Bonzi hit an error.";
            AppendLog($"Error: {ex.Message}");
            _helper.Stop();
            _helper.Play("Sad");
            _helper.Speak("Meu cerebro roxo bateu numa parede. O erro ficou registrado na janela.");
            return null;
        }
        finally
        {
            _requestInFlight = false;
            SetBusyState(false);
        }
    }

    private void SetBusyState(bool busy)
    {
        _askButton.Enabled = !busy;
        _reviewProjectButton.Enabled = !busy;
        _snapshotButton.Enabled = !busy;
        _clearButton.Enabled = !busy;
        _watchToggleButton.Enabled = !busy || _watchModeEnabled;
    }

    private void UpdateLiveTranscript(string text)
    {
        var lines = _logBox.Lines.ToList();
        if (lines.Count == 0 || !lines[^1].StartsWith("Bonzi (live): ", StringComparison.Ordinal))
            lines.Add($"Bonzi (live): {text}");
        else
            lines[^1] = $"Bonzi (live): {text}";

        _logBox.Lines = lines.ToArray();
        ScrollLogToEnd();
    }

    private void AppendLog(string text)
    {
        if (_logBox.TextLength > 0)
            _logBox.AppendText($"{Environment.NewLine}{Environment.NewLine}");

        _logBox.AppendText($"[{DateTime.Now:HH:mm:ss}] {text}");
        ScrollLogToEnd();
    }

    private void ScrollLogToEnd()
    {
        _logBox.SelectionStart = _logBox.TextLength;
        _logBox.ScrollToCaret();
    }

    private void ApplyWatchInterval()
    {
        _watchTimer.Interval = (int)_intervalBox.Value * 1000;
        if (_watchModeEnabled)
            _watchTimer.Start();
        else
            _watchTimer.Stop();
    }

    private void UpdateWatchStateUi()
    {
        _watchToggleButton.Text = _watchModeEnabled ? "Stop Watching" : "Start Watching";
        _watchLabel.Text = _watchModeEnabled
            ? $"Watch mode is live. Bonzi will inspect your visible desktop every {_intervalBox.Value} seconds."
            : "Watch mode is off. When enabled, Bonzi captures your screen on an interval and comments on what he sees.";
    }

    private static string BuildScreenPrompt(string systemInstruction, string userPrompt)
    {
        if (string.IsNullOrWhiteSpace(userPrompt))
            return systemInstruction;

        return $"{systemInstruction} Extra instruction from the user: {userPrompt}";
    }

    private async void PromptBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (!e.Control || e.KeyCode != System.Windows.Forms.Keys.Enter)
            return;

        e.SuppressKeyPress = true;
        await SendPromptAsync(_promptBox.Text);
    }

    private static string ResolveWorkingDirectory()
    {
        var current = new DirectoryInfo(AppContext.BaseDirectory);

        while (current is not null)
        {
            if (current.GetFiles("*.sln").Length > 0 || current.GetDirectories(".git").Length > 0)
                return current.FullName;

            current = current.Parent;
        }

        return Directory.GetCurrentDirectory();
    }

    private void SpeakReply(string reply)
    {
        _helper.Stop();
        _helper.Play("Explain");

        foreach (var segment in SplitForSpeech(reply))
            _helper.Speak(segment);
    }

    private static IEnumerable<string> SplitForSpeech(string text)
    {
        const int maxLength = 220;
        var paragraphs = text
            .Replace("\r", string.Empty)
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        foreach (var paragraph in paragraphs)
        {
            var remaining = paragraph;

            while (remaining.Length > maxLength)
            {
                var splitIndex = remaining.LastIndexOfAny(new[] { '.', '!', '?', ';', ',' }, maxLength);
                if (splitIndex < 80)
                    splitIndex = remaining.LastIndexOf(' ', maxLength);
                if (splitIndex < 80)
                    splitIndex = maxLength;

                var chunk = remaining[..splitIndex].Trim();
                if (!string.IsNullOrWhiteSpace(chunk))
                    yield return chunk;

                remaining = splitIndex == maxLength
                    ? remaining[splitIndex..].TrimStart()
                    : remaining[(splitIndex + 1)..].TrimStart();
            }

            if (!string.IsNullOrWhiteSpace(remaining))
                yield return remaining;
        }
    }

    private bool ShouldSpeakWatchReply(string reply)
    {
        var normalized = NormalizeReply(reply);
        if (string.Equals(normalized, _lastWatchReply, StringComparison.Ordinal))
            return false;

        _lastWatchReply = normalized;
        return true;
    }

    private static string NormalizeReply(string reply)
    {
        return string.Join(" ",
            reply
                .ToLowerInvariant()
                .Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
    }
}
