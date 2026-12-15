using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Markup;
using System.Windows.Media;
using Windows.Devices.Radios;

namespace CustomTaskbar
{
    /// <summary>
    /// Общие Fluent-стили под активную тему и безопасное мультимониторное позиционирование всплывающих окон.
    /// </summary>
    internal static class PopupUi
    {
        private static Style _sliderStyle;
        private static Style _comboStyle;
        private static Style _comboItemStyle;
        private static Style _textBoxStyle;
        private static Style _tileBtnStyle;
        private static Style _flatBtnStyle;
        private static Style _thinScrollBarStyle;

        public static Style ThinScrollBarStyle => _thinScrollBarStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='ScrollBar'>
    <Setter Property='Background' Value='Transparent'/>
    <Style.Triggers>
        <Trigger Property='Orientation' Value='Vertical'>
            <Setter Property='Width' Value='6'/>
            <Setter Property='MinWidth' Value='6'/>
            <Setter Property='Template'>
                <Setter.Value>
                    <ControlTemplate TargetType='ScrollBar'>
                        <Grid Background='Transparent'>
                            <Track x:Name='PART_Track' IsDirectionReversed='True'>
                                <Track.Thumb>
                                    <Thumb Focusable='False'>
                                        <Thumb.Template>
                                            <ControlTemplate TargetType='Thumb'>
                                                <Border CornerRadius='3' Background='{DynamicResource PopTrackBg}' Margin='1'/>
                                            </ControlTemplate>
                                        </Thumb.Template>
                                    </Thumb>
                                </Track.Thumb>
                            </Track>
                        </Grid>
                    </ControlTemplate>
                </Setter.Value>
            </Setter>
        </Trigger>
    </Style.Triggers>
</Style>");

        public static Style SliderStyle => _sliderStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='Slider'>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='IsMoveToPointEnabled' Value='True'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='MinHeight' Value='22'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='Slider'>
                <Grid Background='Transparent' VerticalAlignment='Center' Height='22'>
                    <Track x:Name='PART_Track' VerticalAlignment='Center'>
                        <Track.DecreaseRepeatButton>
                            <RepeatButton Command='Slider.DecreaseLarge' Focusable='False'>
                                <RepeatButton.Template>
                                    <ControlTemplate TargetType='RepeatButton'>
                                        <Grid Height='20' Background='Transparent'>
                                            <Border Height='4' CornerRadius='2' VerticalAlignment='Center'
                                                    Background='{DynamicResource PopAccent}'/>
                                        </Grid>
                                    </ControlTemplate>
                                </RepeatButton.Template>
                            </RepeatButton>
                        </Track.DecreaseRepeatButton>
                        <Track.IncreaseRepeatButton>
                            <RepeatButton Command='Slider.IncreaseLarge' Focusable='False'>
                                <RepeatButton.Template>
                                    <ControlTemplate TargetType='RepeatButton'>
                                        <Grid Height='20' Background='Transparent'>
                                            <Border Height='4' CornerRadius='2' VerticalAlignment='Center'
                                                    Background='{DynamicResource PopTrackBg}'/>
                                        </Grid>
                                    </ControlTemplate>
                                </RepeatButton.Template>
                            </RepeatButton>
                        </Track.IncreaseRepeatButton>
                        <Track.Thumb>
                            <Thumb Focusable='False'>
                                <Thumb.Template>
                                    <ControlTemplate TargetType='Thumb'>
                                        <Grid Width='18' Height='18' Background='Transparent'>
                                            <Ellipse x:Name='Outer' Width='18' Height='18'
                                                     Fill='{DynamicResource PopThumbBg}'
                                                     Stroke='{DynamicResource PopLine}' StrokeThickness='1'/>
                                            <Ellipse x:Name='Dot' Width='10' Height='10'
                                                     Fill='{DynamicResource PopAccent}'/>
                                        </Grid>
                                        <ControlTemplate.Triggers>
                                            <Trigger Property='IsMouseOver' Value='True'>
                                                <Setter TargetName='Dot' Property='Width' Value='12'/>
                                                <Setter TargetName='Dot' Property='Height' Value='12'/>
                                                <Setter TargetName='Outer' Property='Stroke' Value='{DynamicResource PopAccent}'/>
                                            </Trigger>
                                            <Trigger Property='IsDragging' Value='True'>
                                                <Setter TargetName='Dot' Property='Width' Value='8'/>
                                                <Setter TargetName='Dot' Property='Height' Value='8'/>
                                                <Setter TargetName='Outer' Property='Stroke' Value='{DynamicResource PopAccent}'/>
                                            </Trigger>
                                        </ControlTemplate.Triggers>
                                    </ControlTemplate>
                                </Thumb.Template>
                            </Thumb>
                        </Track.Thumb>
                    </Track>
                </Grid>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");

        public static Style ComboItemStyle => _comboItemStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='ComboBoxItem'>
    <Setter Property='Foreground' Value='{DynamicResource PopFg}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Padding' Value='12,8'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='ComboBoxItem'>
                <Grid Margin='4,2'>
                    <Border x:Name='Bd' CornerRadius='{DynamicResource PopSmallRadius}'
                            Padding='{TemplateBinding Padding}' Background='Transparent'>
                        <ContentPresenter VerticalAlignment='Center'/>
                    </Border>
                    <Border x:Name='Mark' Width='3' Height='16' CornerRadius='1.5'
                            HorizontalAlignment='Left' Margin='1,0,0,0'
                            Background='{DynamicResource PopAccent}' Visibility='Hidden'/>
                </Grid>
                <ControlTemplate.Triggers>
                    <Trigger Property='IsHighlighted' Value='True'>
                        <Setter TargetName='Bd' Property='Background' Value='{DynamicResource PopHover}'/>
                    </Trigger>
                    <Trigger Property='IsSelected' Value='True'>
                        <Setter TargetName='Bd' Property='Background' Value='{DynamicResource PopCard}'/>
                        <Setter TargetName='Mark' Property='Visibility' Value='Visible'/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");

        public static Style ComboStyle => _comboStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='ComboBox'>
    <Setter Property='Foreground' Value='{DynamicResource PopFg}'/>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='SnapsToDevicePixels' Value='True'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='ComboBox'>
                <Grid>
                    <ToggleButton x:Name='ToggleButton' Focusable='False' ClickMode='Press'
                                  IsChecked='{Binding IsDropDownOpen, Mode=TwoWay, RelativeSource={RelativeSource TemplatedParent}}'>
                        <ToggleButton.Template>
                            <ControlTemplate TargetType='ToggleButton'>
                                <Border x:Name='Bd' CornerRadius='{DynamicResource PopSmallRadius}'
                                        Padding='11,6,10,6' MinHeight='34'
                                        Background='{DynamicResource PopCard}'
                                        BorderBrush='{DynamicResource PopLine}' BorderThickness='1'>
                                    <Grid>
                                        <Grid.ColumnDefinitions>
                                            <ColumnDefinition Width='*'/>
                                            <ColumnDefinition Width='Auto'/>
                                        </Grid.ColumnDefinitions>
                                        <TextBlock Grid.Column='1' Text='&#xE70D;'
                                                   FontFamily='Segoe Fluent Icons, Segoe MDL2 Assets'
                                                   FontSize='10' Margin='10,0,0,0' VerticalAlignment='Center'
                                                   Foreground='{DynamicResource PopFg2}'/>
                                    </Grid>
                                </Border>
                                <ControlTemplate.Triggers>
                                    <Trigger Property='IsMouseOver' Value='True'>
                                        <Setter TargetName='Bd' Property='Background' Value='{DynamicResource PopHover}'/>
                                    </Trigger>
                                </ControlTemplate.Triggers>
                            </ControlTemplate>
                        </ToggleButton.Template>
                    </ToggleButton>
                    <ContentPresenter Margin='11,6,28,6' IsHitTestVisible='False' VerticalAlignment='Center'
                                      Content='{TemplateBinding SelectionBoxItem}'
                                      ContentTemplate='{TemplateBinding SelectionBoxItemTemplate}'/>
                    <Popup x:Name='Popup' Placement='Bottom' IsOpen='{TemplateBinding IsDropDownOpen}'
                           AllowsTransparency='True' Focusable='False' PopupAnimation='Fade' VerticalOffset='4'>
                        <Border MinWidth='{TemplateBinding ActualWidth}' MaxHeight='{TemplateBinding MaxDropDownHeight}'
                                Margin='6,2,6,8' CornerRadius='{DynamicResource PopInnerRadius}' Padding='0,4'
                                Background='{DynamicResource PopSolidBg}'
                                BorderBrush='{DynamicResource PopBorder}' BorderThickness='1'>
                            <Border.Effect>
                                <DropShadowEffect BlurRadius='14' ShadowDepth='3' Direction='270' Opacity='0.4'/>
                            </Border.Effect>
                            <ScrollViewer VerticalScrollBarVisibility='Auto'>
                                <StackPanel IsItemsHost='True'/>
                            </ScrollViewer>
                        </Border>
                    </Popup>
                </Grid>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");

