using System;
using System.Collections.Generic;
using System.Windows.Media;
using System.Windows.Threading;

namespace System.Windows
{
    public enum WindowState { Normal, Minimized, Maximized }
    public enum WindowStartupLocation { Manual, CenterScreen, CenterOwner }
    public enum ResizeMode { NoResize, CanMinimize, CanResize, CanResizeWithGrip }
    public enum Visibility { Visible, Hidden, Collapsed }
    public enum TextWrapping { NoWrap, Wrap }
    public enum VerticalAlignment { Top, Center, Bottom, Stretch }
    public enum HorizontalAlignment { Left, Center, Right, Stretch }
    public enum MessageBoxButton { OK, OKCancel, YesNoCancel, YesNo }
    public enum MessageBoxImage { None, Error, Question, Warning, Information }
    public enum MessageBoxResult { None, OK, Cancel, Yes, No }
    public struct Thickness { public double Left, Top, Right, Bottom; public Thickness(double u) { Left = Top = Right = Bottom = u; } public Thickness(double l, double t, double r, double b) { Left = l; Top = t; Right = r; Bottom = b; } }
    public struct CornerRadius { public double TopLeft, TopRight, BottomRight, BottomLeft; public CornerRadius(double u) { TopLeft = TopRight = BottomRight = BottomLeft = u; } }
    public struct Point { public double X, Y; public Point(double x, double y) { X = x; Y = y; } }
    public struct Rect { public double X, Y, Width, Height; public Rect(double x, double y, double w, double h) { X = x; Y = y; Width = w; Height = h; } }
    public class FontWeight { }
    public static class FontWeights
    {
        public static readonly FontWeight Normal = new FontWeight();
        public static readonly FontWeight Medium = new FontWeight();
        public static readonly FontWeight SemiBold = new FontWeight();
        public static readonly FontWeight Bold = new FontWeight();
    }
    public class DependencyObject { }
    public class UIElement : DependencyObject
    {
        public Visibility Visibility { get; set; }
        public bool IsEnabled { get; set; } = true;
        public double Opacity { get; set; } = 1.0;
        public Thickness Margin { get; set; }
        public double Width { get; set; }
        public double Height { get; set; }
        public object Cursor { get; set; }
        public bool Focus() { return true; }
    }
    public class FrameworkElement : UIElement
    {
        public object Tag { get; set; }
        public object ToolTip { get; set; }
    }
    public static class LogicalTreeHelper
    {
        public static System.Collections.IEnumerable GetChildren(DependencyObject current) { return new object[0]; }
    }
    public class Window : FrameworkElement
    {
        public string Title { get; set; }
        public ImageSource Icon { get; set; }
        public WindowState WindowState { get; set; }
        public WindowStartupLocation WindowStartupLocation { get; set; }
        public ResizeMode ResizeMode { get; set; }
        public Window Owner { get; set; }
        public Brush Background { get; set; }
        public Brush Foreground { get; set; }
        public object Content { get; set; }
        public Dispatcher Dispatcher { get; } = Dispatcher.CurrentDispatcher;
        public event EventHandler SourceInitialized;
        public event EventHandler Closed;
        public object FindName(string name) { return null; }
        public void Show() { SourceInitialized?.Invoke(this, EventArgs.Empty); }
        public bool? ShowDialog() { SourceInitialized?.Invoke(this, EventArgs.Empty); return true; }
        public bool Activate() { return true; }
        public void Close() { Closed?.Invoke(this, EventArgs.Empty); }
    }
    public static class MessageBox
    {
        public static MessageBoxResult Show(Window owner, string text, string caption, MessageBoxButton button, MessageBoxImage icon) { return MessageBoxResult.OK; }
    }
}

