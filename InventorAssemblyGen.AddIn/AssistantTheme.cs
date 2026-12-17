using System;
using System.IO;
using System.Windows;
using System.Windows.Markup;
using System.Windows.Media;
using Microsoft.Win32;

namespace InventorAssemblyGen.AddIn
{
    /// <summary>
    /// Colours and control styles for the assistant window. Brushes are published under fixed keys and the
    /// styles use DynamicResource, so switching light/dark only replaces the brushes.
    /// </summary>
    internal sealed class AssistantTheme
    {
        private static readonly Color FallbackAccent = Color.FromRgb(0x00, 0x67, 0xC0);

        public bool IsDark { get; }
        public Color Accent { get; }

        private AssistantTheme(bool isDark, Color accent)
        {
            IsDark = isDark;
            Accent = accent;
        }

        public static AssistantTheme FromWindows() => new AssistantTheme(ReadDarkMode(), ReadAccent());

        public bool Matches(AssistantTheme other) => other != null && other.IsDark == IsDark && other.Accent == Accent;

        public void Apply(ResourceDictionary resources)
        {
            Set(resources, "Brush.Window", IsDark ? Rgb(0x20, 0x20, 0x20) : Rgb(0xF3, 0xF3, 0xF3));
            Set(resources, "Brush.Surface", IsDark ? Rgb(0x2B, 0x2B, 0x2B) : Rgb(0xFF, 0xFF, 0xFF));
            Set(resources, "Brush.SurfaceHover", IsDark ? Rgb(0x38, 0x38, 0x38) : Rgb(0xEA, 0xEA, 0xEA));
            Set(resources, "Brush.Input", IsDark ? Rgb(0x2D, 0x2D, 0x2D) : Rgb(0xFF, 0xFF, 0xFF));
            Set(resources, "Brush.Text", IsDark ? Rgb(0xF0, 0xF0, 0xF0) : Rgb(0x1B, 0x1B, 0x1B));
            Set(resources, "Brush.Subtle", IsDark ? Rgb(0xA8, 0xA8, 0xA8) : Rgb(0x5F, 0x5F, 0x5F));
            Set(resources, "Brush.Border", IsDark ? Rgb(0x40, 0x40, 0x40) : Rgb(0xD6, 0xD6, 0xD6));
            Set(resources, "Brush.Accent", Accent);
            Set(resources, "Brush.OnAccent", Colors.White);
            Set(resources, "Brush.UserBubble", Color.FromArgb(IsDark ? (byte)0x55 : (byte)0x2A, Accent.R, Accent.G, Accent.B));
            Set(resources, "Brush.AssistantBubble", IsDark ? Rgb(0x2B, 0x2B, 0x2B) : Rgb(0xFF, 0xFF, 0xFF));
            Set(resources, "Brush.Error", IsDark ? Rgb(0xFF, 0x99, 0xA4) : Rgb(0xC4, 0x2B, 0x1C));
            Set(resources, "Brush.Warning", IsDark ? Rgb(0xFC, 0xE1, 0x00) : Rgb(0x9D, 0x5D, 0x00));
            Set(resources, "Brush.Success", IsDark ? Rgb(0x6C, 0xCB, 0x5F) : Rgb(0x0F, 0x7B, 0x0F));
        }

        /// <summary>
        /// Parses the styles and registers the transcript templates by type in code, so they do not depend on
        /// XAML resolving this assembly by name inside Inventor's add-in load context.
        /// </summary>
        public static ResourceDictionary CreateStyles()
        {
            var styles = (ResourceDictionary)XamlReader.Parse(StylesXaml);
            styles[new DataTemplateKey(typeof(ChatBubbleItem))] = styles["ChatBubbleTemplate"];
            styles[new DataTemplateKey(typeof(PlanCardItem))] = styles["PlanCardTemplate"];
            styles[new DataTemplateKey(typeof(NoticeItem))] = styles["NoticeTemplate"];
            return styles;
        }

        private static void Set(ResourceDictionary resources, string key, Color color)
        {
            var brush = new SolidColorBrush(color);
            brush.Freeze();
            resources[key] = brush;
        }

        private static Color Rgb(byte r, byte g, byte b) => Color.FromRgb(r, g, b);

