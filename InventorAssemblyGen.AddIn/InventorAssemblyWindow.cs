using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Shapes;
using System.Windows.Threading;
using InventorAssemblyGen.Core;
using InventorAssemblyGen.Core.Assistant;
using InventorAssemblyGen.Core.Builders;
using InventorAssemblyGen.Core.LLM;
using InventorAssemblyGen.Core.Models;
using InventorAssemblyGen.Core.Projects;
using InventorAssemblyGen.Core.Services;
using Forms = System.Windows.Forms;

namespace InventorAssemblyGen.AddIn
{
    /// <summary>
    /// The in-Inventor assistant: a chat that streams replies, turns the conversation into a plan card, and
    /// builds the approved plan into a new folder. The window runs on Inventor's UI thread, so everything except
    /// the Inventor COM calls (HTTP, log writes, settings saves) is kept off it.
    /// </summary>
    public partial class InventorAssemblyWindow : Window
    {
        private static readonly HttpClient Http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        private static readonly string[] ProviderIds = { "lmstudio", "openai", "anthropic", "githubcopilot", "claude-cli", "codex-cli", "gemini-cli" };
        private static readonly string[] ProviderLabels = { "LM Studio (local)", "OpenAI (ChatGPT)", "Anthropic (Claude)", "GitHub Copilot", "Claude Code CLI (your login)", "Codex CLI (your login)", "Gemini CLI (your login)" };
        private static readonly string[] ProviderNames = { "LM Studio", "OpenAI", "Anthropic", "GitHub Copilot", "Claude Code CLI", "Codex CLI", "Gemini CLI" };
        private static readonly TimeSpan ModelListTimeout = TimeSpan.FromSeconds(15);
        private const string NotStreamedStage = "Waiting for full reply (this provider is not streamed)";
        private const string WaitingStage = "Waiting for the model";
        private const string ThinkingStage = "Thinking";
        private const string NotStoppableBuild = "The simple planner's build cannot be stopped part-way";
        private const string ConceptOnly = "Concept layout only - not validated for manufacture or safety.";

        private readonly Inventor.Application _application;
        private readonly string _settingsPath;
        private readonly string _activityLogPath;
        private readonly AssistantSettings _settings;
        private readonly ActivityLog _log;
        private readonly AssistantSession _session = new AssistantSession();
        private readonly RecentProjectStore _recentFolders;
        private readonly ProtectedKeyStore _keyStore;
        private readonly ObservableCollection<TranscriptItem> _transcript = new ObservableCollection<TranscriptItem>();

        private readonly DispatcherTimer _flushTimer;
        private readonly DispatcherTimer _elapsedTimer;
        private readonly DispatcherTimer _detailsTimer;
        private readonly DispatcherTimer _probeTimer;
        private readonly UiLatencyStats _probeWindow = new UiLatencyStats();
        private readonly UiLatencyStats _probeSession = new UiLatencyStats();
        private readonly Stopwatch _probeClock = new Stopwatch();
        private readonly Stopwatch _probeReportClock = new Stopwatch();

        private readonly object _streamLock = new object();
        private readonly StringBuilder _streamContent = new StringBuilder();
        private ChatBubbleItem _streamTarget;
        private bool _streamShowsContent;
        private bool _streamSawReasoning;
        private int _streamDeltas;
        private TimeSpan? _streamFirstContent;
        private ChatBubbleItem _designLinkBubble;

        private readonly Stopwatch _operationClock = new Stopwatch();
        private CancellationTokenSource _operation;
        private string _stage;
        private AssistantTheme _theme;
        private int _modelLoadVersion;
        private bool _suppressSettingEvents;
        private string _consentedProvider;
        private string _lastDetailsEntry;
        private PlanCardItem _currentCard;
        private string _provisionalPlanRoot;

        private ListBox _transcriptList;
        private ToggleButton _chip;
        private Ellipse _chipDot;
        private TextBlock _chipText;
        private Popup _flyout;
        private ComboBox _providerCombo;
        private TextBox _endpointBox;
        private ComboBox _modelCombo;
        private PasswordBox _apiKeyBox;
        private Button _testButton;
        private Button _connectCliButton;
        private TextBlock _flyoutMessage;
        private UIElement[] _endpointRow;
        private UIElement[] _apiKeyRow;
        private TextBlock _saveFolderText;
        private Button _changeFolderButton;
        private TextBox _composer;
        private Button _sendButton;
        private Button _planButton;
        private Button _stopButton;
        private TextBlock _statusText;
        private ToggleButton _detailsToggle;
        private UIElement _detailsPanel;
        private TextBox _detailsBox;

        public InventorAssemblyWindow(Inventor.Application inventorApplication, RecentDocumentStore recentDocuments = null)
        {
            _application = inventorApplication ?? throw new ArgumentNullException(nameof(inventorApplication));
            string settingsDirectory = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "InventorAssemblyGen");
            _settingsPath = System.IO.Path.Combine(settingsDirectory, "settings.json");
            _activityLogPath = System.IO.Path.Combine(settingsDirectory, "activity.log");
            _recentFolders = new RecentProjectStore(System.IO.Path.Combine(settingsDirectory, "recent-projects.json"));
            _keyStore = new ProtectedKeyStore(System.IO.Path.Combine(settingsDirectory, "keys"));
            _log = new ActivityLog(_activityLogPath);
            _log.WriteFailed += message => Dispatcher.BeginInvoke(new Action(() => SetStatus(message, "Brush.Warning")));
            _settings = AssistantSettings.Load(_settingsPath);

            Title = "Inventor Assistant";
            Width = 760;
            Height = 820;
            MinWidth = 520;
            MinHeight = 480;
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
            FontFamily = new System.Windows.Media.FontFamily("Segoe UI");
            FontSize = 13;

            _theme = AssistantTheme.FromWindows();
            Resources.MergedDictionaries.Add(AssistantTheme.CreateStyles());
            _theme.Apply(Resources);
            SetResourceReference(BackgroundProperty, "Brush.Window");
            SetResourceReference(ForegroundProperty, "Brush.Text");

            Content = BuildLayout();
            WireEvents();
            ApplySettingsToControls();