        public static Style TextBoxStyle => _textBoxStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='TextBox'>
    <Setter Property='Foreground' Value='{DynamicResource PopFg}'/>
    <Setter Property='CaretBrush' Value='{DynamicResource PopFg}'/>
    <Setter Property='Background' Value='{DynamicResource PopCard}'/>
    <Setter Property='BorderBrush' Value='{DynamicResource PopLine}'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='Padding' Value='10,3'/>
    <Setter Property='VerticalContentAlignment' Value='Center'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='TextBox'>
                <Border x:Name='Bd' CornerRadius='{DynamicResource PopSmallRadius}'
                        Background='{TemplateBinding Background}'
                        BorderBrush='{TemplateBinding BorderBrush}'
                        BorderThickness='{TemplateBinding BorderThickness}'>
                    <ScrollViewer x:Name='PART_ContentHost' Margin='{TemplateBinding Padding}'
                                  VerticalAlignment='{TemplateBinding VerticalContentAlignment}'/>
                </Border>
                <ControlTemplate.Triggers>
                    <Trigger Property='IsKeyboardFocused' Value='True'>
                        <Setter TargetName='Bd' Property='BorderBrush' Value='{DynamicResource PopAccent}'/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");

        public static Style TileBtnStyle => _tileBtnStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='Button'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='BorderThickness' Value='1'/>
    <Setter Property='HorizontalContentAlignment' Value='Stretch'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='Button'>
                <Border x:Name='Bd' CornerRadius='{DynamicResource PopInnerRadius}'
                        Background='{TemplateBinding Background}'
                        BorderBrush='{TemplateBinding BorderBrush}'
                        BorderThickness='{TemplateBinding BorderThickness}'
                        Padding='{TemplateBinding Padding}' RenderTransformOrigin='0.5,0.5'>
                    <Border.RenderTransform><ScaleTransform x:Name='Sc' ScaleX='1' ScaleY='1'/></Border.RenderTransform>
                    <ContentPresenter VerticalAlignment='Center'/>
                    <VisualStateManager.VisualStateGroups>
                        <VisualStateGroup Name='CommonStates'>
                            <VisualState Name='Normal'/>
                            <VisualState Name='MouseOver'>
                                <Storyboard>
                                    <DoubleAnimation Storyboard.TargetName='Bd' Storyboard.TargetProperty='Opacity' To='0.88' Duration='0:0:0.08'/>
                                </Storyboard>
                            </VisualState>
                            <VisualState Name='Pressed'>
                                <Storyboard>
                                    <DoubleAnimation Storyboard.TargetName='Sc' Storyboard.TargetProperty='ScaleX' To='0.97' Duration='0:0:0.06'/>
                                    <DoubleAnimation Storyboard.TargetName='Sc' Storyboard.TargetProperty='ScaleY' To='0.97' Duration='0:0:0.06'/>
                                </Storyboard>
                            </VisualState>
                        </VisualStateGroup>
                    </VisualStateManager.VisualStateGroups>
                </Border>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");

