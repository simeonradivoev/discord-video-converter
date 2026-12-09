using System;
using System.IO;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;

namespace DiscordVideoConverter
{
    // Discord-like dark look on top of Avalonia's Fluent theme, plus small control factories.
    public static class Skin
    {
        public static readonly Color Bg = Color.FromRgb(0x1e, 0x1f, 0x22), Card = Color.FromRgb(0x2b, 0x2d, 0x31),
            Field = Color.FromRgb(0x38, 0x3a, 0x40), Hover = Color.FromRgb(0x4e, 0x50, 0x58), Fg = Color.FromRgb(0xdb, 0xde, 0xe1),
            Dim = Color.FromRgb(0x94, 0x9b, 0xa4), Accent = Color.FromRgb(0x58, 0x65, 0xf2), AccentHover = Color.FromRgb(0x47, 0x52, 0xc4),
            AccentSel = Color.FromRgb(0x3c, 0x42, 0x70), Good = Color.FromRgb(0x23, 0xa5, 0x5a), Warn = Color.FromRgb(0xf0, 0xb2, 0x32),
            Bad = Color.FromRgb(0xf2, 0x3f, 0x43), BadHover = Color.FromRgb(0xc9, 0x32, 0x36), White = Colors.White;

        public static IBrush Brush(Color c) { return new SolidColorBrush(c); }

        // Font sizes in device-independent pixels (the WinForms version used points: 9.75pt = 13px).
        public const double Small = 11.5, Normal = 13, Big = 15;

