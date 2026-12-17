using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace InventorAssemblyGen.AddIn
{
    public abstract class TranscriptItem : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;

        protected void Set<T>(ref T field, T value, [CallerMemberName] string name = null, params string[] alsoChanged)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
                return;
            field = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
            foreach (string other in alsoChanged)
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(other));
        }
    }

    public sealed class ChatBubbleItem : TranscriptItem
    {
        private string _text;
        private string _thinking;

        public ChatBubbleItem(string speaker, string text, bool isUser)
        {
            Speaker = speaker;
            _text = text;
            IsUser = isUser;
        }

        public string Speaker { get; }
        public bool IsUser { get; }
        public string Text { get => _text; set => Set(ref _text, value, nameof(Text), nameof(HasText)); }
        public bool HasText => !string.IsNullOrEmpty(_text);
        public string Thinking { get => _thinking; set => Set(ref _thinking, value, nameof(Thinking), nameof(HasThinking)); }
        public bool HasThinking => !string.IsNullOrEmpty(_thinking);
        public ICommand DesignCommand { get; set; }
        private bool _showDesignAction;
        public bool ShowDesignAction { get => _showDesignAction; set => Set(ref _showDesignAction, value); }
    }

    public sealed class PlanCardItem : TranscriptItem
    {
        private string _targetText;
        private bool _isCurrent = true;

        public string Title { get; init; }
        public IReadOnlyList<string> Lines { get; init; }
        public ICommand BuildCommand { get; init; }
        public ICommand ReviseCommand { get; init; }
        public string TargetText { get => _targetText; set => Set(ref _targetText, value); }
        public bool IsCurrent { get => _isCurrent; set => Set(ref _isCurrent, value); }
    }

    public sealed record NoticeAction(string Label, ICommand Command);

    public sealed class NoticeItem : TranscriptItem
    {
        public string Sentence { get; init; }
        public string Hint { get; init; }
        public bool HasHint => !string.IsNullOrWhiteSpace(Hint);
        public bool IsError { get; init; }
        public bool IsInfo { get; init; }
        public IReadOnlyList<NoticeAction> Actions { get; init; } = Array.Empty<NoticeAction>();
    }

    internal sealed class RelayCommand : ICommand
    {
        private readonly Action _execute;
        private readonly Func<bool> _canExecute;

        public RelayCommand(Action execute, Func<bool> canExecute = null)
        {
            _execute = execute;
            _canExecute = canExecute;
        }

        public event EventHandler CanExecuteChanged
        {
            add => CommandManager.RequerySuggested += value;
            remove => CommandManager.RequerySuggested -= value;
        }

        public bool CanExecute(object parameter) => _canExecute?.Invoke() ?? true;

        public void Execute(object parameter) => _execute();
    }

    public partial class InventorAssemblyWindow
    {
        private UIElement BuildLayout()
        {
            var root = new Grid { Margin = new Thickness(16, 12, 16, 12) };
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            AddAt(root, BuildHeader(), 0);
            AddAt(root, BuildSaveLine(), 1);

            _transcriptList = new ListBox
            {
                ItemsSource = _transcript,
                ItemContainerStyle = (Style)FindResource("TranscriptItem"),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                Margin = new Thickness(0, 8, 0, 8),
                Focusable = false
            };
            ScrollViewer.SetHorizontalScrollBarVisibility(_transcriptList, ScrollBarVisibility.Disabled);
            ScrollViewer.SetCanContentScroll(_transcriptList, true);
            VirtualizingPanel.SetIsVirtualizing(_transcriptList, true);
            VirtualizingPanel.SetVirtualizationMode(_transcriptList, VirtualizationMode.Recycling);
            VirtualizingPanel.SetScrollUnit(_transcriptList, ScrollUnit.Pixel);
            AddAt(root, _transcriptList, 2);

            AddAt(root, BuildComposer(), 3);
            AddAt(root, BuildStatusStrip(), 4);
            AddAt(root, BuildDetailsPanel(), 5);
            return root;
        }

        private UIElement BuildHeader()
        {
            var header = new DockPanel { LastChildFill = true, Margin = new Thickness(0, 0, 0, 8) };

            _chipDot = new Ellipse { Width = 8, Height = 8, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
            _chipText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 320 };
            var chipContent = new StackPanel { Orientation = Orientation.Horizontal };
            chipContent.Children.Add(_chipDot);
            chipContent.Children.Add(_chipText);
            chipContent.Children.Add(Dim(new TextBlock { Text = "  ▾", VerticalAlignment = VerticalAlignment.Center }));
            _chip = new ToggleButton { Content = chipContent, Style = (Style)FindResource("ChipToggle"), ToolTip = "AI provider and model" };
            DockPanel.SetDock(_chip, Dock.Right);

            _flyout = new Popup
            {
                PlacementTarget = _chip,
                Placement = PlacementMode.Bottom,
                StaysOpen = false,
                AllowsTransparency = true,
                Child = BuildSettingsFlyout()
            };
            _flyout.SetBinding(Popup.IsOpenProperty, new Binding(nameof(ToggleButton.IsChecked)) { Source = _chip, Mode = BindingMode.TwoWay });

            var title = new TextBlock
            {
                Text = "Inventor Assistant",
                FontSize = 20,
                FontWeight = FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            title.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");

            header.Children.Add(_chip);
            header.Children.Add(_flyout);
            header.Children.Add(title);
            return header;
        }

        private UIElement BuildSettingsFlyout()
        {
            var grid = new Grid { Width = 380 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            _providerCombo = new ComboBox { ItemsSource = ProviderLabels };
            _endpointBox = new TextBox();
            _modelCombo = new ComboBox();
            _apiKeyBox = new PasswordBox();
            _testButton = new Button { Content = "Test connection", HorizontalAlignment = HorizontalAlignment.Left };
            _connectCliButton = new Button
            {
                Content = "Connect Claude / Codex / Gemini CLI to Inventor",
                Style = (Style)FindResource("LinkButton"),
                HorizontalAlignment = HorizontalAlignment.Left,
                Margin = new Thickness(0, 6, 0, 0),
                ToolTip = "Adds the Inventor connector ('inventor' MCP server) to each installed AI command-line tool, so it can work in Inventor from any terminal."
            };
            _flyoutMessage = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) };
            _flyoutMessage.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Subtle");

            int row = 0;
            AddSettingRow(grid, ref row, "Provider", _providerCombo);
            _endpointRow = AddSettingRow(grid, ref row, "Server URL", _endpointBox);
            AddSettingRow(grid, ref row, "Model", _modelCombo);
            _apiKeyRow = AddSettingRow(grid, ref row, "API key", _apiKeyBox);
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_testButton, row);
            Grid.SetColumn(_testButton, 1);
            grid.Children.Add(_testButton);
            row++;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_connectCliButton, row);
            Grid.SetColumn(_connectCliButton, 1);
            grid.Children.Add(_connectCliButton);
            row++;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            Grid.SetRow(_flyoutMessage, row);
            Grid.SetColumnSpan(_flyoutMessage, 2);
            grid.Children.Add(_flyoutMessage);

            var border = new Border
            {
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 6, 0, 0),
                BorderThickness = new Thickness(1),
                Child = grid
            };
            border.SetResourceReference(Border.BackgroundProperty, "Brush.Surface");
            border.SetResourceReference(Border.BorderBrushProperty, "Brush.Border");
            return border;
        }

        private UIElement[] AddSettingRow(Grid grid, ref int row, string label, FrameworkElement input)
        {
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 8) };
            text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            input.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(text, row);
            Grid.SetRow(input, row);
            Grid.SetColumn(input, 1);
            grid.Children.Add(text);
            grid.Children.Add(input);
            row++;
            return new UIElement[] { text, input };
        }

        private UIElement BuildSaveLine()
        {
            var line = new DockPanel { LastChildFill = true };
            var label = Dim(new TextBlock { Text = "Saving to", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) });
            _changeFolderButton = new Button { Content = "Change…", Style = (Style)FindResource("LinkButton"), VerticalAlignment = VerticalAlignment.Center };
            _saveFolderText = new TextBlock { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            _saveFolderText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Text");
            DockPanel.SetDock(label, Dock.Left);
            DockPanel.SetDock(_changeFolderButton, Dock.Right);
            line.Children.Add(label);
            line.Children.Add(_changeFolderButton);
            line.Children.Add(_saveFolderText);
            return line;
        }

        private UIElement BuildComposer()
        {
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            _composer = new TextBox
            {
                AcceptsReturn = true,
                TextWrapping = TextWrapping.Wrap,
                MinHeight = 40,
                MaxHeight = 120,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                VerticalContentAlignment = VerticalAlignment.Center,
                FontSize = 13,
                ToolTip = "Enter sends · Shift+Enter adds a line"
            };
            Grid.SetColumn(_composer, 0);
            grid.Children.Add(_composer);

            var buttons = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8, 0, 0, 0) };
            _sendButton = new Button { Content = "Send", MinWidth = 72, Height = 36, Margin = new Thickness(0, 0, 6, 0), ToolTip = "Continue the conversation (Enter)" };
            _planButton = new Button { Content = "Design it", MinWidth = 92, Height = 36, Style = (Style)FindResource("PrimaryButton"), ToolTip = "Turn the conversation into a plan you review before anything is built in Inventor" };
            _stopButton = new Button { Content = "Stop", MinWidth = 150, Height = 36, Visibility = Visibility.Collapsed };
            buttons.Children.Add(_sendButton);
            buttons.Children.Add(_planButton);
            buttons.Children.Add(_stopButton);
            Grid.SetColumn(buttons, 1);
            grid.Children.Add(buttons);
            return grid;
        }

        private UIElement BuildStatusStrip()
        {
            var strip = new DockPanel { LastChildFill = true, Margin = new Thickness(2, 8, 0, 0) };
            _detailsToggle = new ToggleButton { Content = "Details ▸", Style = (Style)FindResource("ChipToggle"), Padding = new Thickness(0), FontSize = 11 };
            DockPanel.SetDock(_detailsToggle, Dock.Right);
            _statusText = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            strip.Children.Add(_detailsToggle);
            strip.Children.Add(_statusText);
            return strip;
        }

        private UIElement BuildDetailsPanel()
        {
            _detailsBox = new TextBox
            {
                IsReadOnly = true,
                Height = 180,
                FontFamily = new FontFamily("Consolas"),
                FontSize = 11,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                IsUndoEnabled = false
            };
            var copy = new Button { Content = "Copy", Style = (Style)FindResource("LinkButton") };
            copy.Click += (sender, args) =>
            {
                try
                {
                    Clipboard.SetText(string.Join(Environment.NewLine, _log.Snapshot()));
                }
                catch (System.Runtime.InteropServices.COMException ex)
                {
                    // The clipboard is often briefly locked by another process (or by RDP clipboard sharing).
                    _log.Write("Could not copy the log: " + ex.Message);
                }
            };
            var open = new Button { Content = "Open log file", Style = (Style)FindResource("LinkButton") };
            open.Click += (sender, args) => OpenInExplorer(_activityLogPath, select: true);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            actions.Children.Add(copy);
            actions.Children.Add(open);

            var panel = new StackPanel { Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            panel.Children.Add(_detailsBox);
            panel.Children.Add(actions);
            _detailsPanel = panel;
            return panel;
        }

        private static void AddAt(Grid grid, UIElement element, int row)
        {
            Grid.SetRow(element, row);
            grid.Children.Add(element);
        }

        private static TextBlock Dim(TextBlock text)
        {
            text.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Subtle");
            return text;
        }
    }
}