        private static bool ReadDarkMode()
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", false);
                return key?.GetValue("AppsUseLightTheme", 1) is int useLight && useLight == 0;
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return false;
            }
        }

        private static Color ReadAccent()
        {
            try
            {
                using RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM", false);
                if (key?.GetValue("AccentColor") is int abgr)
                {
                    // Stored as 0xAABBGGRR.
                    return Color.FromRgb((byte)(abgr & 0xFF), (byte)((abgr >> 8) & 0xFF), (byte)((abgr >> 16) & 0xFF));
                }
            }
            catch (Exception ex) when (ex is System.Security.SecurityException || ex is IOException || ex is UnauthorizedAccessException)
            {
            }
            return FallbackAccent;
        }

        private const string StylesXaml = @"
<ResourceDictionary xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                    xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'>
  <BooleanToVisibilityConverter x:Key='BoolToVisibility'/>

  <Style TargetType='Button'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='Background' Value='{DynamicResource Brush.Surface}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Brush.Border}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='14,6'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='ToolTipService.ShowOnDisabled' Value='True'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Root' CornerRadius='6' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Root' Property='Background' Value='{DynamicResource Brush.SurfaceHover}'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='Root' Property='Opacity' Value='0.45'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='PrimaryButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.OnAccent}'/>
    <Setter Property='Background' Value='{DynamicResource Brush.Accent}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/>
    <Setter Property='FontWeight' Value='SemiBold'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='Button'>
          <Border x:Name='Root' CornerRadius='6' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='{TemplateBinding BorderThickness}'
                  Padding='{TemplateBinding Padding}' SnapsToDevicePixels='True'>
            <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Root' Property='Opacity' Value='0.88'/>
            </Trigger>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter TargetName='Root' Property='Opacity' Value='0.4'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='LinkButton' TargetType='Button' BasedOn='{StaticResource {x:Type Button}}'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Accent}'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Padding' Value='6,2'/>
  </Style>

  <Style x:Key='ChipToggle' TargetType='ToggleButton'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='Background' Value='{DynamicResource Brush.Surface}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Brush.Border}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ToggleButton'>
          <Border x:Name='Root' CornerRadius='14' Padding='12,5' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>
            <ContentPresenter VerticalAlignment='Center'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsMouseOver' Value='True'>
              <Setter TargetName='Root' Property='Background' Value='{DynamicResource Brush.SurfaceHover}'/>
            </Trigger>
            <Trigger Property='IsChecked' Value='True'>
              <Setter TargetName='Root' Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='Background' Value='{DynamicResource Brush.Input}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Brush.Border}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource Brush.Accent}'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <Border x:Name='Root' CornerRadius='6' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1' SnapsToDevicePixels='True'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' Focusable='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Root' Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style x:Key='SelectableText' TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='SelectionBrush' Value='{DynamicResource Brush.Accent}'/>
    <Setter Property='IsReadOnly' Value='True'/>
    <Setter Property='TextWrapping' Value='Wrap'/>
    <Setter Property='IsUndoEnabled' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='TextBox'>
          <ScrollViewer x:Name='PART_ContentHost' Focusable='False' VerticalScrollBarVisibility='Disabled' HorizontalScrollBarVisibility='Disabled'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='PasswordBox'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='Background' Value='{DynamicResource Brush.Input}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Brush.Border}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='Padding' Value='8,6'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='PasswordBox'>
          <Border x:Name='Root' CornerRadius='6' Background='{TemplateBinding Background}'
                  BorderBrush='{TemplateBinding BorderBrush}' BorderThickness='1'>
            <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}' Focusable='False'/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsKeyboardFocused' Value='True'>
              <Setter TargetName='Root' Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBoxItem'>
          <Border x:Name='Root' CornerRadius='4' Padding='8,5' Background='Transparent'>
            <ContentPresenter/>
          </Border>
          <ControlTemplate.Triggers>
            <Trigger Property='IsHighlighted' Value='True'>
              <Setter TargetName='Root' Property='Background' Value='{DynamicResource Brush.SurfaceHover}'/>
            </Trigger>
            <Trigger Property='IsSelected' Value='True'>
              <Setter Property='FontWeight' Value='SemiBold'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='MaxDropDownHeight' Value='320'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ComboBox'>
          <Grid>
            <ToggleButton Focusable='False' ClickMode='Press'
                          IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <ToggleButton.Template>
                <ControlTemplate TargetType='ToggleButton'>
                  <Border x:Name='Box' CornerRadius='6' Background='{DynamicResource Brush.Input}'
                          BorderBrush='{DynamicResource Brush.Border}' BorderThickness='1'>
                    <Path HorizontalAlignment='Right' VerticalAlignment='Center' Margin='0,0,10,0'
                          Data='M0,0 L4,4 L8,0' Stroke='{DynamicResource Brush.Subtle}' StrokeThickness='1.5'/>
                  </Border>
                  <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                      <Setter TargetName='Box' Property='BorderBrush' Value='{DynamicResource Brush.Accent}'/>
                    </Trigger>
                  </ControlTemplate.Triggers>
                </ControlTemplate>
              </ToggleButton.Template>
            </ToggleButton>
            <ContentPresenter IsHitTestVisible='False' Margin='10,6,28,6' VerticalAlignment='Center'
                              Content='{TemplateBinding SelectionBoxItem}'
                              ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
            <Popup x:Name='PART_Popup' Placement='Bottom' AllowsTransparency='True' Focusable='False' PopupAnimation='Fade'
                   IsOpen='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
              <Border Background='{DynamicResource Brush.Surface}' BorderBrush='{DynamicResource Brush.Border}'
                      BorderThickness='1' CornerRadius='6' Padding='4' Margin='0,2,0,0'
                      MinWidth='{Binding ActualWidth, RelativeSource={RelativeSource TemplatedParent}}'
                      MaxHeight='{TemplateBinding MaxDropDownHeight}'>
                <ScrollViewer><ItemsPresenter/></ScrollViewer>
              </Border>
            </Popup>
          </Grid>
          <ControlTemplate.Triggers>
            <Trigger Property='IsEnabled' Value='False'>
              <Setter Property='Opacity' Value='0.45'/>
            </Trigger>
          </ControlTemplate.Triggers>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <Style TargetType='ContextMenu'>
    <Setter Property='Background' Value='{DynamicResource Brush.Surface}'/>
    <Setter Property='Foreground' Value='{DynamicResource Brush.Text}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource Brush.Border}'/>
  </Style>

  <Style x:Key='TranscriptItem' TargetType='ListBoxItem'>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Template'>
      <Setter.Value>
        <ControlTemplate TargetType='ListBoxItem'>
          <ContentPresenter Margin='0,4'/>
        </ControlTemplate>
      </Setter.Value>
    </Setter>
  </Style>

  <DataTemplate x:Key='ChatBubbleTemplate'>
    <Border x:Name='Bubble' CornerRadius='10' Padding='12,8' MaxWidth='640' HorizontalAlignment='Left'
            Background='{DynamicResource Brush.AssistantBubble}' BorderBrush='{DynamicResource Brush.Border}' BorderThickness='1'>
      <StackPanel>
        <TextBlock Text='{Binding Speaker}' FontSize='11' FontWeight='SemiBold' Foreground='{DynamicResource Brush.Subtle}' Margin='0,0,0,3'/>
        <TextBlock Text='{Binding Thinking}' FontStyle='Italic' Foreground='{DynamicResource Brush.Subtle}'
                   Visibility='{Binding HasThinking, Converter={StaticResource BoolToVisibility}}'/>
        <TextBox Style='{StaticResource SelectableText}' Text='{Binding Text, Mode=OneWay}'
                 Visibility='{Binding HasText, Converter={StaticResource BoolToVisibility}}'/>
        <Button Style='{StaticResource LinkButton}' Content='Design this →' HorizontalAlignment='Left' Margin='-6,4,0,0'
                Command='{Binding DesignCommand}' ToolTip='Turn the conversation so far into a plan you review before anything is built'
                Visibility='{Binding ShowDesignAction, Converter={StaticResource BoolToVisibility}}'/>
      </StackPanel>
    </Border>
    <DataTemplate.Triggers>
      <DataTrigger Binding='{Binding IsUser}' Value='True'>
        <Setter TargetName='Bubble' Property='HorizontalAlignment' Value='Right'/>
        <Setter TargetName='Bubble' Property='Background' Value='{DynamicResource Brush.UserBubble}'/>
        <Setter TargetName='Bubble' Property='BorderThickness' Value='0'/>
      </DataTrigger>
    </DataTemplate.Triggers>
  </DataTemplate>

  <DataTemplate x:Key='PlanCardTemplate'>
    <Border x:Name='Card' CornerRadius='10' Padding='14,10' MaxWidth='640' HorizontalAlignment='Left'
            Background='{DynamicResource Brush.Surface}' BorderBrush='{DynamicResource Brush.Accent}' BorderThickness='1'>
      <StackPanel>
        <TextBlock Text='{Binding Title}' FontWeight='SemiBold' FontSize='14' Foreground='{DynamicResource Brush.Text}' TextWrapping='Wrap'/>
        <ItemsControl ItemsSource='{Binding Lines}' Margin='0,6,0,0'>
          <ItemsControl.ItemTemplate>
            <DataTemplate>
              <TextBlock Text='{Binding}' TextWrapping='Wrap' Foreground='{DynamicResource Brush.Text}' Margin='0,1'/>
            </DataTemplate>
          </ItemsControl.ItemTemplate>
        </ItemsControl>
        <TextBlock Text='{Binding TargetText}' TextWrapping='Wrap' Foreground='{DynamicResource Brush.Subtle}' Margin='0,8,0,0'/>
        <StackPanel x:Name='Actions' Orientation='Horizontal' Margin='0,10,0,0'>
          <Button Style='{StaticResource PrimaryButton}' Content='Build in Inventor' Command='{Binding BuildCommand}' Margin='0,0,8,0'/>
          <Button Content='Revise' Command='{Binding ReviseCommand}'/>
        </StackPanel>
      </StackPanel>
    </Border>
    <DataTemplate.Triggers>
      <DataTrigger Binding='{Binding IsCurrent}' Value='False'>
        <Setter TargetName='Actions' Property='Visibility' Value='Collapsed'/>
        <Setter TargetName='Card' Property='Opacity' Value='0.6'/>
        <Setter TargetName='Card' Property='BorderBrush' Value='{DynamicResource Brush.Border}'/>
      </DataTrigger>
    </DataTemplate.Triggers>
  </DataTemplate>

  <DataTemplate x:Key='NoticeTemplate'>
    <Border x:Name='Notice' CornerRadius='8' Padding='12,8' MaxWidth='640' HorizontalAlignment='Left'
            Background='{DynamicResource Brush.Surface}' BorderBrush='{DynamicResource Brush.Success}' BorderThickness='3,0,0,0'>
      <StackPanel>
        <TextBlock Text='{Binding Sentence}' TextWrapping='Wrap' FontWeight='SemiBold' Foreground='{DynamicResource Brush.Text}'/>
        <TextBlock Text='{Binding Hint}' TextWrapping='Wrap' Foreground='{DynamicResource Brush.Subtle}' Margin='0,2,0,0'
                   Visibility='{Binding HasHint, Converter={StaticResource BoolToVisibility}}'/>
        <ItemsControl ItemsSource='{Binding Actions}' Margin='0,6,0,0'>
          <ItemsControl.ItemsPanel>
            <ItemsPanelTemplate><StackPanel Orientation='Horizontal'/></ItemsPanelTemplate>
          </ItemsControl.ItemsPanel>
          <ItemsControl.ItemTemplate>
            <DataTemplate>
              <Button Style='{StaticResource LinkButton}' Content='{Binding Label}' Command='{Binding Command}'/>
            </DataTemplate>
          </ItemsControl.ItemTemplate>
        </ItemsControl>
      </StackPanel>
    </Border>
    <DataTemplate.Triggers>
      <DataTrigger Binding='{Binding IsError}' Value='True'>
        <Setter TargetName='Notice' Property='BorderBrush' Value='{DynamicResource Brush.Error}'/>
      </DataTrigger>
      <DataTrigger Binding='{Binding IsInfo}' Value='True'>
        <Setter TargetName='Notice' Property='BorderBrush' Value='{DynamicResource Brush.Warning}'/>
      </DataTrigger>
    </DataTemplate.Triggers>
  </DataTemplate>
</ResourceDictionary>";
    }
}
