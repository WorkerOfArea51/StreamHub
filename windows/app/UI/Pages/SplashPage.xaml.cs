using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Navigation;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class SplashPage : Page
{
    public SplashPage()
    {
        InitializeComponent();
    }

    protected override void OnNavigatedTo(NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.Parameter is string initialStatus && !string.IsNullOrWhiteSpace(initialStatus))
        {
            StatusText.Text = initialStatus;
        }
    }

    public void SetStatus(string status)
    {
        if (string.IsNullOrWhiteSpace(status)) return;
        StatusText.Text = status;
    }
}
