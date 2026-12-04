using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.User;
using StreamHub.Windows.UI.Controls;

namespace StreamHub.Windows.UI.Dialogs;

/// <summary>
/// WinUI 3 adaptation of Android's FolderSelectionDialog ("Organize in Folder")
/// triggered by Right-Click or Press-and-Hold on Hero My List.
/// </summary>
public sealed class FolderSelectionDialog : ContentDialog
{
    private static readonly Brush DialogBg = new SolidColorBrush(ColorHelper.FromArgb(255, 26, 27, 38));
    private static readonly Brush CardBg = new SolidColorBrush(ColorHelper.FromArgb(255, 19, 20, 30));
    private static readonly Brush CardBorder = new SolidColorBrush(ColorHelper.FromArgb(255, 38, 40, 56));
    private static readonly Brush SelectedBg = new SolidColorBrush(ColorHelper.FromArgb(255, 15, 43, 72));
    private static readonly Brush SelectedBorder = new SolidColorBrush(ColorHelper.FromArgb(140, 56, 189, 248));
    private static readonly Brush SkyAccentBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 56, 189, 248));
    private static readonly Brush SkyBadgeBg = new SolidColorBrush(ColorHelper.FromArgb(42, 56, 189, 248));
    private static readonly Brush MutedBrush = new SolidColorBrush(ColorHelper.FromArgb(170, 255, 255, 255));

    private readonly MediaItem _media;
    private readonly Action? _onSaved;
    private readonly StackPanel _folderListPanel = new() { Spacing = 8 };
    private readonly Button _createTriggerBtn;
    private readonly StackPanel _createFormPanel = new() { Spacing = 8, Visibility = Visibility.Collapsed };
    private readonly TextBox _newFolderInput;

    public string? SelectedFolder { get; private set; }

    public FolderSelectionDialog(MediaItem media, Action? onSaved = null)
    {
        _media = media;
        _onSaved = onSaved;

        RequestedTheme = ElementTheme.Dark;
        Background = DialogBg;
        BorderBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 46, 48, 66));
        CornerRadius = new CornerRadius(28);

        var isSaved = AppServices.Current.MyList.Contains(media.Id);
        var currentCol = AppServices.Current.MyList.GetCollection(media.Id);

        // Header Row (explicit 2-column width so X stays pinned top-right)
        var headerGrid = new Grid { Width = 360, ColumnSpacing = 10 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var leftHdr = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var iconBadge = new Border
        {
            Width = 38,
            Height = 38,
            CornerRadius = new CornerRadius(19),
            Background = SkyBadgeBg,
            Child = new FontIcon
            {
                Glyph = "\uE8F4",
                FontSize = 18,
                Foreground = SkyAccentBrush,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            }
        };
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock { Text = "Organize in Folder", FontSize = 16, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(Colors.White) });
        titles.Children.Add(new TextBlock { Text = "Select folder for My List", FontSize = 12, Foreground = MutedBrush });
        leftHdr.Children.Add(iconBadge);
        leftHdr.Children.Add(titles);

        var closeBtn = new Button
        {
            Content = "✕",
            Width = 30,
            Height = 30,
            Padding = new Thickness(0),
            CornerRadius = new CornerRadius(15),
            Background = new SolidColorBrush(ColorHelper.FromArgb(35, 255, 255, 255)),
            Foreground = new SolidColorBrush(Colors.White),
            BorderThickness = new Thickness(0),
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center
        };
        closeBtn.Click += (_, _) => Hide();
        Grid.SetColumn(leftHdr, 0);
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(leftHdr);
        headerGrid.Children.Add(closeBtn);
        Title = headerGrid;

        // Root Body
        var root = new StackPanel { Width = 360, Spacing = 14 };

        // Media Preview Snippet
        var previewCard = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10)
        };
        var previewGrid = new Grid { ColumnSpacing = 10 };
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        previewGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var thumbBorder = new Border
        {
            Width = 38,
            Height = 52,
            CornerRadius = new CornerRadius(8),
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 28, 30, 44))
        };
        var thumbImg = new Image { Stretch = Stretch.UniformToFill };
        ImageDiskCacheService.BindImage(thumbImg, !string.IsNullOrWhiteSpace(media.PosterUrl) ? media.PosterUrl : media.BannerUrl);
        thumbBorder.Child = thumbImg;
        Grid.SetColumn(thumbBorder, 0);

        var previewMeta = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
        previewMeta.Children.Add(new TextBlock
        {
            Text = media.Title,
            FontSize = 13.5,
            FontWeight = FontWeights.Bold,
            MaxLines = 1,
            TextTrimming = TextTrimming.CharacterEllipsis,
            Foreground = new SolidColorBrush(Colors.White)
        });
        previewMeta.Children.Add(new TextBlock
        {
            Text = isSaved ? $"Currently in: {currentCol}" : "Not yet saved to My List",
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = isSaved ? SkyAccentBrush : MutedBrush
        });
        Grid.SetColumn(previewMeta, 1);
        previewGrid.Children.Add(thumbBorder);
        previewGrid.Children.Add(previewMeta);
        previewCard.Child = previewGrid;
        root.Children.Add(previewCard);

        // Label
        root.Children.Add(new TextBlock
        {
            Text = "SELECT DESTINATION FOLDER",
            FontSize = 12,
            FontWeight = FontWeights.Bold,
            CharacterSpacing = 70,
            Foreground = MutedBrush
        });

        // Scrollable folder list
        PopulateFolderRows(isSaved, currentCol);
        var scroller = new ScrollViewer
        {
            MaxHeight = 230,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _folderListPanel
        };
        root.Children.Add(scroller);

        // Create New Folder trigger button
        _createTriggerBtn = new Button
        {
            HorizontalAlignment = HorizontalAlignment.Stretch,
            HorizontalContentAlignment = HorizontalAlignment.Left,
            CornerRadius = new CornerRadius(16),
            Background = CardBg,
            BorderBrush = CardBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(14, 11, 14, 11),
            Content = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 10,
                Children =
                {
                    new FontIcon { Glyph = "\uE8F4", FontSize = 16, Foreground = SkyAccentBrush },
                    new TextBlock { Text = "Create New Folder", FontSize = 13, FontWeight = FontWeights.SemiBold, Foreground = new SolidColorBrush(Colors.White) }
                }
            }
        };
        _createTriggerBtn.Click += (_, _) => ShowCreateForm(true);
        root.Children.Add(_createTriggerBtn);

        // Inline Create Form
        _newFolderInput = new TextBox
        {
            PlaceholderText = "Folder name (e.g. Top Picks)",
            CornerRadius = new CornerRadius(14),
            MaxLength = 40
        };
        _newFolderInput.KeyDown += (_, e) =>
        {
            if (e.Key == global::Windows.System.VirtualKey.Enter)
                CommitNewFolder();
        };

        var formBtns = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right };
        var cancelBtn = new Button
        {
            Content = "Cancel",
            CornerRadius = new CornerRadius(14),
            Background = new SolidColorBrush(Colors.Transparent),
            BorderThickness = new Thickness(0),
            Foreground = MutedBrush
        };
        cancelBtn.Click += (_, _) => ShowCreateForm(false);

        var saveNewBtn = new Button
        {
            Content = "Create & Save",
            CornerRadius = new CornerRadius(18),
            Background = new SolidColorBrush(ColorHelper.FromArgb(255, 2, 132, 199)),
            Foreground = new SolidColorBrush(Colors.White),
            FontWeight = FontWeights.Bold,
            Padding = new Thickness(16, 7, 16, 7),
            BorderThickness = new Thickness(0)
        };
        saveNewBtn.Click += (_, _) => CommitNewFolder();
        formBtns.Children.Add(cancelBtn);
        formBtns.Children.Add(saveNewBtn);

        _createFormPanel.Children.Add(_newFolderInput);
        _createFormPanel.Children.Add(formBtns);
        root.Children.Add(_createFormPanel);

        Content = root;
    }

    private void PopulateFolderRows(bool isSaved, string currentCol)
    {
        _folderListPanel.Children.Clear();
        IReadOnlyList<string> cols = AppServices.Current.MyList.GetAllCollections();
        foreach (var col in cols)
        {
            bool isSelected = isSaved && col.Equals(currentCol, StringComparison.OrdinalIgnoreCase);
            var rowBtn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(16),
                Background = isSelected ? SelectedBg : CardBg,
                BorderBrush = isSelected ? SelectedBorder : CardBorder,
                BorderThickness = new Thickness(1),
                Padding = new Thickness(14, 11, 14, 11)
            };

            var rowGrid = new Grid();
            var left = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, VerticalAlignment = VerticalAlignment.Center };
            left.Children.Add(new FontIcon
            {
                Glyph = "\uE8B7",
                FontSize = 16,
                Foreground = isSelected ? SkyAccentBrush : MutedBrush
            });
            left.Children.Add(new TextBlock
            {
                Text = col,
                FontSize = 13.5,
                FontWeight = isSelected ? FontWeights.Bold : FontWeights.Medium,
                Foreground = new SolidColorBrush(Colors.White)
            });
            rowGrid.Children.Add(left);

            if (isSelected)
            {
                rowGrid.Children.Add(new FontIcon
                {
                    Glyph = "\uE73E",
                    FontSize = 15,
                    Foreground = SkyAccentBrush,
                    HorizontalAlignment = HorizontalAlignment.Right,
                    VerticalAlignment = VerticalAlignment.Center
                });
            }

            rowBtn.Content = rowGrid;
            var targetCol = col;
            rowBtn.Click += (_, _) => SaveToFolder(targetCol);
            _folderListPanel.Children.Add(rowBtn);
        }
    }

    private void ShowCreateForm(bool show)
    {
        _createTriggerBtn.Visibility = show ? Visibility.Collapsed : Visibility.Visible;
        _createFormPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show)
        {
            _newFolderInput.Text = string.Empty;
            _newFolderInput.Focus(FocusState.Programmatic);
        }
    }

    private void CommitNewFolder()
    {
        var name = _newFolderInput.Text?.Trim();
        if (string.IsNullOrWhiteSpace(name)) return;
        if (name.Length > 40 || MyListService.IsReservedCollectionName(name))
        {
            _newFolderInput.PlaceholderText = "Choose a unique name (not a built-in tab)";
            _newFolderInput.Text = string.Empty;
            return;
        }
        SaveToFolder(name);
    }

    private void SaveToFolder(string folderName)
    {
        AppServices.Current.MyList.SetCollection(_media.Id, folderName);
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
        SelectedFolder = folderName;
        _onSaved?.Invoke();
        Hide();
    }

    public static async Task<string?> ShowAsync(MediaItem media, XamlRoot xamlRoot, Action? onSaved = null)
    {
        var dialog = new FolderSelectionDialog(media, onSaved);
        await DialogHostHelper.TryShowAsync(xamlRoot, dialog);
        return dialog.SelectedFolder;
    }
}