namespace System.Windows.Controls
{
    public enum Orientation { Horizontal, Vertical }
    public class ContentControl : FrameworkElement
    {
        public object Content { get; set; }
    }
    public class Button : ContentControl
    {
        public Brush Background { get; set; }
        public Brush Foreground { get; set; }
        public Brush BorderBrush { get; set; }
        public Thickness BorderThickness { get; set; }
        public Thickness Padding { get; set; }
        public double FontSize { get; set; }
        public FontWeight FontWeight { get; set; }
        public event EventHandler Click;
    }
    public class TextBlock : FrameworkElement { public string Text { get; set; } public Brush Foreground { get; set; } public double FontSize { get; set; } public FontWeight FontWeight { get; set; } public TextWrapping TextWrapping { get; set; } }
    public class TextBox : FrameworkElement
    {
        public string Text { get; set; }
        public int CaretIndex { get; set; }
        public bool IsReadOnly { get; set; }
        public Brush Background { get; set; }
        public Brush Foreground { get; set; }
        public Brush BorderBrush { get; set; }
        public Thickness Padding { get; set; }
        public event EventHandler TextChanged;
    }
    public class PasswordBox : FrameworkElement { public string Password { get; set; } }
    public class CheckBox : ContentControl { public Brush Foreground { get; set; } public bool? IsChecked { get; set; } }
    public class RadioButton : ContentControl { public bool? IsChecked { get; set; } public event EventHandler Checked; }
    public class ComboBox : UIElement
    {
        public List<object> Items { get; } = new List<object>();
        public object SelectedItem { get; set; }
        public int SelectedIndex { get; set; } = -1;
        public event EventHandler SelectionChanged;
    }
    public class ComboBoxItem : UIElement { public object Content { get; set; } public object Tag { get; set; } }
    public class ListBox : UIElement
    {
        public List<object> Items { get; } = new List<object>();
        public object SelectedItem { get; set; }
        public int SelectedIndex { get; set; } = -1;
        public Brush Background { get; set; }
        public Brush Foreground { get; set; }
        public Brush BorderBrush { get; set; }
        public event EventHandler SelectionChanged;
        public event EventHandler MouseDoubleClick;
    }
    public class ListBoxItem : UIElement { public object Content { get; set; } public object Tag { get; set; } public Brush Foreground { get; set; } }
    public class Slider : UIElement { public double Value { get; set; } public event EventHandler ValueChanged; }
    public class Border : UIElement { public Brush Background { get; set; } public Brush BorderBrush { get; set; } }
    public class WrapPanel : UIElement { public List<UIElement> Children { get; } = new List<UIElement>(); }
    public class StackPanel : UIElement
    {
        public Orientation Orientation { get; set; }
        public HorizontalAlignment HorizontalAlignment { get; set; }
        public List<UIElement> Children { get; } = new List<UIElement>();
    }
}

namespace System.Windows.Shapes { public class Ellipse : UIElement { public Brush Fill { get; set; } } }
namespace System.Windows.Controls.Primitives { public class ToggleButton : System.Windows.Controls.Button { } }
namespace System.Windows.Input { public static class Cursors { public static readonly object Hand = new object(); } }
namespace System.Windows.Interop { public class WindowInteropHelper { public WindowInteropHelper(Window w) { } public IntPtr Handle { get { return IntPtr.Zero; } } } }
namespace System.Windows.Markup { public static class XamlReader { public static object Parse(string x) { return new Window(); } } }
namespace System.Windows.Media
{
    public struct Color { public byte R, G, B, A; public static Color FromRgb(byte r, byte g, byte b) { return new Color { A = 255, R = r, G = g, B = b }; } }
    public class Brush { public void Freeze() { } }
    public class SolidColorBrush : Brush { public SolidColorBrush(Color c) { } }
    public static class Brushes
    {
        public static readonly Brush Transparent = new SolidColorBrush(new Color());
        public static readonly Brush White = new SolidColorBrush(Color.FromRgb(255, 255, 255));
    }
    public class Pen { public Pen(Brush b, double t) { } }
    public class ImageSource { public void Freeze() { } }
    public static class PixelFormats { public static readonly object Pbgra32 = new object(); }
    public class DrawingContext : IDisposable { public void DrawRoundedRectangle(Brush b, Pen p, Rect r, double rx, double ry) { } public void DrawEllipse(Brush b, Pen p, Point c, double rx, double ry) { } public void Dispose() { } }
    public class DrawingVisual { public DrawingContext RenderOpen() { return new DrawingContext(); } }
}
namespace System.Windows.Media.Imaging
{
    public class RenderTargetBitmap : System.Windows.Media.ImageSource
    {
        public RenderTargetBitmap(int w, int h, double dx, double dy, object pf) { }
        public void Render(System.Windows.Media.DrawingVisual v) { }
    }
}
namespace System.Windows.Threading
{
    public class Dispatcher
    {
        public static readonly Dispatcher CurrentDispatcher = new Dispatcher();
        public void Invoke(Action a) { a?.Invoke(); }
        public void InvokeShutdown() { }
        public static void Run() { }
    }
    public class DispatcherTimer
    {
        public TimeSpan Interval { get; set; }
        public event EventHandler Tick;
        public void Start() { }
        public void Stop() { }
    }
}
