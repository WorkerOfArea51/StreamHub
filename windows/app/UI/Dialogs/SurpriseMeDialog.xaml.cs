using System;
using System.Collections.Generic;
using System.Linq;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using StreamHub.Windows.Core;
using StreamHub.Windows.Core.Models;
using StreamHub.Windows.Data.Catalog;
using StreamHub.Windows.Data.User;

namespace StreamHub.Windows.UI.Dialogs;

public sealed partial class SurpriseMeDialog : ContentDialog
{
    private const int TotalSpinSteps = 14;

    private readonly IReadOnlyList<MediaItem> _catalog;
    private readonly Random _rng = new();
    private readonly DispatcherQueueTimer _spinTimer;
    private readonly DispatcherQueueTimer _diceAnimTimer;
    private List<MediaItem> _pool = new();
    private string _scope = "ALL";
    private int _spinStep;
    private double _diceAngle;

    public MediaItem? CurrentPick { get; private set; }
    public event Action<MediaItem>? PlayChosen;
    public event Action<MediaItem>? DetailsChosen;

    private static readonly Brush ActiveScopeBg = new SolidColorBrush(ColorHelper.FromArgb(56, 255, 152, 0));
    private static readonly Brush ActiveScopeBorder = new SolidColorBrush(ColorHelper.FromArgb(120, 255, 152, 0));
    private static readonly Brush ActiveScopeFg = new SolidColorBrush(ColorHelper.FromArgb(255, 255, 152, 0));
    private static readonly Brush InactiveScopeBg = new SolidColorBrush(ColorHelper.FromArgb(255, 33, 32, 46));
    private static readonly Brush InactiveScopeBorder = new SolidColorBrush(ColorHelper.FromArgb(18, 255, 255, 255));
    private static readonly Brush InactiveScopeFg = new SolidColorBrush(ColorHelper.FromArgb(255, 181, 180, 196));
    private static readonly Brush GoldFavBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 245, 158, 11));
    private static readonly Brush DefaultFavBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 181, 180, 196));
    private static readonly Brush GenreBgBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 38, 37, 53));
    private static readonly Brush GenreFgBrush = new SolidColorBrush(ColorHelper.FromArgb(255, 196, 195, 212));

    public SurpriseMeDialog(IReadOnlyList<MediaItem> catalog, string initialCategory = "ALL")
    {
        InitializeComponent();
        _catalog = catalog;
        _scope = initialCategory is "ANIME" or "MOVIE" or "SERIES" ? initialCategory : "ALL";

        _spinTimer = DispatcherQueue.CreateTimer();
        _spinTimer.Tick += OnSpinTick;

        _diceAnimTimer = DispatcherQueue.CreateTimer();
        _diceAnimTimer.Interval = TimeSpan.FromMilliseconds(28);
        _diceAnimTimer.Tick += (_, _) =>
        {
            _diceAngle = (_diceAngle + 15) % 360;
            ChamberDiceRotate.Angle = _diceAngle;
        };

        Closed += (_, _) =>
        {
            _spinTimer.Stop();
            _diceAnimTimer.Stop();
        };

        UpdateScopeStyles();
        StartSpin();
    }

    private List<MediaItem> GetFilteredPool() => _scope switch
    {
        "TOP_RATED" => _catalog.Where(i => HomeShelvesCalculator.ParseRating(i.Rating) >= 8.0).ToList(),
        "ALL" => _catalog.ToList(),
        _ => _catalog.Where(i => i.MatchesCategory(_scope)).ToList()
    };

    private void StartSpin()
    {
        _pool = GetFilteredPool();
        if (_pool.Count == 0)
        {
            _spinTimer.Stop();
            _diceAnimTimer.Stop();
            CurrentPick = null;
            HeaderTitleText.Text = "Your Surprise Pick";
            HeaderSubText.Text = "0 titles matched";
            EmptyPoolTitle.Text = "No titles match this category";
            EmptyPoolPanel.Visibility = Visibility.Visible;
            SpinnerChamberPanel.Visibility = Visibility.Collapsed;
            WinnerRevealPanel.Visibility = Visibility.Collapsed;
            SecondaryActionsRow.Visibility = Visibility.Collapsed;
            PlayNowBtn.IsEnabled = false;
            SpinAgainBtn.IsEnabled = false;
            return;
        }

        _spinStep = 0;
        EmptyPoolPanel.Visibility = Visibility.Collapsed;
        SpinnerChamberPanel.Visibility = Visibility.Visible;
        WinnerRevealPanel.Visibility = Visibility.Collapsed;
        SecondaryActionsRow.Visibility = Visibility.Collapsed;
        HeaderTitleText.Text = "Spinning Reel...";
        HeaderSubText.Text = $"Rolling through {_pool.Count} titles";
        SpinAgainBtn.IsEnabled = false;
        PlayNowBtn.IsEnabled = false;

        _diceAnimTimer.Start();
        ShowTickerCandidate();
        _spinTimer.Interval = TimeSpan.FromMilliseconds(50);
        _spinTimer.Start();
    }

    private void ShowTickerCandidate()
    {
        if (_pool.Count == 0) return;
        var item = _pool[_rng.Next(_pool.Count)];
        ShuffleTitleText.Text = item.Title;
        ShuffleCategoryText.Text = string.IsNullOrWhiteSpace(item.Category) ? "Reel Spinning" : item.Category;
    }

    private void OnSpinTick(DispatcherQueueTimer sender, object args)
    {
        _spinStep++;
        if (_spinStep < TotalSpinSteps)
        {
            ShowTickerCandidate();
            _spinTimer.Interval = TimeSpan.FromMilliseconds(50 + (_spinStep * _spinStep * 0.9));
            return;
        }

        _spinTimer.Stop();
        _diceAnimTimer.Stop();

        var winner = _pool[_rng.Next(_pool.Count)];
        if (_pool.Count > 1 && winner.Id == CurrentPick?.Id)
            winner = _pool[_rng.Next(_pool.Count)];

        CurrentPick = winner;
        BindWinner(winner);

        SpinnerChamberPanel.Visibility = Visibility.Collapsed;
        WinnerRevealPanel.Visibility = Visibility.Visible;
        SecondaryActionsRow.Visibility = Visibility.Visible;
        HeaderTitleText.Text = "Your Surprise Pick";
        HeaderSubText.Text = "Curated by StreamHub Roulette";
        SpinAgainBtn.IsEnabled = true;
        PlayNowBtn.IsEnabled = true;
    }

    private void BindWinner(MediaItem item)
    {
        WinnerTitleText.Text = item.Title;
        bool isMovie = item.Type.Equals("MOVIE", StringComparison.OrdinalIgnoreCase) ||
                       item.Category.Equals("MOVIE", StringComparison.OrdinalIgnoreCase);

        var metaParts = new List<string> { isMovie ? "Movie" : "Series" };
        if (!string.IsNullOrWhiteSpace(item.ReleaseYear)) metaParts.Add(item.ReleaseYear);
        if (!isMovie && item.Episodes.Count > 0) metaParts.Add($"{item.Episodes.Count} eps");
        WinnerMetaText.Text = string.Join(" • ", metaParts);

        WinnerSynopsisText.Text = item.Description;
        WinnerSynopsisText.Visibility = string.IsNullOrWhiteSpace(item.Description) ? Visibility.Collapsed : Visibility.Visible;

        if (!string.IsNullOrWhiteSpace(item.MediaInfo.Resolution))
        {
            WinnerResText.Text = item.MediaInfo.Resolution;
            WinnerResPill.Visibility = Visibility.Visible;
        }
        else WinnerResPill.Visibility = Visibility.Collapsed;

        if (!string.IsNullOrWhiteSpace(item.Rating))
        {
            WinnerRatingText.Text = $"★ {item.Rating}";
            WinnerRatingPill.Visibility = Visibility.Visible;
        }
        else WinnerRatingPill.Visibility = Visibility.Collapsed;

        WinnerGenresRow.Children.Clear();
        foreach (var g in item.Genres.Where(x => !string.IsNullOrWhiteSpace(x)).Take(3))
        {
            WinnerGenresRow.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = GenreBgBrush,
                Padding = new Thickness(9, 3, 9, 3),
                Child = new TextBlock { Text = g.Trim(), FontSize = 12, Foreground = GenreFgBrush }
            });
        }

        ImageDiskCacheService.BindImage(WinnerPosterImage, !string.IsNullOrWhiteSpace(item.PosterUrl) ? item.PosterUrl : item.BannerUrl);
        UpdateMyListButton();
    }

    private void UpdateMyListButton()
    {
        if (CurrentPick is null) return;
        var isFav = AppServices.Current.MyList.IsFavorite(CurrentPick.Id);
        MyListBtn.Content = isFav ? "♥ In Favorites" : "♡ Save to Favorites";
        MyListBtn.Foreground = isFav ? GoldFavBrush : DefaultFavBrush;
    }

    private void UpdateScopeStyles()
    {
        var buttons = new[] { ScopeAllBtn, ScopeAnimeBtn, ScopeMovieBtn, ScopeSeriesBtn, ScopeTopBtn };
        foreach (var btn in buttons)
        {
            var on = btn.Tag?.ToString() == _scope;
            btn.Background = on ? ActiveScopeBg : InactiveScopeBg;
            btn.BorderBrush = on ? ActiveScopeBorder : InactiveScopeBorder;
            btn.Foreground = on ? ActiveScopeFg : InactiveScopeFg;
            btn.FontWeight = on ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Medium;
        }
    }

    private void OnScopeClicked(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            _scope = tag;
            UpdateScopeStyles();
            StartSpin();
        }
    }

    private void OnResetToAllClicked(object sender, RoutedEventArgs e)
    {
        _scope = "ALL";
        UpdateScopeStyles();
        StartSpin();
    }

    private void OnSpinAgainClicked(object sender, RoutedEventArgs e) => StartSpin();

    private void OnToggleListClicked(object sender, RoutedEventArgs e)
    {
        if (CurrentPick is null) return;
        AppServices.Current.MyList.ToggleFavorite(CurrentPick.Id);
        UpdateMyListButton();
        _ = AppServices.Current.ProfileSync.PushSnapshotAsync();
    }

    private void OnPlayNowClicked(object sender, RoutedEventArgs e)
    {
        _spinTimer.Stop();
        _diceAnimTimer.Stop();
        var item = CurrentPick;
        Hide();
        if (item is not null) PlayChosen?.Invoke(item);
    }

    private void OnViewDetailsClicked(object sender, RoutedEventArgs e)
    {
        _spinTimer.Stop();
        _diceAnimTimer.Stop();
        var item = CurrentPick;
        Hide();
        if (item is not null) DetailsChosen?.Invoke(item);
    }

    private void OnCloseClicked(object sender, RoutedEventArgs e) => Hide();
}
