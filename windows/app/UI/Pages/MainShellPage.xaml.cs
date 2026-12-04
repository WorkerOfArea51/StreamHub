using System;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;

namespace StreamHub.Windows.UI.Pages;

public sealed partial class MainShellPage : Page
{
    public static MainShellPage? ActiveInstance { get; private set; }
    public string ActiveSectionTag { get; private set; } = "home";
    public bool CanGoBackInShell => ContentFrame.CanGoBack;

    public MainShellPage()
    {
        InitializeComponent();
        ActiveInstance = this;
        NavigateSection("home");
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        if (e.NavigationMode == Microsoft.UI.Xaml.Navigation.NavigationMode.Back &&
            ContentFrame.Content is HomePage home)
        {
            home.RefreshOnShellReturn();
        }
    }

    public void NavigateSection(string sectionTag, object? parameter = null)
    {
        var pageType = ResolvePageType(sectionTag);
        ActiveSectionTag = NormalizeTag(sectionTag);

        if (ContentFrame.CurrentSourcePageType == pageType && parameter is null) return;
        ContentFrame.Navigate(pageType, parameter, new SuppressNavigationTransitionInfo());
        if (ActiveSectionTag == "home")
        {
            ContentFrame.BackStack.Clear();
        }
    }

    public void ResetShellOnLock()
    {
        ActiveSectionTag = "home";
        ContentFrame.BackStack.Clear();
        if (ContentFrame.CurrentSourcePageType != typeof(HomePage))
            ContentFrame.Navigate(typeof(HomePage), null, new SuppressNavigationTransitionInfo());
    }

    public void NavigateBack()
    {
        if (ContentFrame.CanGoBack)
        {
            ContentFrame.GoBack();
            ActiveSectionTag = ResolveTagFromPage(ContentFrame.CurrentSourcePageType);
            return;
        }
        NavigateSection("home");
    }

    private static Type ResolvePageType(string sectionTag) => sectionTag switch
    {
        "search" => typeof(SearchPage),
        "mylist" => typeof(MyListPage),
        "history" => typeof(HistoryPage),
        "downloads" => typeof(DownloadsPage),
        "profile" => typeof(ProfilePage),
        "devices" => typeof(LinkedDevicesPage),
        "myprofile" => typeof(MyProfilePage),
        "editprofile" => typeof(EditProfilePage),
        "notifications" => typeof(NotificationsPage),
        "storage" => typeof(StorageManagementPage),
        "about" => typeof(AboutPage),
        "settings" => typeof(SettingsPage),
        _ => typeof(HomePage)
    };

    private static string NormalizeTag(string sectionTag) => sectionTag switch
    {
        "search" or "mylist" or "history" or "downloads" or "profile" or "storage" or "about" or "settings" or "notifications" => sectionTag,
        "myprofile" or "editprofile" or "devices" => "profile",
        _ => "home"
    };

    private static string ResolveTagFromPage(Type? pageType)
    {
        if (pageType == typeof(SearchPage)) return "search";
        if (pageType == typeof(MyListPage)) return "mylist";
        if (pageType == typeof(HistoryPage)) return "history";
        if (pageType == typeof(DownloadsPage)) return "downloads";
        if (pageType == typeof(ProfilePage) || pageType == typeof(MyProfilePage) || pageType == typeof(EditProfilePage) || pageType == typeof(LinkedDevicesPage)) return "profile";
        if (pageType == typeof(StorageManagementPage)) return "storage";
        if (pageType == typeof(NotificationsPage)) return "notifications";
        if (pageType == typeof(AboutPage)) return "about";
        if (pageType == typeof(SettingsPage)) return "settings";
        return "home";
    }
}
