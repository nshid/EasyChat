using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace EasyChat.UI;

/// <summary>
/// Non-intrusive desktop toast notification displayed when EasyChat is minimized.
/// Replaces the legacy raw-HDC DesktopDraw utility.
/// </summary>
public partial class NotificationToastWindow : Window
{
    private readonly Action? _onActivate;
    private readonly DispatcherTimer _closeTimer;

    public NotificationToastWindow(string title, string body, Action? onActivate = null)
    {
        InitializeComponent();
        _onActivate = onActivate;
        TitleText.Text = title;
        BodyText.Text = body;

        Loaded += (_, _) => PositionBottomRight();

        _closeTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromSeconds(4.5)
        };
        _closeTimer.Tick += (_, _) =>
        {
            _closeTimer.Stop();
            Close();
        };
        _closeTimer.Start();
    }

    private void PositionBottomRight()
    {
        var workArea = SystemParameters.WorkArea;
        Left = Math.Max(workArea.Left, workArea.Right - ActualWidth - 8);
        Top = Math.Max(workArea.Top, workArea.Bottom - ActualHeight - 8);
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _closeTimer.Stop();
        _onActivate?.Invoke();
        Close();
    }
}
