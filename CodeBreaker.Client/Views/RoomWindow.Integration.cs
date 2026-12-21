using System.Windows;
using System.Windows.Media;
using CodeBreaker.Client.Room;

namespace CodeBreaker.Client.Views;

public partial class RoomWindow
{
    private readonly RoomSamplesController _samplesController = new();
    private bool _isBoardOverlayOpen;
    private bool _canCloseBoardOverlay = true;

    public void ApplyModeHeader(string gameMode, string badgeText, bool isFrozen)
    {
        _samplesController.SetModeHeader(gameMode, badgeText, isFrozen);

        if (FindName("ModeBadgeText") is System.Windows.Controls.TextBlock badge)
            badge.Text = _samplesController.ModeBadgeText;

        if (FindName("ModeBadgeBorder") is System.Windows.Controls.Border border)
            border.Background = (Brush)new BrushConverter().ConvertFromString(_samplesController.ModeAccentHex)!;

        if (FindName("FreezeBadge") is UIElement freeze)
            freeze.Visibility = isFrozen ? Visibility.Visible : Visibility.Collapsed;
    }

    public void SetCheckButtonsBusy(bool isSampleRun, bool isBusy)
    {
        if (isBusy)
            _samplesController.BeginCheck(isSampleRun);

        if (FindName("RunSamplesButton") is UIElement runBtn)
            runBtn.IsEnabled = !isBusy;

        if (FindName("SubmitCodeButton") is UIElement submitBtn)
            submitBtn.IsEnabled = !isBusy;

        if (FindName("CheckStatusText") is System.Windows.Controls.TextBlock status)
            status.Text = _samplesController.LastStatusText;
    }

    public void RenderSampleResults(string status, string message, IEnumerable<RoomTestCaseView> items)
    {
        _samplesController.ApplySampleResults(status, message, items);
        RefreshBottomLists();
    }

    public void RenderSubmitResults(string status, string message, IEnumerable<RoomTestCaseView> items)
    {
        _samplesController.ApplySubmitResults(status, message, items);
        RefreshBottomLists();
    }

    public void SetModeBoardOverlayVisible(bool isOpen, bool canClose = true)
    {
        _isBoardOverlayOpen = isOpen;
        _canCloseBoardOverlay = canClose;

        if (FindName("CodingWorkspace") is UIElement coding)
            coding.Visibility = isOpen ? Visibility.Collapsed : Visibility.Visible;

        if (FindName("ModeBoardOverlay") is UIElement overlay)
            overlay.Visibility = isOpen ? Visibility.Visible : Visibility.Collapsed;

        if (!isOpen)
            FocusMonacoEditor();
    }

    public bool TryCloseModeBoardOverlay()
    {
        if (!_isBoardOverlayOpen || !_canCloseBoardOverlay)
            return false;

        SetModeBoardOverlayVisible(false, canClose: true);
        return true;
    }

    private void RefreshBottomLists()
    {
        if (FindName("ResultsList") is System.Windows.Controls.ItemsControl results)
            results.ItemsSource = _samplesController.Results;

        if (FindName("FeedList") is System.Windows.Controls.ItemsControl feed)
            feed.ItemsSource = _samplesController.Feed;
    }

    private void FocusMonacoEditor()
    {
        if (FindName("MonacoWebView") is UIElement webView)
            webView.Focus();
    }
}