        public static Style FlatBtnStyle => _flatBtnStyle ??= (Style)XamlReader.Parse(@"
<Style xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
       xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
       TargetType='Button'>
    <Setter Property='Cursor' Value='Hand'/>
    <Setter Property='Focusable' Value='False'/>
    <Setter Property='Background' Value='Transparent'/>
    <Setter Property='BorderThickness' Value='0'/>
    <Setter Property='Foreground' Value='{DynamicResource PopFg}'/>
    <Setter Property='Template'>
        <Setter.Value>
            <ControlTemplate TargetType='Button'>
                <Border x:Name='Bd' CornerRadius='{DynamicResource PopSmallRadius}'
                        Background='{TemplateBinding Background}' Padding='{TemplateBinding Padding}'>
                    <ContentPresenter HorizontalAlignment='Center' VerticalAlignment='Center'/>
                </Border>
                <ControlTemplate.Triggers>
                    <Trigger Property='IsMouseOver' Value='True'>
                        <Setter TargetName='Bd' Property='Background' Value='{DynamicResource PopHover}'/>
                    </Trigger>
                </ControlTemplate.Triggers>
            </ControlTemplate>
        </Setter.Value>
    </Setter>
</Style>");

        public static (Brush fg, Brush fg2, Brush card, Brush hover, Brush line, Brush border, Brush accent, Brush onAccent)
            ApplyThemeResources(Window win, IntPtr hwnd, Border rootCard, Theme t)
        {
            bool dark = !t.LightTheme;
            Color solidBase = Surface.ApplyPopupSurface(win, hwnd, rootCard, t, ensureReadable: true);
            var (fgC, fg2C, hoverC, _) = Surface.Colors(t);
            string accHex = t.UseSystemAccent ? Theme.SystemIndicator(t.LightTheme) : t.Accent;
            Color acC = Surface.ParseColor(accHex, Colors.DodgerBlue);
            Color onAcC = Surface.ContrastOn(acC);
            Color lineC = Color.FromArgb(dark ? (byte)0x20 : (byte)0x18, fgC.R, fgC.G, fgC.B);
            Color cardC = dark ? Color.FromArgb(0x16, 0xFF, 0xFF, 0xFF) : Color.FromArgb(0x72, 0xFF, 0xFF, 0xFF);
            Color borderC = Surface.ThemeBorder(t, minAlpha: 0x36);
            Color trackC = Color.FromArgb(0x3C, fgC.R, fgC.G, fgC.B);
            Color thumbC = dark ? Color.FromRgb(0x36, 0x36, 0x3A) : Colors.White;
            Color solidOpaque = Color.FromRgb(solidBase.R, solidBase.G, solidBase.B);

            var fg = new SolidColorBrush(fgC);
            var fg2 = new SolidColorBrush(fg2C);
            var card = new SolidColorBrush(cardC);
            var hover = new SolidColorBrush(hoverC);
            var line = new SolidColorBrush(lineC);
            var border = new SolidColorBrush(borderC);
            var accent = new SolidColorBrush(acC);
            var onAccent = new SolidColorBrush(onAcC);

            bool classic = t.ButtonStyle == "Classic";
            bool island = t.ButtonStyle == "Island";
            double innerR = classic ? 0 : island ? 12 : 8;
            double smallR = classic ? 0 : island ? 8 : 6;

            win.Resources["PopFg"] = fg;
            win.Resources["PopFg2"] = fg2;
            win.Resources["PopCard"] = card;
            win.Resources["PopHover"] = hover;
            win.Resources["PopLine"] = line;
            win.Resources["PopBorder"] = border;
            win.Resources["PopAccent"] = accent;
            win.Resources["PopOnAccent"] = onAccent;
            win.Resources["PopTrackBg"] = new SolidColorBrush(trackC);
            win.Resources["PopThumbBg"] = new SolidColorBrush(thumbC);
            win.Resources["PopSolidBg"] = new SolidColorBrush(solidOpaque);
            win.Resources["PopInnerRadius"] = new CornerRadius(innerR);
            win.Resources["PopSmallRadius"] = new CornerRadius(smallR);
            win.Resources[typeof(ScrollBar)] = ThinScrollBarStyle;
            win.Foreground = fg;

            return (fg, fg2, card, hover, line, border, accent, onAccent);
        }

        /// <summary>
        /// Позиционирует всплывающее окно строго в пределах монитора, которому принадлежит панель,
        /// с перерасчётом реальных размеров после Show() (защита от ActualWidth == 0 при первом открытии).
        /// </summary>
        public static void PlacePopup(Window win, IntPtr hwnd, Theme t, Native.RECT barRect, Rect? anchorBtnScreen)
        {
            int barCenterX = barRect.Left + (barRect.Right - barRect.Left) / 2;
            int barCenterY = barRect.Top + (barRect.Bottom - barRect.Top) / 2;
            var scr = System.Windows.Forms.Screen.FromPoint(new System.Drawing.Point(barCenterX, barCenterY)).Bounds;
            double scale = Native.DpiScaleAt(scr.Left + scr.Width / 2, scr.Top + scr.Height / 2);
            if (scale <= 0) scale = 1;

            if (!win.IsVisible)
            {
                win.Left = scr.Left / scale;
                win.Top = scr.Top / scale;
                win.Opacity = 0;
                win.Show();
            }

            if (hwnd == IntPtr.Zero) hwnd = new WindowInteropHelper(win).Handle;
            Native.ApplyCaptureExclusion(hwnd, t.ExcludeFromCapture);
            if (Math.Abs(Native.GetDpiForWindow(hwnd) / 96.0 - scale) > 0.01)
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, scr.Left, scr.Top, 0, 0, 0x1 /*NOSIZE*/ | Native.SWP_NOACTIVATE);

            double actualScale = Native.GetDpiForWindow(hwnd) / 96.0;
            if (actualScale > 0) scale = actualScale;
            int pad = (int)Math.Round(8 * scale);
            int gap = (int)Math.Round(10 * scale);
            win.SizeToContent = SizeToContent.Height;
            win.MaxHeight = Math.Max(220, (scr.Height - pad * 2) / scale);
            win.UpdateLayout();

            double dw = Math.Max(win.ActualWidth, win.Width);
            double dh = Math.Max(win.ActualHeight, win.DesiredSize.Height);
            int wPx = Math.Clamp((int)Math.Ceiling(dw * scale), 120, Math.Max(120, scr.Width - pad * 2));
            int hPx = Math.Clamp((int)Math.Ceiling(dh * scale), 80, Math.Max(120, scr.Height - pad * 2));

            int minX = scr.Left + pad;
            int maxX = Math.Max(minX, scr.Right - wPx - pad);
            int minY = scr.Top + pad;
            int maxY = Math.Max(minY, scr.Bottom - hPx - pad);

            int barW = barRect.Right - barRect.Left;
            int barH = barRect.Bottom - barRect.Top;
            bool vertical = barH > barW;
            string edge = vertical
                ? ((barRect.Left + barW / 2 - scr.Left) <= (scr.Right - (barRect.Left + barW / 2)) ? "Left" : "Right")
                : ((barRect.Top + barH / 2 - scr.Top) <= (scr.Bottom - (barRect.Top + barH / 2)) ? "Top" : "Bottom");

            int x, y;
            if (vertical)
            {
                x = edge == "Left" ? barRect.Right + gap : barRect.Left - wPx - gap;
                if (edge == "Left" && x > maxX && barRect.Left - wPx - gap >= minX) x = barRect.Left - wPx - gap;
                else if (edge == "Right" && x < minX && barRect.Right + gap <= maxX) x = barRect.Right + gap;
                x = Math.Clamp(x, minX, maxX);

                int desiredY;
                if (anchorBtnScreen is Rect btn && btn.Height > 0)
                {
                    double btnMidY = (btn.Top + btn.Bottom) / 2.0;
                    bool bottomHalf = btnMidY > scr.Top + scr.Height * 0.6;
                    desiredY = bottomHalf
                        ? (int)Math.Round(btn.Bottom) - hPx
                        : (int)Math.Round(btnMidY - hPx / 2.0);
                }
                else
                {
                    desiredY = barRect.Bottom - hPx - (int)Math.Round(12 * scale);
                }
                y = Math.Clamp(desiredY, minY, maxY);
            }
            else
            {
                int desiredX;
                if (anchorBtnScreen is Rect btn && btn.Width > 0)
                {
                    double btnMid = (btn.Left + btn.Right) / 2.0;
                    bool rightHalf = btnMid > scr.Left + scr.Width * 0.55;
                    desiredX = rightHalf
                        ? (int)Math.Round(btn.Right) - wPx
                        : (int)Math.Round(btnMid - wPx / 2.0);
                }
                else
                {
                    desiredX = barRect.Right - wPx - (int)Math.Round(12 * scale);
                }
                x = Math.Clamp(desiredX, minX, maxX);

                if (edge == "Top")
                {
                    y = barRect.Bottom + gap;
                    if (y > maxY && barRect.Top - hPx - gap >= minY) y = barRect.Top - hPx - gap;
                }
                else
                {
                    y = barRect.Top - hPx - gap;
                    if (y < minY && barRect.Bottom + gap + hPx <= scr.Bottom - pad) y = barRect.Bottom + gap;
                }
                y = Math.Clamp(y, minY, maxY);
            }

            for (int pass = 0; pass < 2; pass++)
                Native.SetWindowPos(hwnd, Native.HWND_TOPMOST, x, y, 0, 0, 0x1 /*NOSIZE*/ | Native.SWP_SHOWWINDOW);
            Surface.ApplyOuterClip(hwnd, t, wPx, hPx);
            win.Opacity = 1;
            win.Activate();
        }
    }

    /// <summary>
    /// Всплывающее окно «Календарь + Погода + События» по клику на часы / виджет погоды.
    /// </summary>
    internal class CalendarWeatherWindow : Window
    {
        private Theme _theme;
        private IntPtr _hwnd;
        private DateTime _month = new(DateTime.Today.Year, DateTime.Today.Month, 1);
        private DateTime _selected = DateTime.Today;
        private List<CalendarEvent> _events;
        private readonly TextBlock _monthTitle = new() { FontWeight = FontWeights.SemiBold, FontSize = 14, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _dateLbl = new() { FontSize = 15, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private TextBlock _notifBtnText;
        private readonly TextBlock _evHeader = new() { FontWeight = FontWeights.SemiBold, FontSize = 12.5, Margin = new Thickness(2, 0, 0, 6) };
        private readonly TextBlock[] _wdLabels = new TextBlock[7];
        private readonly UniformGrid _daysGrid = new() { Columns = 7, Rows = 6 };
        private readonly StackPanel _eventsPanel = new();
        private readonly TextBox _newEventBox = new() { MinHeight = 34, FontSize = 12.5 };
        private readonly StackPanel _weatherBox = new();
        private readonly Border _rootCard = new() { Padding = new Thickness(16) };
        private Brush _fg, _fg2, _card, _hover, _accent, _onAccent, _line;

        public bool AllowClose { get; set; }
        public DateTime HiddenAt { get; private set; }

        public CalendarWeatherWindow(Window owner, Theme theme)
        {
            _theme = theme;
            _events = WeatherCalendarService.LoadEvents();
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 376;
            MaxHeight = 680;
            SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Owner = owner;

            BuildUi();
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
                ApplyColors();
            };
            Deactivated += (_, _) => { HiddenAt = DateTime.Now; Hide(); };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { HiddenAt = DateTime.Now; Hide(); } };
            Closing += (_, e) => { if (AllowClose) return; e.Cancel = true; HiddenAt = DateTime.Now; Hide(); };
        }

