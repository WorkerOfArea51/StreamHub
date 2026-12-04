using System;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage.Pickers;
using WinRT.Interop;
using StreamHub.Windows.Core;
using StreamHub.Windows.UI.Player.Sheets;

namespace StreamHub.Windows.UI.Player;

/// <summary>
/// Slim frosted desktop side drawer delegating individual tabs to modular UI/Player/Sheets/* builders.
/// </summary>
public sealed partial class PlayerSideDrawerControl : UserControl
{
    public string ActiveSection { get; private set; } = string.Empty;
    private bool _reverseSort;
    private string _filterQuery = string.Empty;
    private PlayerSessionController? _session;

    public event Action? CloseRequested;

    public PlayerSideDrawerControl()
    {
        InitializeComponent();
    }

    public void ShowSection(string section, PlayerSessionController session)
    {
        _session = session;
        ActiveSection = section;
        RenderSection();
    }

    public void ClearSection() => ActiveSection = string.Empty;

    public void RefreshIfOpen()
    {
        if (!string.IsNullOrEmpty(ActiveSection) && _session is not null) RenderSection();
    }

    private void RenderSection()
    {
        DrawerContentHost.Children.Clear();
        if (_session is null) return;
        PlaylistAndAudioSheets.BuildPlaylistView(
            DrawerContentHost, TitleText, SubtitleText, DrawerScroller,
            _session, _filterQuery, _reverseSort);
    }

    private void OnFilterTextChanged(object sender, TextChangedEventArgs e)
    {
        _filterQuery = FilterBox.Text?.Trim() ?? string.Empty;
        RenderSection();
    }

    private void OnSortToggleClicked(object sender, RoutedEventArgs e)
    {
        _reverseSort = !_reverseSort;
        SortBtn.Content = _reverseSort ? "REV" : "SORT";
        RenderSection();
    }

    private void OnCloseClick(object sender, RoutedEventArgs e) => CloseRequested?.Invoke();
}