        public static void Apply(Application app)
        {
            app.RequestedThemeVariant = ThemeVariant.Dark;
            app.Styles.Add(new FluentTheme
            {
                Palettes = { [ThemeVariant.Dark] = new ColorPaletteResources { Accent = Accent, RegionColor = Bg } }
            });
            var r = app.Resources;
            void Set(string key, Color c) { r[key] = Brush(c); }
            Set("ButtonBackground", Field); Set("ButtonBackgroundPointerOver", Hover); Set("ButtonBackgroundPressed", Hover);
            Set("ButtonForeground", Fg); Set("ButtonForegroundPointerOver", Fg); Set("ButtonForegroundPressed", Fg);
            Set("AccentButtonBackground", Accent); Set("AccentButtonBackgroundPointerOver", AccentHover); Set("AccentButtonBackgroundPressed", AccentHover);
            Set("AccentButtonForeground", White); Set("AccentButtonForegroundPointerOver", White); Set("AccentButtonForegroundPressed", White);
            Set("ToggleButtonBackground", Field); Set("ToggleButtonBackgroundPointerOver", Hover); Set("ToggleButtonBackgroundPressed", Hover);
            Set("ToggleButtonForeground", Fg); Set("ToggleButtonForegroundPointerOver", Fg); Set("ToggleButtonForegroundPressed", Fg);
            Set("ToggleButtonBackgroundChecked", Accent); Set("ToggleButtonBackgroundCheckedPointerOver", AccentHover);
            Set("ToggleButtonBackgroundCheckedPressed", AccentHover); Set("ToggleButtonForegroundChecked", White);
            Set("ToggleButtonForegroundCheckedPointerOver", White); Set("ToggleButtonForegroundCheckedPressed", White);
            Set("TextControlBackground", Field); Set("TextControlBackgroundPointerOver", Field); Set("TextControlBackgroundFocused", Bg);
            Set("TextControlForeground", Fg); Set("TextControlForegroundPointerOver", Fg); Set("TextControlForegroundFocused", Fg);
            Set("ComboBoxBackground", Field); Set("ComboBoxBackgroundPointerOver", Hover); Set("ComboBoxBackgroundPressed", Hover);
            Set("ComboBoxForeground", Fg); Set("ComboBoxDropDownBackground", Card);
            // the red Cancel button while converting
            app.Styles.Add(new Style(x => x.OfType<Button>().Class("danger").Template().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brush(Bad)), new Setter(ContentPresenter.ForegroundProperty, Brush(White)) }
            });
            app.Styles.Add(new Style(x => x.OfType<Button>().Class("danger").Class(":pointerover").Template().Name("PART_ContentPresenter"))
            {
                Setters = { new Setter(ContentPresenter.BackgroundProperty, Brush(BadHover)) }
            });
        }

        static WindowIcon icon;
        public static WindowIcon Icon
        {
            get
            {
                if (icon == null)
                {
                    try
                    {
                        using Stream s = typeof(Skin).Assembly.GetManifestResourceStream("icon.png");
                        if (s != null) icon = new WindowIcon(s);
                    }
                    catch { }
                }
                return icon;
            }
        }

        public static void Window(Window w, string title)
        {
            w.Title = title;
            w.Background = Brush(Bg);
            w.Foreground = Brush(Fg);
            w.FontSize = Normal;
            var i = Icon;
            if (i != null) w.Icon = i;
        }

        public static Button Button(string text, bool accent = false)
        {
            var b = new Button
            {
                Content = text, Padding = new Thickness(12, 5), CornerRadius = new CornerRadius(4), Margin = new Thickness(3),
                HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                Cursor = new Cursor(StandardCursorType.Hand)
            };
            if (accent) b.Classes.Add("accent");
            return b;
        }

        public static TextBlock Label(string text, Color color, double size = Normal, bool bold = false)
        {
            return new TextBlock
            {
                Text = text, Foreground = Brush(color), FontSize = size, FontWeight = bold ? FontWeight.SemiBold : FontWeight.Normal,
                VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(3)
            };
        }

        public static ComboBox Combo(string[] items)
        {
            return new ComboBox { ItemsSource = items, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(3) };
        }

        public static TextBox Text(string text)
        {
            return new TextBox { Text = text, Margin = new Thickness(3), MinHeight = 28, Padding = new Thickness(6, 4), VerticalContentAlignment = VerticalAlignment.Center };
        }

        public static CheckBox Check(string text)
        {
            return new CheckBox { Content = text, Margin = new Thickness(3, 0) };
        }

        // A radio button drawn like a toggle button (the size presets).
        public static RadioButton Toggle(string text, string group)
        {
            var r = new RadioButton
            {
                Content = text, GroupName = group, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center, Margin = new Thickness(1), Padding = new Thickness(0, 5), MinWidth = 0, Cursor = new Cursor(StandardCursorType.Hand)
            };
            if (Application.Current != null && Application.Current.TryFindResource(typeof(ToggleButton), out object t) && t is ControlTheme ct) r.Theme = ct;
            return r;
        }

        public static Border CardOf(Control child)
        {
            return new Border { Background = Brush(Card), CornerRadius = new CornerRadius(6), Padding = new Thickness(10), Margin = new Thickness(4), Child = child };
        }
    }

    // Message boxes (Avalonia has none built in).
    public static class Dialogs
    {
        public static Task<string> Show(Window owner, string text, string title = null, params string[] buttons)
        {
            if (buttons == null || buttons.Length == 0) buttons = new[] { "OK" };
            var tcs = new TaskCompletionSource<string>();
            string result = null;
            var w = new Window { SizeToContent = SizeToContent.WidthAndHeight, CanResize = false, ShowInTaskbar = owner == null };
            Skin.Window(w, title ?? AppInfo.Name);
            w.WindowStartupLocation = owner != null ? WindowStartupLocation.CenterOwner : WindowStartupLocation.CenterScreen;
            var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 14, 0, 0) };
            for (int i = 0; i < buttons.Length; i++)
            {
                string label = buttons[i];
                var b = Skin.Button(label, i == 0);
                b.MinWidth = 90;
                b.Click += delegate { result = label; w.Close(); };
                row.Children.Add(b);
            }
            var text1 = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, MaxWidth = 520 };
            w.Content = new StackPanel { Margin = new Thickness(20), Children = { new ScrollViewer { Content = text1, MaxHeight = 420 }, row } };
            w.Closed += delegate { tcs.TrySetResult(result); };
            if (owner != null && owner.IsVisible) w.ShowDialog(owner);
            else w.Show();
            return tcs.Task;
        }
    }
}