        private void ApplyTexts()
        {
            if (_notifBtnText != null) _notifBtnText.Text = Lang.Get("Cal_Notifications");
            _dateLbl.Text = DateTime.Now.ToString("dddd, d MMMM", Lang.Culture);
            _evHeader.Text = Lang.Get("Cal_EventsHeader");
            _newEventBox.ToolTip = Lang.Get("Cal_NewEventHint");
            var abbr = Lang.Culture.DateTimeFormat.AbbreviatedDayNames;
            for (int i = 0; i < 7; i++)
            {
                if (_wdLabels[i] != null)
                    _wdLabels[i].Text = abbr[(i + 1) % 7];
            }
        }

        public void ApplyLiveTheme(Theme theme)
        {
            _theme = theme ?? _theme;
            if (!IsVisible) return;
            ApplyColors();
            ApplyTexts();
            RenderWeather();
            RenderCalendar();
            RenderEvents();
        }

        private void ApplyColors()
        {
            (_fg, _fg2, _card, _hover, _line, _, _accent, _onAccent) =
                PopupUi.ApplyThemeResources(this, _hwnd, _rootCard, _theme);
        }

        private void BuildUi()
        {
            var stack = new StackPanel();

            var top = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var notifBtn = MakeIconTextBtn("\xEA8F", Lang.Get("Cal_Notifications"), () => { Hide(); Native.WinKey(0x4E); }, out _notifBtnText);
            DockPanel.SetDock(notifBtn, Dock.Right);
            top.Children.Add(notifBtn);
            _dateLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg");
            top.Children.Add(_dateLbl);
            stack.Children.Add(top);

            var wCard = new Border { Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 12), BorderThickness = new Thickness(1) };
            wCard.SetResourceReference(Border.CornerRadiusProperty, "PopInnerRadius");
            wCard.SetResourceReference(Border.BackgroundProperty, "PopCard");
            wCard.SetResourceReference(Border.BorderBrushProperty, "PopLine");
            wCard.Child = _weatherBox;
            stack.Children.Add(wCard);

            var calCard = new Border { Padding = new Thickness(10, 10, 10, 8), Margin = new Thickness(0, 0, 0, 12), BorderThickness = new Thickness(1) };
            calCard.SetResourceReference(Border.CornerRadiusProperty, "PopInnerRadius");
            calCard.SetResourceReference(Border.BackgroundProperty, "PopCard");
            calCard.SetResourceReference(Border.BorderBrushProperty, "PopLine");
            var calStack = new StackPanel();

            var calNav = new DockPanel { Margin = new Thickness(4, 0, 0, 8) };
            var prevBtn = MakeGlyphBtn("\xE76B", () => { _month = _month.AddMonths(-1); RenderCalendar(); });
            var nextBtn = MakeGlyphBtn("\xE76C", () => { _month = _month.AddMonths(1); RenderCalendar(); });
            DockPanel.SetDock(nextBtn, Dock.Right);
            DockPanel.SetDock(prevBtn, Dock.Right);
            calNav.Children.Add(nextBtn);
            calNav.Children.Add(prevBtn);
            _monthTitle.SetResourceReference(TextBlock.ForegroundProperty, "PopFg");
            calNav.Children.Add(_monthTitle);
            calStack.Children.Add(calNav);

            var wd = new UniformGrid { Columns = 7, Margin = new Thickness(0, 0, 0, 4) };
            for (int i = 0; i < 7; i++)
            {
                var lbl = new TextBlock { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11 };
                lbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg2");
                _wdLabels[i] = lbl;
                wd.Children.Add(lbl);
            }
            calStack.Children.Add(wd);
            calStack.Children.Add(_daysGrid);
            calCard.Child = calStack;
            stack.Children.Add(calCard);

            _evHeader.SetResourceReference(TextBlock.ForegroundProperty, "PopFg");
            stack.Children.Add(_evHeader);
            stack.Children.Add(new ScrollViewer { MaxHeight = 110, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _eventsPanel });