            _flushTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Normal, (s, e) => FlushStream(), Dispatcher) { IsEnabled = false };
            _elapsedTimer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Normal, (s, e) => UpdateStatusLine(), Dispatcher) { IsEnabled = false };
            _detailsTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (s, e) => RefreshDetails(), Dispatcher) { IsEnabled = false };
            _probeTimer = new DispatcherTimer(TimeSpan.FromMilliseconds(100), DispatcherPriority.Normal, (s, e) => ProbeTick(), Dispatcher) { IsEnabled = false };

            Loaded += Window_Loaded;
            Activated += (sender, args) =>
            {
                RefreshThemeIfChanged();
                if (_session.State != AssistantState.Building)
                    RefreshSaveFolderState();
            };

            AddTranscript(new ChatBubbleItem(
                "Assistant",
                "Describe what you want to build. I'll ask about anything unclear. Press Design it when you're ready - " +
                "nothing is created in Inventor until you click Build in Inventor.",
                false));
            SetStatus("Ready", "Brush.Subtle");
            UpdateCommands();
        }

        /// <summary>Kept for <see cref="PluginServer"/>; recently opened files are listed by Inventor itself now.</summary>
        public void RefreshRecentDocuments()
        {
        }

        public void ReportRecentDocumentError(string path, Exception exception)
        {
            _log.Write($"Could not add recently opened Inventor file '{path}': {exception}");
        }

        private string ProviderId => _settings.Provider;

        private int ProviderIndex => Math.Max(0, Array.IndexOf(ProviderIds, _settings.Provider));

        private string ProviderName => ProviderNames[ProviderIndex];

        /// <summary>The AI command-line tool behind the current provider, or null for an HTTP provider.</summary>
        private CliKind? ProviderCli => ProviderId switch
        {
            "claude-cli" => CliKind.Claude,
            "codex-cli" => CliKind.Codex,
            "gemini-cli" => CliKind.Gemini,
            _ => null
        };

        /// <summary>
        /// Cached, because command requery runs on every input event and Directory.Exists can block on an offline
        /// share. Refreshed by <see cref="UpdateSaveFolderText"/> (on change, activation and before a build).
        /// </summary>
        private bool SaveFolderAvailable => _saveFolderAvailable;

        private bool _saveFolderAvailable;

        private void WireEvents()
        {
            _composer.PreviewKeyDown += (sender, args) =>
            {
                if (args.Key == Key.Enter && (Keyboard.Modifiers & ModifierKeys.Shift) == 0)
                {
                    args.Handled = true;
                    Send();
                }
            };
            _composer.TextChanged += (sender, args) => UpdateComposerButtons();
            _sendButton.Click += (sender, args) => Send();
            _planButton.Click += (sender, args) => Plan();
            _stopButton.Click += (sender, args) => Stop();
            _changeFolderButton.Click += (sender, args) => ShowFolderMenu();
            _detailsToggle.Checked += (sender, args) => SetDetailsOpen(true);
            _detailsToggle.Unchecked += (sender, args) => SetDetailsOpen(false);

            _providerCombo.SelectionChanged += (sender, args) =>
            {
                if (_suppressSettingEvents || _providerCombo.SelectedIndex < 0)
                    return;
                _settings.Provider = ProviderIds[_providerCombo.SelectedIndex];
                _consentedProvider = null;
                UpdateProviderRows();
                SaveSettingsInBackground();
                _ = LoadModelsAsync();
            };
            _endpointBox.LostFocus += (sender, args) =>
            {
                string endpoint = _endpointBox.Text.Trim();
                if (string.Equals(endpoint, _settings.Endpoint, StringComparison.Ordinal))
                    return;
                _settings.Endpoint = endpoint;
                SaveSettingsInBackground();
                _ = LoadModelsAsync();
            };
            _modelCombo.SelectionChanged += (sender, args) =>
            {
                if (_suppressSettingEvents || _modelCombo.SelectedItem is not string model)
                    return;
                _settings.Model = model;
                SetChip("Brush.Success", $"{ProviderName} · {model}");
                SaveSettingsInBackground();
                UpdateCommands();
            };
            _testButton.Click += (sender, args) =>
            {
                string key = _apiKeyBox.Password?.Trim();
                if (!string.IsNullOrEmpty(key) && ProviderId != "lmstudio" && ProviderCli == null)
                {
                    try
                    {
                        _keyStore.Save(ProviderId, key);
                    }
                    catch (Exception ex)
                    {
                        _flyoutMessage.Text = "Could not store the API key: " + ex.Message;
                        _log.Write("Could not store the API key: " + ex.Message);
                        return;
                    }
                    _apiKeyBox.Clear();
                }
                _endpointBox.GetBindingExpression(TextBox.TextProperty)?.UpdateSource();
                _settings.Endpoint = _endpointBox.Text.Trim();
                SaveSettingsInBackground();
                _ = LoadModelsAsync();
            };
            _connectCliButton.Click += async (sender, args) =>
            {
                _connectCliButton.IsEnabled = false;
                _flyoutMessage.Text = "Connecting the installed AI command-line tools to Inventor...";
                try
                {
                    IReadOnlyList<string> lines = await Task.Run(() => CliConnector.ConnectAllAsync(CliConnector.DefaultServerPath));
                    string summary = string.Join("\n", lines);
                    _flyoutMessage.Text = summary + "\nThey can now use the Inventor tools while Inventor is running.";
                    _log.Write("Connect CLIs to Inventor: " + string.Join(" | ", lines));
                }
                catch (Exception ex)
                {
                    _flyoutMessage.Text = "Could not connect the command-line tools: " + ex.Message;
                    _log.Write("Connect CLIs to Inventor failed: " + ex);
                }
                finally
                {
                    _connectCliButton.IsEnabled = true;
                }
            };
        }

        private void ApplySettingsToControls()
        {
            _suppressSettingEvents = true;
            _providerCombo.SelectedIndex = ProviderIndex;
            _endpointBox.Text = _settings.Endpoint;
            _suppressSettingEvents = false;
            UpdateProviderRows();
            UpdateSaveFolderText();
            SetChip("Brush.Subtle", $"{ProviderName} · {(_settings.Model ?? "no model")}");
        }

        private void UpdateProviderRows()
        {
            bool local = ProviderId == "lmstudio";
            CliKind? cli = ProviderCli;
            foreach (UIElement element in _endpointRow)
                element.Visibility = local ? Visibility.Visible : Visibility.Collapsed;
            foreach (UIElement element in _apiKeyRow)
                element.Visibility = local || cli != null ? Visibility.Collapsed : Visibility.Visible;
            _flyoutMessage.Text = cli != null
                ? $"Uses the sign-in you already have in {ProviderName}; no API key needed. Its own file and shell tools stay off. Replies are not streamed and take a few seconds longer."
                : local
                ? "Replies stream from LM Studio's local server."
                : ProviderId == "anthropic"
                    ? "Your key is stored encrypted for your Windows user only. Anthropic replies are not streamed."
                    : "Your key is stored encrypted for your Windows user only.";
        }

        private void Window_Loaded(object sender, RoutedEventArgs e)
        {
            _composer.Focus();
            _probeClock.Start();
            _probeReportClock.Start();
            _probeTimer.Start();
            _ = LoadModelsAsync();
            // Only fill an empty setting; a saved folder that is missing stays visible as "not available".
            if (string.IsNullOrWhiteSpace(_settings.SaveFolder))
                Dispatcher.BeginInvoke(new Action(UseActiveProjectAsDefaultFolder), DispatcherPriority.ApplicationIdle);
        }

        protected override void OnClosed(EventArgs e)
        {
            _operation?.Cancel();
            foreach (DispatcherTimer timer in new[] { _flushTimer, _elapsedTimer, _detailsTimer, _probeTimer })
                timer.Stop();
            if (_probeSession.Count > 0)
                _log.Write("Window closed. Session " + _probeSession.Describe());
            _log.Dispose();
            base.OnClosed(e);
        }

        // ---- Models and provider ----------------------------------------------------------------------------

        private async Task LoadModelsAsync()
        {
            int version = ++_modelLoadVersion;
            SetChip("Brush.Warning", $"{ProviderName} · loading models…");
            try
            {
                IChatProvider provider = CreateProvider("model-discovery");
                IReadOnlyList<string> ids;
                using (var timeout = new CancellationTokenSource(ModelListTimeout))
                {
                    try
                    {
                        ids = await provider.GetModelsAsync(timeout.Token);
                    }
                    catch (OperationCanceledException) when (timeout.IsCancellationRequested)
                    {
                        throw new TimeoutException($"{ProviderName} did not list its models within {ModelListTimeout.TotalSeconds:0} s.");
                    }
                }
                if (version != _modelLoadVersion)
                    return;

                IReadOnlyList<string> models = ModelCatalog.Filter(ids);
                _suppressSettingEvents = true;
                _modelCombo.ItemsSource = models;
                _modelCombo.SelectedItem = ModelCatalog.ChooseSelected(models, _settings.Model);
                _suppressSettingEvents = false;
                _log.Write($"{ProviderName} models: {string.Join(", ", ids)}");

                if (models.Count == 0)
                {
                    SetChip("Brush.Error", $"{ProviderName} · no chat model");
                    _flyoutMessage.Text = "The server answered but lists no chat model. Load one in LM Studio, then press Test connection.";
                }
                else
                {
                    _settings.Model = (string)_modelCombo.SelectedItem;
                    SetChip("Brush.Success", $"{ProviderName} · {_settings.Model}");
                    SaveSettingsInBackground();
                }
            }
            catch (MissingApiKeyException ex)
            {
                if (version != _modelLoadVersion)
                    return;
                SetChip("Brush.Subtle", $"{ProviderName} · add API key");
                _flyoutMessage.Text = ex.Message;
            }
            catch (Exception ex)
            {
                if (version != _modelLoadVersion)
                    return;
                ErrorText error = AssistantErrorText.From(ex, ProviderName, _settings.Endpoint);
                SetChip("Brush.Error", $"{ProviderName} · not connected");
                _flyoutMessage.Text = error.Sentence + " " + error.Hint;
                SetStatus(error.Sentence, "Brush.Error");
                _log.Write("Model list failed: " + ex);
            }
            finally
            {
                _suppressSettingEvents = false;
                UpdateCommands();
            }
        }

        private IChatProvider CreateProvider(string model)
        {
            if (ProviderId == "lmstudio")
                return new OpenAiChatProvider(Http, _settings.Endpoint, model, null);
            if (ProviderCli is CliKind cli)
                return new CliChatProvider(cli, CliLocator.Find(cli), model);

            string key = _keyStore.Load(ProviderId);
            if (string.IsNullOrWhiteSpace(key))
                throw new MissingApiKeyException($"Add your {ProviderName} API key: click the connection chip at the top right.");

            return ProviderId switch
            {
                "openai" => new OpenAiChatProvider(Http, OpenAiChatProvider.DefaultBaseUrl, model, key),
                "anthropic" => new AnthropicChatProvider(Http, AnthropicChatProvider.DefaultBaseUrl, model, key),
                "githubcopilot" => new GitHubCopilotChatProvider(Http, GitHubCopilotChatProvider.DefaultBaseUrl, model, key),
                _ => throw new InvalidOperationException($"Unsupported provider '{ProviderId}'.")
            };
        }

        private bool TryCreateChatProvider(out IChatProvider provider)
        {
            provider = null;
            try
            {
                if (string.IsNullOrWhiteSpace(_settings.Model) || _modelCombo.Items.Count == 0)
                {
                    AddNotice("Choose a model first.", "Click the connection chip at the top right and pick a model.", isError: true);
                    return false;
                }
                provider = CreateProvider(_settings.Model);
            }
            catch (Exception ex)
            {
                ShowError(ex);
                return false;
            }

            if (!provider.IsRemote || _consentedProvider == ProviderId)
                return true;
            MessageBoxResult consent = MessageBox.Show(
                this,
                $"Your conversation will be sent to {ProviderName}. Continue?",
                "Send to cloud AI",
                MessageBoxButton.YesNo,
                MessageBoxImage.Question,
                MessageBoxResult.No);
            if (consent != MessageBoxResult.Yes)
            {
                SetStatus("Nothing was sent.", "Brush.Warning");
                return false;
            }
            _consentedProvider = ProviderId;
            return true;
        }

        // ---- Send -------------------------------------------------------------------------------------------

        private async void Send()
        {
            string draft = _composer.Text;
            if (!_session.CanSend(draft) || !TryCreateChatProvider(out IChatProvider provider))
                return;

            _session.BeginSend(draft);
            _composer.Clear();
            HideDesignLink();
            AddTranscript(new ChatBubbleItem("You", draft.Trim(), true));
            var bubble = new ChatBubbleItem(ProviderName, string.Empty, false);
            AddTranscript(bubble);
            bool streams = provider is IStreamingChatProvider;
            StartStream(bubble, showContent: true);
            BeginOperation(streams ? WaitingStage : NotStreamedStage);
            try
            {
                List<ChatMessage> conversation = _session.Conversation.ToList();
                string reply = provider is IStreamingChatProvider streaming
                    ? await streaming.StreamAsync(conversation, OnDelta, _operation.Token)
                    : await provider.CompleteAsync(conversation, _operation.Token);
                StopStream();
                bubble.Thinking = null;
                bubble.Text = string.IsNullOrWhiteSpace(reply) ? "(The model returned no text. Try again, or pick another model.)" : reply;
                _session.CompleteReply(reply);
                LogTurn("Reply", "done", reply?.Length ?? 0);
                if (!string.IsNullOrWhiteSpace(reply))
                    ShowDesignLink(bubble);
                SetStatus(_session.State == AssistantState.PlanReady ? "Plan ready. Build it, or press Design it again for a new one." : "Ready", "Brush.Subtle");
            }
            catch (OperationCanceledException) when (_operation.IsCancellationRequested)
            {
                StopStream();
                bubble.Thinking = null;
                LogTurn("Reply", "stopped", bubble.Text?.Length ?? 0);
                bubble.Text = (bubble.Text + " (stopped)").Trim();
                _session.Cancelled();
                SetStatus("Stopped. The partial reply was not added to the conversation.", "Brush.Warning");
            }
            catch (Exception ex)
            {
                StopStream();
                bubble.Thinking = null;
                LogTurn("Reply", "failed", bubble.Text?.Length ?? 0);
                if (!bubble.HasText)
                    _transcript.Remove(bubble);
                else
                    bubble.Text += " (cut off)";
                _session.Fail();
                ShowError(ex);
            }
            finally
            {
                EndOperation();
            }
        }

        // ---- Plan -------------------------------------------------------------------------------------------

        private async void Plan()
        {
            string draft = _composer.Text;
            if (!_session.CanPlan(draft) || !TryCreateChatProvider(out IChatProvider provider))
                return;

            _session.BeginPlan(draft);
            HideDesignLink();
            if (!string.IsNullOrWhiteSpace(draft))
            {
                AddTranscript(new ChatBubbleItem("You", draft.Trim(), true));
                _composer.Clear();
            }
            var bubble = new ChatBubbleItem(ProviderName, string.Empty, false) { Thinking = "Writing the plan…" };
            AddTranscript(bubble);
            StartStream(bubble, showContent: false);
            BeginOperation(provider is IStreamingChatProvider ? WaitingStage : NotStreamedStage);
            try
            {
                List<ChatMessage> conversation = _session.ConversationForPlanning().ToList();
                PlanFailureKind? failure = null;
                string reason = null;
                MachineDesignPlanResult result = null;
                try
                {
                    result = await new MachineDesignPlanner(provider).CreatePlanAsync(conversation, OnDelta, _operation.Token);
                    if (!result.Validation.IsValid)
                    {
                        failure = PlanFailureKind.Invalid;
                        reason = result.Validation.Errors.Count == 1
                            ? result.Validation.Errors[0]
                            : string.Format(CultureInfo.CurrentCulture, "{0} (and {1} more problem(s); see Details)", result.Validation.Errors[0], result.Validation.Errors.Count - 1);
                        _log.Write("Plan problems: " + string.Join(" | ", result.Validation.Errors));
                    }
                }
                catch (InvalidDataException ex)
                {
                    failure = PlanFailureKind.Unparseable;
                    reason = ex.Message;
                }
                StopStream();
                _transcript.Remove(bubble);

                if (failure == null)
                {
                    LogTurn("Design", result.Attempts > 1 ? "detailed plan ready after one correction" : "detailed plan ready", _streamContent.Length);
                    ShowMachinePlan(result.Plan);
                    return;
                }

                LogTurn("Design", $"detailed plan rejected ({failure})", _streamContent.Length);
                _log.Write($"Detailed plan rejected ({failure}): {reason}");
                if (!PlanFallbackPolicy.ShouldFallBack(ProviderId, failure.Value))
                {
                    AddNotice($"The AI's plan could not be used: {Shorten(reason)}",
                        "Press Design it again (local models often succeed on a second try), or add missing details in the chat.", isError: true);
                    _session.Fail();
                    return;
                }

                AddNotice($"The detailed planner's plan was rejected: {Shorten(reason)} Trying the simple box/cylinder planner.", null, isInfo: true);
                _stage = "Planning with the simple planner";
                UpdateStatusLine();
                AssemblyPlan simple = await PlanSimpleAsync(conversation, _operation.Token);
                LogTurn("Design", "simple plan ready", 0);
                ShowSimplePlan(simple);
            }
            catch (OperationCanceledException) when (_operation.IsCancellationRequested)
            {
                StopStream();
                _transcript.Remove(bubble);
                LogTurn("Design", "stopped", 0);
                _session.Cancelled();
                SetStatus("Planning stopped.", "Brush.Warning");
            }
            catch (Exception ex)
            {
                StopStream();
                _transcript.Remove(bubble);
                LogTurn("Design", "failed", 0);
                _session.Fail();
                ShowError(ex);
            }
            finally
            {
                EndOperation();
            }
        }

        private async Task<AssemblyPlan> PlanSimpleAsync(IReadOnlyList<ChatMessage> conversation, CancellationToken token)
        {
            var trace = new TraceWriter();
            trace.OnWrite += _log.Write;
            var generator = new LmStudioPlanGenerator(Http, new LmStudioOptions(_settings.Endpoint, _settings.Model), trace);
            List<LmStudioMessage> messages = conversation
                .Where(m => m.Role != ChatRole.System)
                .Select(m => new LmStudioMessage(m.Role == ChatRole.User ? "user" : "assistant", m.Content))
                .ToList();
            // Planned into a provisional folder; the plan is moved into its real build folder at build time.
            _provisionalPlanRoot = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "InventorAssistant", Guid.NewGuid().ToString("N"));
            return await generator.GeneratePlanAsync(messages, _provisionalPlanRoot, token);
        }

        private void ShowMachinePlan(MachineDesignPlan plan)
        {
            var lines = new List<string>
            {
                string.Format(CultureInfo.CurrentCulture, "{0} part(s), {1} placement(s)", plan.Parts.Count, plan.Occurrences.Count)
            };
            lines.AddRange(plan.Parts.Select(part => string.Format(CultureInfo.CurrentCulture, "• {0}: {1} feature(s)", part.Name, part.Features.Count)));
            if (plan.Assumptions.Count > 0)
                lines.Add("Assumptions: " + string.Join("; ", plan.Assumptions));
            if (plan.UnresolvedDecisions.Count > 0)
                lines.Add("Open decisions: " + string.Join("; ", plan.UnresolvedDecisions));
            lines.Add(ConceptOnly);
            ShowPlanCard(plan, $"Plan · {plan.Name}", plan.Name, lines);
        }

        private void ShowSimplePlan(AssemblyPlan plan)
        {
            var lines = new List<string>
            {
                string.Format(CultureInfo.CurrentCulture, "{0} part(s), {1} subassembly(ies) · simple planner", plan.Parts.Count, plan.SubAssemblies.Count)
            };
            foreach (PartDefinition part in plan.Parts)
            {
                string size = part.Type switch
                {
                    PartType.Box => string.Format(CultureInfo.CurrentCulture, "{0} × {1} × {2} mm", part.Dimensions.Width, part.Dimensions.Depth, part.Dimensions.Height),
                    PartType.Cylinder => string.Format(CultureInfo.CurrentCulture, "radius {0} mm, length {1} mm", part.Dimensions.Radius, part.Dimensions.Length),
                    _ => "custom geometry"
                };
                lines.Add($"• {part.Name} ({part.Type}; {size})");
            }
            lines.Add(ConceptOnly);
            ShowPlanCard(plan, $"Plan · {plan.Name}", plan.Name, lines);
        }

        private void ShowPlanCard(object plan, string title, string planName, List<string> lines)
        {
            if (_currentCard != null)
                _currentCard.IsCurrent = false;
            PlanCardItem card = null;
            card = new PlanCardItem
            {
                Title = title,
                Lines = lines,
                BuildCommand = new RelayCommand(() => Build(card), () => card.IsCurrent && _session.CanBuild(SaveFolderAvailable)),
                ReviseCommand = new RelayCommand(Revise, () => card.IsCurrent && _session.State == AssistantState.PlanReady)
            };
            card.TargetText = DescribeTarget(planName);
            _currentCard = card;
            _session.CompletePlan(plan, title + Environment.NewLine + string.Join(Environment.NewLine, lines));
            AddTranscript(card);
            SetStatus("Plan ready. Review it, then Build in Inventor.", "Brush.Success");
        }

        private string DescribeTarget(string planName)
        {
            if (!SaveFolderAvailable)
                return "Choose a save folder (Change… above) before building.";
            return "Will create: " + BuildFolderNamer.NextFreeFolder(_settings.SaveFolder, planName);
        }

        private void Revise()
        {
            _composer.Focus();
            SetStatus("Describe what to change, then press Design it again.", "Brush.Subtle");
        }

        // ---- Build ------------------------------------------------------------------------------------------

        private async void Build(PlanCardItem card)
        {
            RefreshSaveFolderState();
            if (!card.IsCurrent || !_session.CanBuild(SaveFolderAvailable))
            {
                if (!SaveFolderAvailable)
                    AddNotice(_saveFolderText.Text, "Choose another folder with Change… above.", isError: true);
                return;
            }

            object plan = _session.CurrentPlan;
            string planName = plan is MachineDesignPlan machinePlan ? machinePlan.Name : ((AssemblyPlan)plan).Name;
            string target;
            try
            {
                target = BuildFolderNamer.NextFreeFolder(_settings.SaveFolder, planName);
            }
            catch (Exception ex)
            {
                ShowError(ex);
                return;
            }
            card.TargetText = "Building into: " + target;

            bool stoppable = plan is MachineDesignPlan;
            _session.BeginBuild(stoppable);
            BeginOperation("Building in Inventor");
            var report = new GenerationReport();
            var trace = new TraceWriter();
            trace.OnWrite += _log.Write;
            try
            {
                Directory.CreateDirectory(target);
                _log.Write($"Building '{planName}' into {target}");
                if (plan is MachineDesignPlan machine)
                {
                    var progress = new Progress<BuildProgress>(p =>
                    {
                        _stage = string.Format(CultureInfo.CurrentCulture, "Building {0} ({1} of {2})", p.Name, p.Step, p.Total);
                        UpdateStatusLine();
                    });
                    MachineBuildResult result = await new MachineDesignBuilder(_application, trace).BuildAsync(
                        machine, target, report, progress, _operation.Token,
                        async () => await Dispatcher.Yield(DispatcherPriority.Background));
                    LogReport(report);

                    if (result.Cancelled)
                    {
                        RemoveIfEmpty(target);
                        AddNotice(
                            result.PartPaths.Count == 0
                                ? "Build stopped before any file was created."
                                : $"Build stopped. {result.PartPaths.Count} file(s) were created and kept in {target}.",
                            result.PartPaths.Count == 0 ? null : string.Join(", ", result.PartPaths.Select(System.IO.Path.GetFileName)),
                            isInfo: true,
                            actions: result.PartPaths.Count == 0 ? null : new[] { new NoticeAction("Open folder", new RelayCommand(() => OpenInExplorer(target))) });
                        card.TargetText = DescribeTarget(planName);
                        _session.Cancelled();
                        SetStatus("Build stopped.", "Brush.Warning");
                        return;
                    }
                    if (!result.IsComplete)
                    {
                        GenerationEntry failed = report.Entries.LastOrDefault(entry => entry.Status == GenerationStatus.Failed);
                        RemoveIfEmpty(target);
                        AddNotice(
                            $"The build stopped at a failure: {failed?.Scope} {failed?.Name}: {failed?.Message}",
                            result.PartPaths.Count == 0
                                ? "No files were created. See Details for the full report."
                                : $"{result.PartPaths.Count} file(s) were saved in {target}. See Details for the full report.",
                            isError: true,
                            actions: result.PartPaths.Count == 0 ? null : new[] { new NoticeAction("Open folder", new RelayCommand(() => OpenInExplorer(target))) });
                        card.TargetText = DescribeTarget(planName);
                        _session.Fail();
                        SetStatus("Build failed.", "Brush.Error");
                        return;
                    }
                    BuildSucceeded(card, target, result.AssemblyPath, result.PartPaths.Count, report);
                }
                else
                {
                    var simple = (AssemblyPlan)plan;
                    AssemblyPlanRelocator.Relocate(simple, simple.OutputDirectory ?? _provisionalPlanRoot, target);
                    _stage = "Building in Inventor (cannot be stopped part-way)";
                    UpdateStatusLine();
                    await Dispatcher.Yield(DispatcherPriority.Background);
                    using (var generator = new AssemblyGenerator(_application, trace))
                        generator.GenerateFromPlan(simple, target, report);
                    LogReport(report);
                    SaveSimpleProject(simple, target, report);
                    BuildSucceeded(card, target, simple.TopAssembly.FilePath, simple.Parts.Count, report);
                }
            }
            catch (Exception ex)
            {
                LogReport(report);
                RemoveIfEmpty(target);
                card.TargetText = DescribeTarget(planName);
                _session.Fail();
                ShowError(ex);
            }
            finally
            {
                EndOperation();
            }
        }

        private void BuildSucceeded(PlanCardItem card, string target, string assemblyPath, int partCount, GenerationReport report)
        {
            card.TargetText = "Built into: " + target;
            card.IsCurrent = false;
            _session.CompleteBuild();
            RememberRecentFolder(_settings.SaveFolder);
            string sentence = report.HasFailures
                ? $"Built with problems: {report.CompletionMessage}"
                : string.Format(CultureInfo.CurrentCulture, "Created {0} part(s) and {1} in {2}.", partCount, System.IO.Path.GetFileName(assemblyPath), target);
            AddNotice(sentence, null, isError: false, isInfo: report.HasFailures, actions: new[]
            {
                new NoticeAction("Open assembly", new RelayCommand(() => OpenAssembly(assemblyPath))),
                new NoticeAction("Open folder", new RelayCommand(() => OpenInExplorer(target)))
            });
            _log.Write($"Build finished in {FormatElapsed(_operationClock.Elapsed)}: {assemblyPath}");
            SetStatus(report.HasFailures ? "Built with problems. See Details." : "Done.", report.HasFailures ? "Brush.Warning" : "Brush.Success");
        }

        private void SaveSimpleProject(AssemblyPlan plan, string target, GenerationReport report)
        {
            try
            {
                var diagnostics = new GenerationRunDiagnostics
                {
                    StartedAtUtc = DateTimeOffset.UtcNow - _operationClock.Elapsed,
                    EndedAtUtc = DateTimeOffset.UtcNow,
                    RequestText = string.Join(Environment.NewLine, _session.Conversation.Where(m => m.Role == ChatRole.User).Select(m => m.Content)),
                    OutputDirectory = target,
                    Errors = report.Entries.Where(e => e.Status == GenerationStatus.Failed).Select(e => $"{e.Scope}/{e.Name}: {e.Message}").ToList(),
                    Status = report.HasFailures ? GenerationRunStatus.Failed : GenerationRunStatus.Succeeded,
                    Message = report.CompletionMessage
                };
                new GenerationRunDiagnosticsStore().Save(target, diagnostics);
                new InventorProjectStore().Save(target, new InventorProjectManifest
                {
                    DisplayName = System.IO.Path.GetFileName(target),
                    Source = "LM Studio",
                    Description = diagnostics.RequestText,
                    Plan = plan,
                    Files = plan.Parts.Select(part => System.IO.Path.GetRelativePath(target, part.FilePath))
                        .Concat(plan.SubAssemblies.Select(item => System.IO.Path.GetRelativePath(target, item.FilePath)))
                        .Append(System.IO.Path.GetRelativePath(target, plan.TopAssembly.FilePath))
                        .ToList()
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log.Write("Could not save the project manifest: " + ex.Message);
            }
        }

        /// <summary>Removes a build folder this window created if the build left it empty; never touches files.</summary>
        private void RemoveIfEmpty(string folder)
        {
            try
            {
                if (Directory.Exists(folder) && !Directory.EnumerateFileSystemEntries(folder).Any())
                    Directory.Delete(folder);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                _log.Write($"Could not remove the empty folder {folder}: {ex.Message}");
            }
        }

        private void LogReport(GenerationReport report)
        {
            foreach (GenerationEntry entry in report.Entries)
                _log.Write($"[{entry.Status}] {entry.Scope} {entry.Name}: {entry.Message}");
        }

        private void OpenAssembly(string path)
        {
            try
            {
                _application.Documents.Open(path, true);
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
        }

        private void OpenInExplorer(string path, bool select = false)
        {
            try
            {
                Process.Start(new ProcessStartInfo("explorer.exe", select ? $"/select,\"{path}\"" : $"\"{path}\"") { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                ShowError(ex);
            }
        }

        // ---- Stop and operation state -----------------------------------------------------------------------

        private void Stop()
        {
            if (!_session.CanStop || _operation == null)
                return;
            _session.RequestStop();
            _stage = _session.State == AssistantState.Building ? "Stopping after the current part" : "Stopping";
            _log.Write("Stop requested by the user.");
            _operation.Cancel();
            UpdateCommands();
            UpdateStatusLine();
        }

        private void BeginOperation(string stage)
        {
            lock (_streamLock)
                _streamDeltas = 0;
            _operation = new CancellationTokenSource();
            _operationClock.Restart();
            _stage = stage;
            _elapsedTimer.Start();
            UpdateCommands();
            UpdateStatusLine();
        }

        private void EndOperation()
        {
            _elapsedTimer.Stop();
            _operationClock.Stop();
            _operation?.Dispose();
            _operation = null;
            UpdateCommands();
        }

        private void UpdateCommands()
        {
            bool busy = _session.State == AssistantState.Streaming || _session.State == AssistantState.Planning || _session.State == AssistantState.Building;
            _sendButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            _planButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;
            _stopButton.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
            _stopButton.IsEnabled = _session.CanStop;
            _stopButton.ToolTip = _session.State == AssistantState.Building && !_session.BuildIsStoppable ? NotStoppableBuild : "Stop";
            _stopButton.Content = _session.IsStopping ? "Stopping…" : "Stop";
            _changeFolderButton.IsEnabled = !busy;
            UpdateComposerButtons();
            CommandManager.InvalidateRequerySuggested();
        }

        private void UpdateComposerButtons()
        {
            string draft = _composer.Text;
            _sendButton.IsEnabled = _session.CanSend(draft);
            _planButton.IsEnabled = _session.CanPlan(draft);
        }

        private void UpdateStatusLine()
        {
            if (_operation == null)
                return;
            var text = new StringBuilder(_stage).Append(" · ").Append(FormatElapsed(_operationClock.Elapsed));
            int deltas;
            lock (_streamLock)
                deltas = _streamDeltas;
            double seconds = _operationClock.Elapsed.TotalSeconds;
            if (deltas > 5 && seconds > 1)
                text.Append(string.Format(CultureInfo.CurrentCulture, " · ~{0:0} tok/s", deltas / seconds));
            SetStatus(text.ToString(), "Brush.Subtle");
        }

        private static string FormatElapsed(TimeSpan elapsed) =>
            elapsed.TotalHours >= 1 ? elapsed.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture) : elapsed.ToString(@"mm\:ss", CultureInfo.InvariantCulture);

        // ---- Streaming --------------------------------------------------------------------------------------

        private void ShowDesignLink(ChatBubbleItem bubble)
        {
            HideDesignLink();
            bubble.DesignCommand = new RelayCommand(Plan, () => _session.CanPlan(null));
            bubble.ShowDesignAction = true;
            _designLinkBubble = bubble;
        }

        private void HideDesignLink()
        {
            if (_designLinkBubble != null)
                _designLinkBubble.ShowDesignAction = false;
            _designLinkBubble = null;
        }

        /// <summary>One line per reply or design so a run can be checked from the activity log alone.</summary>
        private void LogTurn(string kind, string outcome, int characters)
        {
            TimeSpan? first;
            lock (_streamLock)
                first = _streamFirstContent;
            _log.Write(string.Format(
                CultureInfo.InvariantCulture,
                "{0} from {1} · {2}: {3}first text {4}, total {5:0.0} s, {6} chars, {7} pieces",
                kind,
                ProviderName,
                _settings.Model,
                outcome + "; ",
                first.HasValue ? first.Value.TotalSeconds.ToString("0.0", CultureInfo.InvariantCulture) + " s" : "none",
                _operationClock.Elapsed.TotalSeconds,
                characters,
                _streamDeltas));
        }

        private void StartStream(ChatBubbleItem target, bool showContent)
        {
            lock (_streamLock)
            {
                _streamContent.Clear();
                _streamDeltas = 0;
                _streamSawReasoning = false;
                _streamFirstContent = null;
            }
            _streamTarget = target;
            _streamShowsContent = showContent;
            _flushTimer.Start();
        }

        /// <summary>Called on a thread-pool thread for every streamed piece; the 50 ms timer moves it to the UI.</summary>
        private void OnDelta(ChatStreamDelta delta)
        {
            lock (_streamLock)
            {
                if (_streamFirstContent == null && !string.IsNullOrEmpty(delta.Content))
                    _streamFirstContent = _operationClock.Elapsed;
                _streamContent.Append(delta.Content);
                if (!string.IsNullOrEmpty(delta.Reasoning))
                    _streamSawReasoning = true;
                _streamDeltas++;
            }
        }

        private void FlushStream()
        {
            if (_streamTarget == null)
                return;
            string content;
            bool sawReasoning;
            lock (_streamLock)
            {
                content = _streamContent.ToString();
                sawReasoning = _streamSawReasoning;
            }

            double seconds = _operationClock.Elapsed.TotalSeconds;
            string waiting = sawReasoning
                ? string.Format(CultureInfo.CurrentCulture, "Thinking… {0:0} s", seconds)
                : string.Format(CultureInfo.CurrentCulture, "Waiting for the model… {0:0} s", seconds);
            if (_streamShowsContent)
            {
                if (content.Length > 0)
                {
                    _streamTarget.Thinking = null;
                    if (!string.Equals(_streamTarget.Text, content, StringComparison.Ordinal))
                    {
                        _streamTarget.Text = content;
                        ScrollToEnd();
                    }
                }
                else
                {
                    _streamTarget.Thinking = waiting;
                }
            }
            else
            {
                _streamTarget.Thinking = content.Length > 0
                    ? string.Format(CultureInfo.CurrentCulture, "Writing the plan… {0:N0} characters", content.Length)
                    : waiting;
            }

            if (_stage == WaitingStage || _stage == ThinkingStage)
                _stage = content.Length > 0 ? (_streamShowsContent ? "Streaming" : "Writing the plan") : sawReasoning ? ThinkingStage : WaitingStage;
        }

        private void StopStream()
        {
            _flushTimer.Stop();
            FlushStream();
            _streamTarget = null;
        }

        // ---- Transcript, status and errors ------------------------------------------------------------------

        private void AddTranscript(TranscriptItem item)
        {
            _transcript.Add(item);
            ScrollToEnd();
        }

        private void ScrollToEnd()
        {
            if (_transcript.Count > 0)
                _transcriptList.ScrollIntoView(_transcript[_transcript.Count - 1]);
        }

        private void AddNotice(string sentence, string hint, bool isError = false, bool isInfo = false, IReadOnlyList<NoticeAction> actions = null)
        {
            AddTranscript(new NoticeItem
            {
                Sentence = sentence,
                Hint = hint,
                IsError = isError,
                IsInfo = isInfo,
                Actions = actions ?? Array.Empty<NoticeAction>()
            });
        }

        private void ShowError(Exception ex)
        {
            _log.Write("ERROR: " + ex);
            if (ex is MissingApiKeyException)
            {
                AddNotice(ex.Message, null, isError: true);
                SetStatus(ex.Message, "Brush.Error");
                return;
            }
            ErrorText error = AssistantErrorText.From(ex, ProviderName, _settings.Endpoint);
            AddNotice(error.Sentence, error.Hint, isError: true);
            SetStatus(error.Sentence, "Brush.Error");
        }

        private void SetStatus(string text, string brushKey)
        {
            _statusText.Text = text;
            _statusText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
        }

        private void SetChip(string dotBrushKey, string text)
        {
            _chipDot.SetResourceReference(Shape.FillProperty, dotBrushKey);
            _chipText.Text = text;
        }

        private static string Shorten(string text)
        {
            const int limit = 220;
            if (string.IsNullOrWhiteSpace(text))
                return string.Empty;
            text = text.Trim();
            string shortened = text.Length <= limit ? text : text.Substring(0, limit) + "…";
            return shortened.EndsWith(".", StringComparison.Ordinal) || shortened.EndsWith("…", StringComparison.Ordinal) ? shortened : shortened + ".";
        }

        // ---- Save folder ------------------------------------------------------------------------------------

        private void ShowFolderMenu()
        {
            var menu = new ContextMenu { PlacementTarget = _changeFolderButton, Placement = PlacementMode.Bottom };
            try
            {
                foreach (string folder in _recentFolders.Load().ProjectPaths.Where(Directory.Exists).Take(8))
                    AddFolderItem(menu, folder, folder);
            }
            catch (Exception ex)
            {
                _log.Write($"Could not read recent folders: {ex.Message}");
            }
            string active = ActiveProjectWorkspace();
            if (active != null)
            {
                if (menu.Items.Count > 0)
                    menu.Items.Add(new Separator());
                AddFolderItem(menu, "Active Inventor project: " + active, active);
            }
            if (menu.Items.Count > 0)
                menu.Items.Add(new Separator());
            var browse = new MenuItem { Header = "Browse…" };
            browse.Click += (sender, args) =>
            {
                string chosen = ChooseFolder(_settings.SaveFolder);
                if (chosen != null)
                    SetSaveFolder(chosen);
            };
            menu.Items.Add(browse);
            menu.IsOpen = true;
        }

        private void AddFolderItem(ContextMenu menu, string header, string folder)
        {
            var item = new MenuItem { Header = header, IsChecked = string.Equals(folder, _settings.SaveFolder, StringComparison.OrdinalIgnoreCase) };
            item.Click += (sender, args) => SetSaveFolder(folder);
            menu.Items.Add(item);
        }

        private void SetSaveFolder(string folder)
        {
            _settings.SaveFolder = System.IO.Path.GetFullPath(folder);
            RememberRecentFolder(_settings.SaveFolder);
            SaveSettingsInBackground();
            RefreshSaveFolderState();
        }

        /// <summary>Re-checks the save folder and updates the Saving-to line, the current card and the commands.</summary>
        private void RefreshSaveFolderState()
        {
            bool wasAvailable = _saveFolderAvailable;
            string shown = _saveFolderText.Text;
            UpdateSaveFolderText();
            if (wasAvailable == _saveFolderAvailable && shown == _saveFolderText.Text && _session.State != AssistantState.PlanReady)
                return;
            if (_currentCard != null && _currentCard.IsCurrent && _session.CurrentPlan != null)
            {
                string planName = _session.CurrentPlan is MachineDesignPlan machine ? machine.Name : ((AssemblyPlan)_session.CurrentPlan).Name;
                _currentCard.TargetText = DescribeTarget(planName);
            }
            UpdateCommands();
        }

        private void RememberRecentFolder(string folder)
        {
            try
            {
                _recentFolders.AddOrUpdate(folder);
            }
            catch (Exception ex)
            {
                _log.Write($"Could not update recent folders: {ex.Message}");
            }
        }

        private void UpdateSaveFolderText()
        {
            _saveFolderAvailable = !string.IsNullOrWhiteSpace(_settings.SaveFolder) && Directory.Exists(_settings.SaveFolder);
            if (SaveFolderAvailable)
            {
                _saveFolderText.Text = _settings.SaveFolder;
                _saveFolderText.ToolTip = _settings.SaveFolder;
                _saveFolderText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            }
            else
            {
                _saveFolderText.Text = string.IsNullOrWhiteSpace(_settings.SaveFolder)
                    ? "Choose a folder to save builds"
                    : "The save folder is not available: " + _settings.SaveFolder;
                _saveFolderText.ToolTip = null;
                _saveFolderText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Warning");
            }
        }

        private void UseActiveProjectAsDefaultFolder()
        {
            string active = ActiveProjectWorkspace();
            if (active != null && string.IsNullOrWhiteSpace(_settings.SaveFolder))
                SetSaveFolder(active);
        }

        private string ActiveProjectWorkspace()
        {
            try
            {
                Inventor.DesignProject active = _application.DesignProjectManager.ActiveDesignProject;
                if (active == null)
                    return null;
                string workspace = active.WorkspacePath;
                if (string.IsNullOrWhiteSpace(workspace))
                    workspace = System.IO.Path.GetDirectoryName(active.FullFileName);
                return !string.IsNullOrWhiteSpace(workspace) && Directory.Exists(workspace) ? System.IO.Path.GetFullPath(workspace) : null;
            }
            catch (Exception ex)
            {
                _log.Write("Could not read the active Inventor project: " + ex.Message);
                return null;
            }
        }

        private static string ChooseFolder(string initialPath)
        {
            using var dialog = new Forms.FolderBrowserDialog
            {
                Description = "Choose where builds are saved. Each build gets its own new subfolder.",
                UseDescriptionForTitle = true,
                ShowNewFolderButton = true
            };
            if (!string.IsNullOrWhiteSpace(initialPath) && Directory.Exists(initialPath))
                dialog.SelectedPath = initialPath;
            return dialog.ShowDialog() == Forms.DialogResult.OK ? dialog.SelectedPath : null;
        }

        private void SaveSettingsInBackground()
        {
            var snapshot = new AssistantSettings
            {
                Provider = _settings.Provider,
                Endpoint = _settings.Endpoint,
                Model = _settings.Model,
                SaveFolder = _settings.SaveFolder
            };
            string path = _settingsPath;
            Task.Run(() =>
            {
                try
                {
                    snapshot.Save(path);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    _log.Write("Could not save settings: " + ex.Message);
                }
            });
        }

        // ---- Details, theme and latency probe ----------------------------------------------------------------

        private void SetDetailsOpen(bool open)
        {
            _detailsPanel.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
            _detailsToggle.Content = open ? "Details ▾" : "Details ▸";
            if (open)
            {
                _lastDetailsEntry = null;
                RefreshDetails();
                _detailsTimer.Start();
            }
            else
            {
                _detailsTimer.Stop();
            }
        }

        private void RefreshDetails()
        {
            IReadOnlyList<string> entries = _log.Snapshot();
            string last = entries.Count == 0 ? null : entries[entries.Count - 1];
            if (ReferenceEquals(last, _lastDetailsEntry))
                return;
            _lastDetailsEntry = last;
            _detailsBox.Text = string.Join(Environment.NewLine, entries);
            _detailsBox.ScrollToEnd();
        }

        private void RefreshThemeIfChanged()
        {
            AssistantTheme current = AssistantTheme.FromWindows();
            if (current.Matches(_theme))
                return;
            _theme = current;
            _theme.Apply(Resources);
        }

        private void ProbeTick()
        {
            TimeSpan lag = _probeClock.Elapsed - TimeSpan.FromMilliseconds(100);
            _probeClock.Restart();
            _probeWindow.Add(lag);
            _probeSession.Add(lag);
            if (_probeReportClock.Elapsed < TimeSpan.FromSeconds(30))
                return;
            if (_probeWindow.Max > TimeSpan.FromMilliseconds(100))
                _log.Write(_probeWindow.Describe());
            _probeWindow.Reset();
            _probeReportClock.Restart();
        }

        private sealed class MissingApiKeyException : InvalidOperationException
        {
            public MissingApiKeyException(string message) : base(message)
            {
            }
        }
    }
}