            var addRow = new DockPanel { Margin = new Thickness(0, 8, 0, 0) };
            var addBtn = MakeGlyphBtn("\xE710", AddEventFromBox, size: 32);
            addBtn.SetResourceReference(Control.BackgroundProperty, "PopCard");
            DockPanel.SetDock(addBtn, Dock.Right);
            addRow.Children.Add(addBtn);
            _newEventBox.Style = PopupUi.TextBoxStyle;
            _newEventBox.Margin = new Thickness(0, 0, 6, 0);
            _newEventBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) AddEventFromBox(); };
            addRow.Children.Add(_newEventBox);
            stack.Children.Add(addRow);

            ApplyTexts();
            _rootCard.Child = stack;
            Content = _rootCard;
        }

        private Button MakeGlyphBtn(string glyph, Action onClick, double size = 28)
        {
            var b = new Button
            {
                Style = PopupUi.FlatBtnStyle,
                Width = size, Height = size,
                Content = new TextBlock
                {
                    Text = glyph,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 12
                }
            };
            b.Click += (_, _) => onClick();
            return b;
        }

        private Button MakeIconTextBtn(string glyph, string text, Action onClick, out TextBlock textBlock)
        {
            var sp = new StackPanel { Orientation = Orientation.Horizontal };
            sp.Children.Add(new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0)
            });
            textBlock = new TextBlock { Text = text, FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
            sp.Children.Add(textBlock);
            var b = new Button { Style = PopupUi.FlatBtnStyle, Padding = new Thickness(8, 4, 8, 4), Content = sp };
            b.Click += (_, _) => onClick();
            return b;
        }

        private void AddEventFromBox()
        {
            string raw = _newEventBox.Text?.Trim();
            if (string.IsNullOrEmpty(raw)) return;
            string time = DateTime.Now.ToString("HH:mm");
            string title = raw;
            var m = System.Text.RegularExpressions.Regex.Match(raw, @"^(\d{1,2}[:.]\d{2})\s+(.+)$");
            if (m.Success)
            {
                string cand = m.Groups[1].Value.Replace('.', ':');
                if (TimeSpan.TryParseExact(cand, @"h\:mm", CultureInfo.InvariantCulture, out var ts))
                {
                    time = ts.ToString(@"hh\:mm");
                    title = m.Groups[2].Value.Trim();
                }
            }
            _events.Add(new CalendarEvent
            {
                Date = _selected.ToString("yyyy-MM-dd"),
                Time = time,
                Title = title
            });
            WeatherCalendarService.SaveEvents(_events);
            _newEventBox.Text = "";
            RenderCalendar();
            RenderEvents();
        }

        public void ShowAt(Native.RECT barRect, Rect? buttonScreenRect = null, Theme theme = null)
        {
            if (theme != null) _theme = theme;
            ApplyColors();
            ApplyTexts();
            WeatherCalendarService.RefreshWeatherAsync(_theme.WeatherCity);
            RenderWeather();
            RenderCalendar();
            RenderEvents();
            PopupUi.PlacePopup(this, _hwnd, _theme, barRect, buttonScreenRect);
        }

        private void RenderWeather()
        {
            _weatherBox.Children.Clear();
            var w = WeatherCalendarService.CurrentWeather;
            if (w == null)
            {
                _weatherBox.Children.Add(new TextBlock { Text = Lang.Get("Cal_LoadingWeather"), Foreground = _fg2, FontSize = 12 });
                return;
            }

            var top = new DockPanel();
            var refreshBtn = MakeGlyphBtn("\xE72C", () => { WeatherCalendarService.RefreshWeatherAsync(_theme.WeatherCity, force: true); RenderWeather(); }, size: 26);
            DockPanel.SetDock(refreshBtn, Dock.Right);
            top.Children.Add(refreshBtn);
            top.Children.Add(new TextBlock
            {
                Text = $"{w.Icon} {w.Temp}  {w.City}",
                FontSize = 16, FontWeight = FontWeights.SemiBold, Foreground = _fg, VerticalAlignment = VerticalAlignment.Center
            });
            _weatherBox.Children.Add(top);
            _weatherBox.Children.Add(new TextBlock
            {
                Text = Lang.Format("Cal_WeatherMeta", w.Desc, w.FeelsLike, w.Wind),
                FontSize = 11.5, Foreground = _fg2, Margin = new Thickness(0, 2, 0, 6)
            });

            if (w.Forecast.Count > 0)
            {
                var row = new UniformGrid { Columns = w.Forecast.Count };
                foreach (var d in w.Forecast)
                {
                    row.Children.Add(new TextBlock
                    {
                        Text = $"{d.Date[Math.Max(0, d.Date.Length - 5)..]}: {d.TempMin}..{d.TempMax}°",
                        FontSize = 11, Foreground = _fg2
                    });
                }
                _weatherBox.Children.Add(row);
            }
        }

        private void RenderCalendar()
        {
            _monthTitle.Text = _month.ToString("MMMM yyyy", Lang.Culture);
            _daysGrid.Children.Clear();

            int offset = ((int)_month.DayOfWeek + 6) % 7;
            var start = _month.AddDays(-offset);
            var eventDates = new HashSet<string>(_events.Select(e => e.Date));

            for (int i = 0; i < 42; i++)
            {
                var d = start.AddDays(i);
                bool curMonth = d.Month == _month.Month;
                bool isToday = d == DateTime.Today;
                bool isSel = d == _selected;
                bool hasEv = eventDates.Contains(d.ToString("yyyy-MM-dd"));

                var cell = new Grid();
                cell.Children.Add(new TextBlock
                {
                    Text = d.Day.ToString(),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = isToday ? _onAccent : (curMonth ? _fg : _fg2),
                    Opacity = curMonth ? 1.0 : 0.42,
                    FontSize = 12,
                    FontWeight = isToday || isSel ? FontWeights.SemiBold : FontWeights.Normal
                });
                if (hasEv)
                {
                    cell.Children.Add(new Border
                    {
                        Width = 4, Height = 4, CornerRadius = new CornerRadius(2),
                        Background = isToday ? _onAccent : _accent,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Bottom,
                        Margin = new Thickness(0, 0, 0, 2)
                    });
                }

                var btn = new Button
                {
                    Style = PopupUi.TileBtnStyle,
                    Content = cell,
                    Height = 32,
                    Margin = new Thickness(1.5),
                    Padding = new Thickness(0),
                    Background = isToday ? _accent : (isSel ? _hover : Brushes.Transparent),
                    BorderBrush = isToday ? _accent : (isSel ? _accent : Brushes.Transparent),
                    BorderThickness = new Thickness(1)
                };
                var picked = d;
                btn.Click += (_, _) =>
                {
                    _selected = picked;
                    if (picked.Month != _month.Month) _month = new DateTime(picked.Year, picked.Month, 1);
                    RenderCalendar();
                    RenderEvents();
                };
                _daysGrid.Children.Add(btn);
            }
        }

        private void RenderEvents()
        {
            _eventsPanel.Children.Clear();
            string key = _selected.ToString("yyyy-MM-dd");
            var list = _events.Where(e => e.Date == key).ToList();
            if (list.Count == 0)
            {
                _eventsPanel.Children.Add(new TextBlock
                {
                    Text = Lang.Format("Cal_NoEventsForDate", _selected),
                    Foreground = _fg2, FontSize = 12, Margin = new Thickness(2, 0, 0, 0)
                });
                return;
            }
            foreach (var ev in list)
            {
                var row = new DockPanel { Margin = new Thickness(2, 2, 2, 2) };
                var del = MakeGlyphBtn("\xE711", () =>
                {
                    _events.RemoveAll(x => x.Id == ev.Id);
                    WeatherCalendarService.SaveEvents(_events);
                    RenderCalendar();
                    RenderEvents();
                }, size: 24);
                DockPanel.SetDock(del, Dock.Right);
                row.Children.Add(del);
                row.Children.Add(new TextBlock
                {
                    Text = $"{ev.Time}  {ev.Title}",
                    Foreground = _fg, FontSize = 12.5,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis
                });
                _eventsPanel.Children.Add(row);
            }
        }
    }

    /// <summary>
    /// Всплывающее меню быстрых переключателей: устройство вывода звука, микшер приложений, яркость, DND, Wi-Fi/BT/VPN.
    /// </summary>
    internal class QuickTogglesWindow : Window
    {
        private Theme _theme;
        private readonly MainWindow _owner;
        private IntPtr _hwnd;
        private readonly Border _rootCard = new() { Padding = new Thickness(14) };
        private readonly ComboBox _audioCombo = new() { Height = 34, MaxDropDownHeight = 220 };
        private readonly Slider _masterSlider = new() { Minimum = 0, Maximum = 100 };
        private readonly TextBlock _masterPct = new() { Width = 38, FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        private readonly Button _masterMuteBtn = new() { Width = 30, Height = 28 };
        private readonly TextBlock _masterGlyph = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 15 };
        private readonly StackPanel _mixerPanel = new();
        private readonly Border _mixerCard = new() { BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 10) };
        private readonly StackPanel _brightPanel = new();
        private readonly Slider _brightSlider = new() { Minimum = 0, Maximum = 100 };
        private readonly TextBlock _brightPct = new() { Width = 38, FontSize = 12, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        private readonly UniformGrid _tilesGrid = new() { Columns = 2, Margin = new Thickness(-3, 0, -3, 0) };
        private readonly ContentControl _captureTileHost = new();
        private Button _soundSettingsBtn;
        private readonly TextBlock _titleLbl = new() { FontSize = 14, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
        private readonly TextBlock _outLbl = new() { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
        private readonly TextBlock _mixLbl = new() { FontSize = 11.5, Margin = new Thickness(0, 0, 0, 6) };
        private readonly System.Windows.Threading.DispatcherTimer _brightDebounce = new() { Interval = TimeSpan.FromMilliseconds(90) };
        private int _pendingBrightPct = -1;
        private Brush _fg, _fg2, _card, _hover, _accent, _onAccent, _line;
        private bool _updating;
        private bool _masterMuted;
        private bool _keepOpenForMenu;
        private int _requestId;
        private VpnStatusInfo _vpnStatus;

        public bool AllowClose { get; set; }
        public DateTime HiddenAt { get; private set; }

        public QuickTogglesWindow(MainWindow owner, Theme theme)
        {
            _owner = owner;
            _theme = theme;
            WindowStyle = WindowStyle.None;
            ResizeMode = ResizeMode.NoResize;
            ShowInTaskbar = false;
            Topmost = true;
            Width = 376;
            MaxHeight = 720;
            SizeToContent = SizeToContent.Height;
            Background = Brushes.Transparent;
            FontFamily = new FontFamily("Segoe UI Variable Text, Segoe UI");
            Owner = owner;

            BuildUi();
            SourceInitialized += (_, _) =>
            {
                _hwnd = new WindowInteropHelper(this).Handle;
                long ex = Native.GetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE).ToInt64();
                Native.SetWindowLongPtr(_hwnd, Native.GWL_EXSTYLE, (IntPtr)(ex | Native.WS_EX_TOOLWINDOW));
                ApplyColors();
            };
            Deactivated += (_, _) => { if (_keepOpenForMenu) return; HiddenAt = DateTime.Now; Hide(); };
            PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && !_keepOpenForMenu) { HiddenAt = DateTime.Now; Hide(); } };
            Closing += (_, e) => { if (AllowClose) return; e.Cancel = true; HiddenAt = DateTime.Now; Hide(); };
            _brightDebounce.Tick += (_, _) =>
            {
                _brightDebounce.Stop();
                if (_pendingBrightPct >= 0 && _owner != null)
                    SystemToggles.SetBrightness(new WindowInteropHelper(_owner).Handle, _pendingBrightPct);
            };
        }

        private void ApplyTexts()
        {
            if (_soundSettingsBtn != null) _soundSettingsBtn.ToolTip = Lang.Get("Quick_WinAudioSettings");
            _titleLbl.Text = Lang.Get("Quick_Title");
            _outLbl.Text = Lang.Get("Quick_OutputDevice");
            _mixLbl.Text = Lang.Get("Quick_AppMixer");
        }

        public void ApplyLiveTheme(Theme theme)
        {
            _theme = theme ?? _theme;
            if (!IsVisible) return;
            ApplyColors();
            ApplyTexts();
            RefreshAudioSessions();
            _ = RefreshTileStatesAsync(++_requestId);
        }

        private void ApplyColors()
        {
            (_fg, _fg2, _card, _hover, _line, _, _accent, _onAccent) =
                PopupUi.ApplyThemeResources(this, _hwnd, _rootCard, _theme);
            _masterPct.Foreground = _fg2;
            _brightPct.Foreground = _fg2;
        }

        private static Border MakeSectionCard()
        {
            var b = new Border { BorderThickness = new Thickness(1), Padding = new Thickness(12, 10, 12, 10), Margin = new Thickness(0, 0, 0, 10) };
            b.SetResourceReference(Border.CornerRadiusProperty, "PopInnerRadius");
            b.SetResourceReference(Border.BackgroundProperty, "PopCard");
            b.SetResourceReference(Border.BorderBrushProperty, "PopLine");
            return b;
        }

        private void BuildUi()
        {
            var stack = new StackPanel();

            // Header
            var topBar = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
            _soundSettingsBtn = new Button
            {
                Style = PopupUi.FlatBtnStyle,
                Width = 28, Height = 28,
                Content = new TextBlock { Text = "\xE713", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 13 }
            };
            _soundSettingsBtn.Click += (_, _) =>
            {
                Hide();
                try { Native.LaunchShellTarget("ms-settings:sound"); } catch { }
            };
            DockPanel.SetDock(_soundSettingsBtn, Dock.Right);
            topBar.Children.Add(_soundSettingsBtn);
            _titleLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg");
            topBar.Children.Add(_titleLbl);
            stack.Children.Add(topBar);

            // Audio output & sliders card
            var audioCard = MakeSectionCard();
            var audioStack = new StackPanel();
            _outLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg2");
            audioStack.Children.Add(_outLbl);

            _audioCombo.Style = PopupUi.ComboStyle;
            _audioCombo.ItemContainerStyle = PopupUi.ComboItemStyle;
            _audioCombo.Margin = new Thickness(0, 0, 0, 10);
            _audioCombo.SelectionChanged += (_, _) =>
            {
                if (_updating || _audioCombo.SelectedItem is not ComboBoxItem ci || ci.Tag is not string id) return;
                AudioMixerService.SetDefaultOutputDevice(id);
                RefreshAudioSessions();
            };
            audioStack.Children.Add(_audioCombo);

            // Master volume row
            var volRow = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            _masterMuteBtn.Style = PopupUi.FlatBtnStyle;
            _masterMuteBtn.Content = _masterGlyph;
            _masterMuteBtn.Margin = new Thickness(0, 0, 6, 0);
            _masterMuteBtn.Click += (_, _) =>
            {
                _masterMuted = !_masterMuted;
                UpdateMasterGlyph();
                AudioMixerService.SetMasterVolume((int)Math.Round(_masterSlider.Value), _masterMuted);
            };
            DockPanel.SetDock(_masterMuteBtn, Dock.Left);
            DockPanel.SetDock(_masterPct, Dock.Right);
            volRow.Children.Add(_masterMuteBtn);
            volRow.Children.Add(_masterPct);
            _masterSlider.Style = PopupUi.SliderStyle;
            _masterSlider.VerticalAlignment = VerticalAlignment.Center;
            _masterSlider.ValueChanged += (_, e) =>
            {
                if (_updating) return;
                int v = (int)Math.Round(e.NewValue);
                _masterPct.Text = $"{v}%";
                if (v > 0 && _masterMuted) _masterMuted = false;
                UpdateMasterGlyph();
                AudioMixerService.SetMasterVolume(v, v > 0 ? false : null);
            };
            volRow.Children.Add(_masterSlider);
            audioStack.Children.Add(volRow);

            // Brightness row
            var brRow = new DockPanel { Margin = new Thickness(0, 2, 0, 0) };
            var brIconBox = new Grid { Width = 30, Height = 24, Margin = new Thickness(0, 0, 6, 0) };
            var brGlyph = new TextBlock
            {
                Text = "\xE706",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 15, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            };
            brGlyph.SetResourceReference(TextBlock.ForegroundProperty, "PopFg");
            brIconBox.Children.Add(brGlyph);
            DockPanel.SetDock(brIconBox, Dock.Left);
            DockPanel.SetDock(_brightPct, Dock.Right);
            brRow.Children.Add(brIconBox);
            brRow.Children.Add(_brightPct);
            _brightSlider.Style = PopupUi.SliderStyle;
            _brightSlider.VerticalAlignment = VerticalAlignment.Center;
            _brightSlider.ValueChanged += (_, e) =>
            {
                int v = (int)Math.Round(e.NewValue);
                _brightPct.Text = $"{v}%";
                if (_updating) return;
                _pendingBrightPct = v;
                _brightDebounce.Stop();
                _brightDebounce.Start();
            };
            brRow.Children.Add(_brightSlider);
            _brightPanel.Children.Add(brRow);
            audioStack.Children.Add(_brightPanel);

            audioCard.Child = audioStack;
            stack.Children.Add(audioCard);

            // App mixer card
            _mixerCard.SetResourceReference(Border.CornerRadiusProperty, "PopInnerRadius");
            _mixerCard.SetResourceReference(Border.BackgroundProperty, "PopCard");
            _mixerCard.SetResourceReference(Border.BorderBrushProperty, "PopLine");
            var mixStack = new StackPanel();
            _mixLbl.SetResourceReference(TextBlock.ForegroundProperty, "PopFg2");
            mixStack.Children.Add(_mixLbl);
            mixStack.Children.Add(new ScrollViewer { MaxHeight = 156, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = _mixerPanel });
            _mixerCard.Child = mixStack;
            stack.Children.Add(_mixerCard);

            // Quick toggle tiles
            stack.Children.Add(_tilesGrid);
            stack.Children.Add(_captureTileHost);

            ApplyTexts();
            _rootCard.Child = stack;
            Content = _rootCard;
        }

        private void UpdateMasterGlyph()
        {
            int v = (int)Math.Round(_masterSlider.Value);
            _masterGlyph.Text = (_masterMuted || v == 0) ? "\xE74F" : (v < 35 ? "\xE993" : (v < 70 ? "\xE994" : "\xE767"));
        }

        public async void ShowAt(Native.RECT barRect, Rect? buttonScreenRect = null, Theme theme = null)
        {
            try
            {
                if (theme != null) _theme = theme;
                ApplyColors();
                ApplyTexts();
                _updating = true;
                try
                {
                    _audioCombo.Items.Clear();
                    var devs = AudioMixerService.GetOutputDevices();
                    int sel = 0;
                    for (int i = 0; i < devs.Count; i++)
                    {
                        _audioCombo.Items.Add(new ComboBoxItem { Content = devs[i].Name, Tag = devs[i].Id });
                        if (devs[i].IsDefault) sel = i;
                    }
                    if (_audioCombo.Items.Count > 0) _audioCombo.SelectedIndex = sel;

                    var master = Audio.Get();
                    int vol = master?.volume ?? 50;
                    _masterMuted = master?.muted ?? false;
                    _masterSlider.Value = vol;
                    _masterPct.Text = $"{vol}%";
                    UpdateMasterGlyph();

                    int? br = SystemToggles.GetBrightness(new WindowInteropHelper(_owner).Handle);
                    int brVal = br ?? 80;
                    _brightSlider.Value = brVal;
                    _brightPct.Text = $"{brVal}%";
                }
                finally { _updating = false; }

                RefreshAudioSessions();
                BuildInitialTiles();
                PopupUi.PlacePopup(this, _hwnd, _theme, barRect, buttonScreenRect);

                int req = ++_requestId;
                await RefreshTileStatesAsync(req);
            }
            catch (Exception ex) { App.Log("QuickToggles.ShowAt: " + ex.Message); }
        }

        private void RefreshAudioSessions()
        {
            _mixerPanel.Children.Clear();
            var sessions = AudioMixerService.GetAppSessions();
            if (sessions.Count == 0)
            {
                _mixerPanel.Children.Add(new TextBlock { Text = Lang.Get("Quick_NoAudioStreams"), Foreground = _fg2, FontSize = 11.5 });
                return;
            }
            foreach (var s in sessions)
            {
                var row = new DockPanel { Margin = new Thickness(0, 3, 0, 3) };
                var glyph = new TextBlock
                {
                    Text = s.Muted ? "\xE74F" : "\xE767",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 13
                };
                var muteBtn = new Button { Style = PopupUi.FlatBtnStyle, Width = 28, Height = 26, Content = glyph, Margin = new Thickness(4, 0, 0, 0) };
                var pct = new TextBlock
                {
                    Text = $"{s.Volume}%",
                    Width = 34, FontSize = 11.5, Foreground = _fg2,
                    TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                };
                var nameTb = new TextBlock
                {
                    Text = s.Name, Width = 96, Foreground = _fg, FontSize = 12,
                    TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                    ToolTip = s.Name
                };
                var sl = new Slider { Style = PopupUi.SliderStyle, Minimum = 0, Maximum = 100, Value = s.Volume, VerticalAlignment = VerticalAlignment.Center };

                muteBtn.Click += (_, _) =>
                {
                    s.Muted = !s.Muted;
                    glyph.Text = s.Muted ? "\xE74F" : "\xE767";
                    AudioMixerService.SetAppVolume(s.ProcessIds, (int)Math.Round(sl.Value), s.Muted);
                };
                sl.ValueChanged += (_, e) =>
                {
                    int v = (int)Math.Round(e.NewValue);
                    pct.Text = $"{v}%";
                    if (v > 0 && s.Muted) { s.Muted = false; glyph.Text = "\xE767"; }
                    AudioMixerService.SetAppVolume(s.ProcessIds, v, s.Muted);
                };

                DockPanel.SetDock(muteBtn, Dock.Right);
                DockPanel.SetDock(pct, Dock.Right);
                DockPanel.SetDock(nameTb, Dock.Left);
                row.Children.Add(muteBtn);
                row.Children.Add(pct);
                row.Children.Add(nameTb);
                row.Children.Add(sl);
                _mixerPanel.Children.Add(row);
            }
        }

        private bool _dndState, _wifiState, _btState;

        private void BuildInitialTiles()
        {
            _dndState = SystemToggles.IsDndEnabled();
            RenderTiles();
        }

        private async Task RefreshTileStatesAsync(int req, bool forceVpnScan = false)
        {
            _dndState = SystemToggles.IsDndEnabled();
            var vpnTask = Task.Run(() => VpnService.GetStatus(_theme, forceVpnScan));
            var radiosTask = SystemToggles.GetRadioStatesAsync();
            await Task.WhenAll(vpnTask, radiosTask);
            if (req != _requestId) return;
            _vpnStatus = vpnTask.Result;
            _wifiState = radiosTask.Result.wifiOn;
            _btState = radiosTask.Result.btOn;
            RenderTiles();
        }

        private void RenderTiles()
        {
            _tilesGrid.Children.Clear();
            string onTxt = Lang.Get("Quick_StateOn");
            string offTxt = Lang.Get("Quick_StateOff");
            _tilesGrid.Children.Add(MakeTile("\xE708", Lang.Get("Quick_Dnd"), _dndState ? onTxt : offTxt, _dndState, () =>
            {
                _dndState = !_dndState;
                SystemToggles.SetDnd(_dndState);
                RenderTiles();
            }));
            _tilesGrid.Children.Add(MakeTile("\xE701", "Wi-Fi", _wifiState ? onTxt : offTxt, _wifiState, async () =>
            {
                try
                {
                    if (!await SystemToggles.ToggleRadioAsync(RadioKind.WiFi))
                        try { Native.LaunchShellTarget("ms-settings:network-wifi"); } catch { }
                    else await RefreshTileStatesAsync(++_requestId);
                }
                catch { }
            }));
            _tilesGrid.Children.Add(MakeTile("\xE702", "Bluetooth", _btState ? onTxt : offTxt, _btState, async () =>
            {
                try
                {
                    if (!await SystemToggles.ToggleRadioAsync(RadioKind.Bluetooth))
                        try { Native.LaunchShellTarget("ms-settings:bluetooth"); } catch { }
                    else await RefreshTileStatesAsync(++_requestId);
                }
                catch { }
            }));
            _tilesGrid.Children.Add(BuildVpnTile());

            bool excl = _theme.ExcludeFromCapture;
            _captureTileHost.Content = MakeTile(
                excl ? "\xED1A" : "\xE890",
                Lang.Get("Quick_HideCapture"),
                excl ? Lang.Get("Quick_HideCaptureOn") : Lang.Get("Quick_HideCaptureOff"),
                excl,
                () =>
                {
                    _theme.ExcludeFromCapture = !_theme.ExcludeFromCapture;
                    Native.ApplyCaptureExclusion(_hwnd, _theme.ExcludeFromCapture);
                    RenderTiles();
                    _owner?.ApplySettings();
                    _owner?.RefreshSettingsUiIfOpen();
                },
                height: 46,
                margin: new Thickness(0, 3, 0, 0));
        }

        private FrameworkElement BuildVpnTile()
        {
            var st = _vpnStatus ?? new VpnStatusInfo();
            var client = st.ActiveClient;
            bool active = st.Connected;
            string title = client != null ? client.Name : "VPN";
            string sub = active
                ? (st.TunActive ? Lang.Get("Quick_VpnTun") : (st.ProxyActive ? Lang.Get("Quick_VpnProxy") : Lang.Get("Quick_VpnActive")))
                : (client == null ? Lang.Get("Quick_VpnNotFound") : (st.ClientRunning ? Lang.Get("Quick_VpnOffOpen") : Lang.Get("Quick_VpnOffLaunch")));

            Brush textBrush = active ? _onAccent : _fg;
            Brush subBrush = active ? _onAccent : _fg2;

            var mainGrid = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var icon = new TextBlock
            {
                Text = "\xE705",
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16, Foreground = textBrush, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 9, 0)
            };
            DockPanel.SetDock(icon, Dock.Left);
            mainGrid.Children.Add(icon);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = textBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            labels.Children.Add(new TextBlock
            {
                Text = sub, FontSize = 10.5, Foreground = subBrush, Opacity = active ? 0.85 : 1.0,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            mainGrid.Children.Add(labels);

            var mainBtn = new Button
            {
                Style = PopupUi.TileBtnStyle,
                Content = mainGrid,
                Padding = new Thickness(12, 6, 6, 6),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(0),
                ToolTip = Lang.Get("Quick_VpnTip")
            };

            var dropBtn = new Button
            {
                Style = PopupUi.TileBtnStyle,
                Width = 28,
                Padding = new Thickness(0),
                Background = Brushes.Transparent,
                BorderThickness = new Thickness(1, 0, 0, 0),
                BorderBrush = active ? new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)) : _line,
                ToolTip = Lang.Get("Quick_VpnMenuTip"),
                Content = new TextBlock
                {
                    Text = "\xE70D",
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    FontSize = 10, Foreground = subBrush,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                }
            };

            var shell = new Border
            {
                Height = 52,
                Margin = new Thickness(3),
                Background = active ? _accent : _card,
                BorderBrush = active ? _accent : _line,
                BorderThickness = new Thickness(1)
            };
            shell.SetResourceReference(Border.CornerRadiusProperty, "PopInnerRadius");

            var split = new Grid();
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            split.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            Grid.SetColumn(mainBtn, 0);
            Grid.SetColumn(dropBtn, 1);
            split.Children.Add(mainBtn);
            split.Children.Add(dropBtn);
            shell.Child = split;

            mainBtn.Click += async (_, _) =>
            {
                try
                {
                    if (client == null)
                    {
                        BrowseAndSelectVpnExe();
                        return;
                    }
                    bool openedWindow = await VpnService.ToggleAsync(_theme);
                    if (openedWindow)
                    {
                        HiddenAt = DateTime.Now;
                        Hide();
                        return;
                    }
                    await Task.Delay(500);
                    await RefreshTileStatesAsync(++_requestId);
                }
                catch { }
            };

            Brush partHover = active
                ? new SolidColorBrush(Color.FromArgb(0x28, 0xFF, 0xFF, 0xFF))
                : _hover;
            mainBtn.MouseEnter += (_, _) => mainBtn.Background = partHover;
            mainBtn.MouseLeave += (_, _) => mainBtn.Background = Brushes.Transparent;
            dropBtn.MouseEnter += (_, _) => dropBtn.Background = partHover;
            dropBtn.MouseLeave += (_, _) => dropBtn.Background = Brushes.Transparent;

            dropBtn.Click += (_, _) => ShowVpnMenu(shell);
            shell.MouseRightButtonUp += (_, e) => { e.Handled = true; ShowVpnMenu(shell); };
            return shell;
        }

        private void ShowVpnMenu(FrameworkElement anchor)
        {
            var st = _vpnStatus ?? VpnService.GetStatus(_theme);
            var menu = new ContextMenu
            {
                PlacementTarget = anchor,
                Placement = PlacementMode.Top
            };

            if (st.Clients.Count > 0)
            {
                foreach (var c in st.Clients)
                {
                    bool isSel = st.ActiveClient != null && string.Equals(c.Id, st.ActiveClient.Id, StringComparison.OrdinalIgnoreCase);
                    var mi = new MenuItem
                    {
                        Header = c.Name,
                        IsChecked = isSel,
                        IsCheckable = true
                    };
                    var chosen = c;
                    mi.Click += (_, _) =>
                    {
                        _theme.SelectedVpnPath = chosen.Id;
                        _theme.Save();
                        TaskbarHost.RequestSave();
                        _ = RefreshTileStatesAsync(++_requestId);
                    };
                    menu.Items.Add(mi);
                }
                menu.Items.Add(new Separator());
            }

            if (st.ActiveClient != null)
            {
                var openMi = new MenuItem { Header = Lang.Format("Quick_VpnOpenClient", st.ActiveClient.Name) };
                var target = st.ActiveClient;
                openMi.Click += (_, _) => { Hide(); VpnService.OpenClientWindow(target); };
                menu.Items.Add(openMi);
            }

            var addMi = new MenuItem { Header = Lang.Get("Quick_VpnPickExe") };
            addMi.Click += (_, _) => BrowseAndSelectVpnExe();
            menu.Items.Add(addMi);

            var rescanMi = new MenuItem { Header = Lang.Get("Quick_VpnRescan") };
            rescanMi.Click += async (_, _) => { try { await RefreshTileStatesAsync(++_requestId, forceVpnScan: true); } catch { } };
            menu.Items.Add(rescanMi);

            var winMi = new MenuItem { Header = Lang.Get("Quick_VpnWinSettings") };
            winMi.Click += (_, _) =>
            {
                Hide();
                try { Native.LaunchShellTarget("ms-settings:network-vpn"); } catch { }
            };
            menu.Items.Add(winMi);

            _keepOpenForMenu = true;
            menu.Closed += (_, _) =>
            {
                _keepOpenForMenu = false;
                if (IsVisible) Activate();
            };
            menu.IsOpen = true;
        }

        private void BrowseAndSelectVpnExe()
        {
            _keepOpenForMenu = true;
            try
            {
                var dlg = new Microsoft.Win32.OpenFileDialog
                {
                    Filter = Lang.Get("Quick_VpnExeFilter"),
                    Title = Lang.Get("Quick_VpnPickTitle")
                };
                if (dlg.ShowDialog(this) != true) return;
                _theme.CustomVpnApps ??= new List<string>();
                if (!_theme.CustomVpnApps.Contains(dlg.FileName, StringComparer.OrdinalIgnoreCase))
                    _theme.CustomVpnApps.Add(dlg.FileName);
                _theme.SelectedVpnPath = dlg.FileName;
                _theme.Save();
                TaskbarHost.RequestSave();
                _ = RefreshTileStatesAsync(++_requestId, forceVpnScan: true);
            }
            finally
            {
                _keepOpenForMenu = false;
                if (IsVisible) Activate();
            }
        }

        private Button MakeTile(string glyph, string title, string status, bool active, Action onClick,
            double height = 52, Thickness? margin = null)
        {
            Brush textBrush = active ? _onAccent : _fg;
            Brush subBrush = active ? _onAccent : _fg2;

            var grid = new DockPanel { VerticalAlignment = VerticalAlignment.Center };
            var icon = new TextBlock
            {
                Text = glyph,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                FontSize = 16, Foreground = textBrush, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 10, 0)
            };
            DockPanel.SetDock(icon, Dock.Left);
            grid.Children.Add(icon);

            var labels = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = title, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = textBrush,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            labels.Children.Add(new TextBlock
            {
                Text = status, FontSize = 10.5, Foreground = subBrush, Opacity = active ? 0.85 : 1.0,
                TextTrimming = TextTrimming.CharacterEllipsis
            });
            grid.Children.Add(labels);

            var b = new Button
            {
                Style = PopupUi.TileBtnStyle,
                Content = grid,
                Height = height,
                Padding = new Thickness(12, 6, 10, 6),
                Margin = margin ?? new Thickness(3),
                Background = active ? _accent : _card,
                BorderBrush = active ? _accent : _line
            };
            b.Click += (_, _) => onClick();
            return b;
        }
    }
}
