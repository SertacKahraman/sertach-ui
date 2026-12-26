using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using System.Windows.Threading;
using SertachUI.Models;
using SertachUI.Services;
using static SertachUI.Widgets.WidgetVisualHelper;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Image = System.Windows.Controls.Image;
using Orientation = System.Windows.Controls.Orientation;
using Path = System.Windows.Shapes.Path;
using Point = System.Windows.Point;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace SertachUI.Widgets;

// 23. BetterMacWidgets-Style Album-Tinted Translucent Now Playing Card (330×158)
internal sealed class NowPlayingWidgetView : BaseWidgetView
{
    public override string WidgetId => "now-playing";
    public override bool NeedsSecondTick => true;

    private const string RewindSvg =
        "M11.6,1.8 C12.3,1.35 13.2,1.85 13.2,2.68 V13.32 C13.2,14.15 12.3,14.65 11.6,14.2 L2.5,8.88 C1.8,8.48 1.8,7.52 2.5,7.12 L11.6,1.8 Z " +
        "M22.8,1.8 C23.5,1.35 24.4,1.85 24.4,2.68 V13.32 C24.4,14.15 23.5,14.65 22.8,14.2 L13.7,8.88 C13.0,8.48 13.0,7.52 13.7,7.12 L22.8,1.8 Z";
    private const string ForwardSvg =
        "M3.2,1.8 C2.5,1.35 1.6,1.85 1.6,2.68 V13.32 C1.6,14.15 2.5,14.65 3.2,14.2 L12.3,8.88 C13.0,8.48 13.0,7.52 12.3,7.12 L3.2,1.8 Z " +
        "M14.4,1.8 C13.7,1.35 12.8,1.85 12.8,2.68 V13.32 C12.8,14.15 13.7,14.65 14.4,14.2 L23.5,8.88 C24.2,8.48 24.2,7.52 23.5,7.12 L14.4,1.8 Z";
    private const string PlaySvg =
        "M3.2,2.2 C3.2,1.15 4.35,0.5 5.25,1.05 L16.35,8.85 C17.1,9.38 17.1,10.62 16.35,11.15 L5.25,18.95 C4.35,19.5 3.2,18.85 3.2,17.8 Z";
    private const string PauseSvg =
        "M2.5,3.6 C2.5,2.44 3.44,1.5 4.6,1.5 H5.0 C6.16,1.5 7.1,2.44 7.1,3.6 V16.4 C7.1,17.56 6.16,18.5 5.0,18.5 H4.6 C3.44,18.5 2.5,17.56 2.5,16.4 Z " +
        "M10.9,3.6 C10.9,2.44 11.84,1.5 13.0,1.5 H13.4 C14.56,1.5 15.5,2.44 15.5,3.6 V16.4 C15.5,17.56 14.56,18.5 13.4,18.5 H13.0 C11.84,18.5 10.9,17.56 10.9,16.4 Z";

    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly RoundedCard _card;
    private readonly Grid _layerHost;
    private readonly Border _idleOverlay;
    private readonly TextBlock _idleText;
    private readonly Grid _activePane;
    private readonly Border _artAmbientWrap;
    private readonly Image _artAmbient;
    private readonly Border _artLeftWrap;
    private readonly ImageBrush _artLeftBrush;
    private readonly Grid _tintRight;
    private readonly Border _tintSheen;
    private readonly Border _tintDepth;
    private readonly Image _siteIconImg;
    private readonly Border _siteIconWrap;
    private readonly TextBlock _titleText;
    private readonly TextBlock _artistText;
    private readonly TextBlock _posText;
    private readonly TextBlock _remText;
    private readonly Grid _barTrack;
    private readonly Border _progressFill;
    private readonly Path _playPath;
    private readonly StackPanel _metaHeader;
    private readonly Grid _detailsCol;

    private MediaSessionDto _media = new();
    private double _livePos;
    private bool _hasArtwork;

    public NowPlayingWidgetView(ShellController controller, MediaSessionDto initial, byte[]? thumbBytes, byte[]? siteBytes, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;

        _layerHost = new Grid();

        // Layer 1A: Crisp aspect-ratio-aware artwork brush inside a clipped wrapper (zero overflow, silky right feather!)
        _artLeftBrush = new ImageBrush
        {
            Stretch = Stretch.UniformToFill,
            AlignmentX = AlignmentX.Center,
            AlignmentY = AlignmentY.Center,
        };
        _artLeftWrap = new Border
        {
            Width = 185,
            Height = 158,
            HorizontalAlignment = HorizontalAlignment.Left,
            ClipToBounds = true,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            Background = _artLeftBrush,
            OpacityMask = MakeAngleGradientColors(90,
                (0.0, Color.FromArgb(255, 0, 0, 0)),
                (0.48, Color.FromArgb(255, 0, 0, 0)),
                (0.72, Color.FromArgb(145, 0, 0, 0)),
                (0.90, Color.FromArgb(36, 0, 0, 0)),
                (1.0, Color.FromArgb(0, 0, 0, 0))),
        };
        RenderOptions.SetBitmapScalingMode(_artLeftWrap, BitmapScalingMode.HighQuality);
        _layerHost.Children.Add(_artLeftWrap);

        // Layer 1B: Blurred full-card artwork ambient bleed into right glass inside its own clipped wrapper
        var ambientBlur = Freeze(new BlurEffect { Radius = 32, RenderingBias = RenderingBias.Performance });
        _artAmbient = new Image
        {
            Stretch = Stretch.UniformToFill,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = new ScaleTransform(1.18, 1.18),
            Opacity = 0.40,
            Effect = ambientBlur,
            IsHitTestVisible = false,
        };
        RenderOptions.SetBitmapScalingMode(_artAmbient, BitmapScalingMode.HighQuality);
        _artAmbientWrap = new Border
        {
            Width = 330,
            Height = 158,
            ClipToBounds = true,
            IsHitTestVisible = false,
            Visibility = Visibility.Collapsed,
            OpacityMask = MakeAngleGradientColors(90,
                (0.0, Color.FromArgb(0, 0, 0, 0)),
                (0.26, Color.FromArgb(0, 0, 0, 0)),
                (0.50, Color.FromArgb(215, 0, 0, 0)),
                (0.78, Color.FromArgb(110, 0, 0, 0)),
                (1.0, Color.FromArgb(55, 0, 0, 0))),
            Child = _artAmbient,
        };
        _layerHost.Children.Add(_artAmbientWrap);

        // Layer 2: Right-side true luminous translucent Liquid Glass pane (diagonal sheen + depth)
        _tintSheen = new Border { IsHitTestVisible = false };
        _tintDepth = new Border { IsHitTestVisible = false };
        _tintRight = new Grid
        {
            IsHitTestVisible = false,
            Children = { _tintSheen, _tintDepth },
        };
        _layerHost.Children.Add(_tintRight);

        // Layer 3: Subtle inner specular bevel highlight inside rounded clip
        _layerHost.Children.Add(new Border
        {
            Margin = new Thickness(1),
            CornerRadius = new CornerRadius(25),
            BorderBrush = MakeAngleGradientColors(180,
                (0, Color.FromArgb(72, 255, 255, 255)),
                (0.24, Color.FromArgb(16, 255, 255, 255)),
                (0.84, Color.FromArgb(10, 255, 255, 255)),
                (1, Color.FromArgb(48, 255, 255, 255))),
            BorderThickness = new Thickness(0.9),
            IsHitTestVisible = false,
        });

        // Active Content
        _activePane = new Grid();
        _detailsCol = new Grid { Margin = new Thickness(126, 14, 16, 13) };
        _detailsCol.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        _detailsCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        _detailsCol.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        _metaHeader = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        _siteIconImg = new Image { Width = 20, Height = 20, Stretch = Stretch.Uniform };
        RenderOptions.SetBitmapScalingMode(_siteIconImg, BitmapScalingMode.HighQuality);
        _siteIconWrap = new Border
        {
            Width = 32,
            Height = 32,
            CornerRadius = new CornerRadius(10),
            Background = SolidAlpha(32, 255, 255, 255),
            BorderBrush = SolidAlpha(66, 255, 255, 255),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 10, 0),
            Child = _siteIconImg,
            Visibility = Visibility.Collapsed,
        };
        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, MaxWidth = 182 };
        _titleText = new TextBlock
        {
            FontFamily = DisplayFont,
            FontSize = 15.5,
            FontWeight = FontWeights.Bold,
            Foreground = Brushes.White,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        _artistText = new TextBlock
        {
            FontFamily = UiFont,
            FontSize = 11.8,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(224, 255, 255, 255),
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
        titleStack.Children.Add(_titleText);
        titleStack.Children.Add(_artistText);
        _metaHeader.Children.Add(_siteIconWrap);
        _metaHeader.Children.Add(titleStack);
        Grid.SetRow(_metaHeader, 0);
        _detailsCol.Children.Add(_metaHeader);

        // Progress Bar
        var prog = new Grid { Margin = new Thickness(0, 6, 0, 7) };
        prog.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 26 });
        prog.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        prog.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 32 });
        _posText = EnableTabularNums(new TextBlock { FontFamily = UiFont, FontSize = 9.8, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(224, 255, 255, 255), VerticalAlignment = VerticalAlignment.Center });
        _remText = EnableTabularNums(new TextBlock { FontFamily = UiFont, FontSize = 9.8, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(224, 255, 255, 255), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center });
        _barTrack = new Grid { Height = 5, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center };
        _barTrack.Children.Add(new Border { CornerRadius = new CornerRadius(2.5), Background = SolidAlpha(76, 255, 255, 255) });
        _progressFill = new Border { CornerRadius = new CornerRadius(2.5), Background = Brushes.White, HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
        _barTrack.Children.Add(_progressFill);
        _barTrack.SizeChanged += (_, _) => UpdateProgress();
        Grid.SetColumn(_posText, 0);
        Grid.SetColumn(_barTrack, 1);
        Grid.SetColumn(_remText, 2);
        prog.Children.Add(_posText);
        prog.Children.Add(_barTrack);
        prog.Children.Add(_remText);
        Grid.SetRow(prog, 1);
        _detailsCol.Children.Add(prog);

        // Feather-style Playback Controls (exact React SVG silhouettes)
        var ctrls = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        var prevBtn = CreatePlainButton(
            MakeControlSvg(RewindSvg, 20, 13),
            () => { if (!_isPreview) _ = _controller.MediaSession.SkipPreviousAsync(); },
            hoverBg: SolidAlpha(42, 255, 255, 255), radius: new CornerRadius(15), width: 30, height: 30);

        _playPath = MakeVectorPath(PlaySvg, Brushes.White);
        var playVb = new Viewbox { Width = 15, Height = 17, Stretch = Stretch.Uniform, Child = _playPath, IsHitTestVisible = false };
        var playBtn = CreatePlainButton(
            playVb,
            () => { if (!_isPreview) _ = _controller.MediaSession.TogglePlayPauseAsync(); },
            hoverBg: SolidAlpha(42, 255, 255, 255), radius: new CornerRadius(16), width: 32, height: 32);
        playBtn.Margin = new Thickness(18, 0, 18, 0);

        var nextBtn = CreatePlainButton(
            MakeControlSvg(ForwardSvg, 20, 13),
            () => { if (!_isPreview) _ = _controller.MediaSession.SkipNextAsync(); },
            hoverBg: SolidAlpha(42, 255, 255, 255), radius: new CornerRadius(15), width: 30, height: 30);

        ctrls.Children.Add(prevBtn);
        ctrls.Children.Add(playBtn);
        ctrls.Children.Add(nextBtn);
        Grid.SetRow(ctrls, 2);
        _detailsCol.Children.Add(ctrls);

        _activePane.Children.Add(_detailsCol);
        _layerHost.Children.Add(_activePane);

        // Idle State
        var idleStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        idleStack.Children.Add(new Border
        {
            Width = 44,
            Height = 44,
            CornerRadius = new CornerRadius(15),
            Background = SolidAlpha(36, 255, 255, 255),
            BorderBrush = SolidAlpha(66, 255, 255, 255),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = MakeFluentGlyph("\uE8D6", 18, SolidAlpha(224, 255, 255, 255)),
        });
        _idleText = new TextBlock
        {
            Text = Loc.T("widgets.nowPlayingEmpty"),
            FontFamily = UiFont,
            FontSize = 12,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(224, 255, 255, 255),
            Margin = new Thickness(0, 8, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        idleStack.Children.Add(_idleText);
        _idleOverlay = new Border { Child = idleStack };
        _layerHost.Children.Add(_idleOverlay);

        var rimBorder = MakeAngleGradientColors(135,
            (0, Color.FromArgb(165, 255, 255, 255)),
            (0.28, Color.FromArgb(56, 255, 255, 255)),
            (0.54, Color.FromArgb(22, 255, 255, 255)),
            (0.78, Color.FromArgb(62, 255, 255, 255)),
            (1, Color.FromArgb(142, 255, 255, 255)));

        _card = CreateCardShell(330, 158, MakeAngleGradientColors(138,
            (0, Color.FromArgb(61, 255, 255, 255)),
            (0.46, Color.FromArgb(26, 255, 255, 255)),
            (1, Color.FromArgb(77, 14, 18, 32))), rimBorder, 26, isTranslucent: true);
        _card.Child = _layerHost;
        Root = _card;

        OnMediaUpdated(initial, thumbBytes, siteBytes);
    }

    private static Viewbox MakeControlSvg(string data, double w, double h) => new()
    {
        Width = w,
        Height = h,
        Stretch = Stretch.Uniform,
        Child = MakeVectorPath(data, SolidAlpha(242, 255, 255, 255)),
        IsHitTestVisible = false,
    };

    public override void OnMediaUpdated(MediaSessionDto media, byte[]? thumbBytes, byte[]? siteIconBytes)
    {
        _media = media;
        _livePos = media.PositionSeconds;

        if (!media.HasMedia)
        {
            _activePane.Visibility = Visibility.Collapsed;
            _idleOverlay.Visibility = Visibility.Visible;
            _artLeftBrush.ImageSource = null;
            _artLeftWrap.Visibility = Visibility.Collapsed;
            _artAmbient.Source = null;
            _artAmbientWrap.Visibility = Visibility.Collapsed;
            _tintRight.OpacityMask = null;
            _tintSheen.Background = Brushes.Transparent;
            _tintDepth.Background = Brushes.Transparent;
            _card.Background = MakeAngleGradientColors(138,
                (0, Color.FromArgb(61, 255, 255, 255)),
                (0.46, Color.FromArgb(26, 255, 255, 255)),
                (1, Color.FromArgb(77, 14, 18, 32)));
            return;
        }

        _idleOverlay.Visibility = Visibility.Collapsed;
        _activePane.Visibility = Visibility.Visible;

        var (r, g, b) = ParseHexRgb(media.AccentHex);
        // Right-sized supersampled decoding (max display 224 DIP = 280px at 125% DPI; blurred ambient at 96px)
        var thumbBmp = DecodeBytesToBitmap(thumbBytes, 280) ?? DecodeDataUrlToBitmap(media.ThumbnailDataUrl, 280);
        var ambientBmp = DecodeBytesToBitmap(thumbBytes, 96) ?? DecodeDataUrlToBitmap(media.ThumbnailDataUrl, 96) ?? thumbBmp;
        var siteBmp = DecodeBytesToBitmap(siteIconBytes, 48) ?? DecodeDataUrlToBitmap(media.SiteIconDataUrl, 48);
        _hasArtwork = thumbBmp != null;

        if (_hasArtwork && thumbBmp != null)
        {
            double ratio = (double)thumbBmp.PixelWidth / Math.Max(1, thumbBmp.PixelHeight);
            _artLeftBrush.ImageSource = thumbBmp;
            if (ratio > 1.25)
            {
                // Landscape (e.g. 16:9 YouTube/Twitch): wider framing with smooth long feather
                _artLeftWrap.Width = 224;
                _artLeftBrush.AlignmentX = AlignmentX.Center;
                _artLeftBrush.AlignmentY = AlignmentY.Center;
                _artLeftWrap.OpacityMask = MakeAngleGradientColors(90,
                    (0.0, Color.FromArgb(255, 0, 0, 0)),
                    (0.46, Color.FromArgb(255, 0, 0, 0)),
                    (0.72, Color.FromArgb(135, 0, 0, 0)),
                    (0.90, Color.FromArgb(32, 0, 0, 0)),
                    (1.0, Color.FromArgb(0, 0, 0, 0)));
            }
            else if (ratio < 0.85)
            {
                // Portrait (vertical cover / Shorts): top-aligned so faces & subjects stay visible
                _artLeftWrap.Width = 170;
                _artLeftBrush.AlignmentX = AlignmentX.Center;
                _artLeftBrush.AlignmentY = AlignmentY.Top;
                _artLeftWrap.OpacityMask = MakeAngleGradientColors(90,
                    (0.0, Color.FromArgb(255, 0, 0, 0)),
                    (0.58, Color.FromArgb(255, 0, 0, 0)),
                    (0.82, Color.FromArgb(130, 0, 0, 0)),
                    (1.0, Color.FromArgb(0, 0, 0, 0)));
            }
            else
            {
                // Square (album cover / Spotify / Apple Music): full crisp left-anchored square
                _artLeftWrap.Width = 174;
                _artLeftBrush.AlignmentX = AlignmentX.Left;
                _artLeftBrush.AlignmentY = AlignmentY.Center;
                _artLeftWrap.OpacityMask = MakeAngleGradientColors(90,
                    (0.0, Color.FromArgb(255, 0, 0, 0)),
                    (0.62, Color.FromArgb(255, 0, 0, 0)),
                    (0.82, Color.FromArgb(135, 0, 0, 0)),
                    (1.0, Color.FromArgb(0, 0, 0, 0)));
            }
            _artLeftWrap.Visibility = Visibility.Visible;
            _artAmbient.Source = ambientBmp;
            _artAmbientWrap.Visibility = Visibility.Visible;
            _siteIconWrap.Visibility = Visibility.Collapsed;
            _metaHeader.HorizontalAlignment = HorizontalAlignment.Left;
            _detailsCol.Margin = new Thickness(126, 14, 16, 13);
            ((StackPanel)_metaHeader.Children[1]).MaxWidth = 182;

            // Keep card interior 100% transparent so desktop wallpaper shines cleanly through right glass
            _card.Background = Brushes.Transparent;
            _tintRight.OpacityMask = MakeAngleGradientColors(90,
                (0.0, Color.FromArgb(0, 0, 0, 0)),
                (0.26, Color.FromArgb(0, 0, 0, 0)),
                (0.48, Color.FromArgb(185, 0, 0, 0)),
                (0.62, Color.FromArgb(255, 0, 0, 0)),
                (1.0, Color.FromArgb(255, 0, 0, 0)));
            _tintSheen.Background = MakeAngleGradientColors(132,
                (0.0, Color.FromArgb(66, 255, 255, 255)),
                (0.35, Color.FromArgb(61, r, g, b)),
                (0.72, Color.FromArgb(87, r, g, b)),
                (1.0, Color.FromArgb(41, 255, 255, 255)));
            _tintDepth.Background = MakeAngleGradientColors(180,
                (0.0, Color.FromArgb(26, 12, 14, 22)),
                (0.52, Color.FromArgb(82, 10, 12, 20)),
                (1.0, Color.FromArgb(122, 8, 10, 18)));
        }
        else
        {
            _artLeftBrush.ImageSource = null;
            _artLeftWrap.Visibility = Visibility.Collapsed;
            _artAmbient.Source = null;
            _artAmbientWrap.Visibility = Visibility.Collapsed;
            _siteIconImg.Source = siteBmp;
            _siteIconWrap.Visibility = siteBmp != null ? Visibility.Visible : Visibility.Collapsed;
            _metaHeader.HorizontalAlignment = HorizontalAlignment.Center;
            _detailsCol.Margin = new Thickness(20, 14, 20, 13);
            ((StackPanel)_metaHeader.Children[1]).MaxWidth = 240;

            _card.Background = MakeAngleGradientColors(138,
                (0.0, Color.FromArgb(61, 255, 255, 255)),
                (0.46, Color.FromArgb(38, r, g, b)),
                (1.0, Color.FromArgb(77, 14, 18, 32)));
            _tintRight.OpacityMask = null;
            _tintSheen.Background = MakeAngleGradientColors(138,
                (0.0, Color.FromArgb(36, 255, 255, 255)),
                (0.45, Color.FromArgb(10, 255, 255, 255)),
                (1.0, Color.FromArgb(0, 255, 255, 255)));
            _tintDepth.Background = Brushes.Transparent;
        }

        _titleText.Text = media.Title;
        _artistText.Text = string.IsNullOrWhiteSpace(media.Artist) ? media.SourceApp : media.Artist;
        _playPath.Data = Geometry.Parse(media.IsPlaying ? PauseSvg : PlaySvg);
        UpdateProgress();
    }

    public override void TickClock(DateTime now)
    {
        if (!_media.HasMedia || !_media.IsPlaying || _media.DurationSeconds <= 1) return;
        _livePos = Math.Min(_media.DurationSeconds, _livePos + 1.0);
        UpdateProgress();
    }

    private void UpdateProgress()
    {
        double dur = _media.DurationSeconds;
        double trackW = _barTrack.ActualWidth > 10 ? _barTrack.ActualWidth : (_hasArtwork ? 116.0 : 218.0);
        if (dur > 1)
        {
            double frac = Math.Clamp(_livePos / dur, 0, 1);
            _posText.Text = FormatTime(_livePos);
            _remText.Text = $"-{FormatTime(Math.Max(0, dur - _livePos))}";
            _progressFill.Width = Math.Max(0, trackW * frac);
        }
        else
        {
            _posText.Text = "0:00";
            _remText.Text = "0:00";
            _progressFill.Width = 0;
        }
    }

    private static string FormatTime(double sec)
    {
        int s = Math.Max(0, (int)Math.Floor(sec));
        return $"{s / 60}:{s % 60:00}";
    }

    public override void OnLocaleOrSettingsUpdated() => _idleText.Text = Loc.T("widgets.nowPlayingEmpty");
}

// 24. Matte Photo Frame Widget (158×158)
internal sealed class PhotoFrameWidgetView : BaseWidgetView
{
    public override string WidgetId => "photo-frame";

    private readonly ShellController _controller;
    private readonly bool _isPreview;
    private readonly Image _photoImg;
    private readonly Border _bottomGrad;
    private readonly StackPanel _dots;
    private readonly Grid _hoverBar;
    private readonly StackPanel _navGroup;
    private readonly StackPanel _emptyState;
    private readonly TextBlock _emptyText;
    private TextBlock? _emptyPickLabel;
    private TextBlock? _emptyFolderLabel;
    private readonly List<(System.Windows.Controls.Button Btn, string Key)> _toolTipButtons = new();
    private readonly DispatcherTimer? _cycleTimer;
    private IReadOnlyList<BitmapSource> _photos = Array.Empty<BitmapSource>();
    private int _index;

    public PhotoFrameWidgetView(ShellController controller, IReadOnlyList<BitmapSource> initial, bool isPreview)
    {
        _controller = controller;
        _isPreview = isPreview;

        var layer = new Grid();

        _photoImg = new Image { Stretch = Stretch.UniformToFill, Visibility = Visibility.Collapsed };
        RenderOptions.SetBitmapScalingMode(_photoImg, BitmapScalingMode.HighQuality);
        layer.Children.Add(_photoImg);

        _bottomGrad = new Border
        {
            Height = 56,
            VerticalAlignment = VerticalAlignment.Bottom,
            Background = MakeAngleGradientColors(180, (0, Color.FromArgb(0, 0, 0, 0)), (1, Color.FromArgb(190, 0, 0, 0))),
            Visibility = Visibility.Collapsed,
            IsHitTestVisible = false,
        };
        layer.Children.Add(_bottomGrad);

        _dots = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(0, 0, 0, 10),
            IsHitTestVisible = false,
        };
        layer.Children.Add(_dots);

        _hoverBar = new Grid
        {
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 8, 8),
            Opacity = 0,
        };
        _navGroup = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Left };
        if (!_isPreview)
        {
            var prevBtn = MakeRoundIcon("\uE76B", () => { if (_photos.Count > 1) { _index = (_index - 1 + _photos.Count) % _photos.Count; RenderPhoto(); } }, Loc.T("widgets.photoPrev"));
            _navGroup.Children.Add(prevBtn);
            _toolTipButtons.Add((prevBtn, "widgets.photoPrev"));
            var nx = MakeRoundIcon("\uE76C", () => { if (_photos.Count > 1) { _index = (_index + 1) % _photos.Count; RenderPhoto(); } }, Loc.T("widgets.photoNext"));
            nx.Margin = new Thickness(4, 0, 0, 0);
            _navGroup.Children.Add(nx);
            _toolTipButtons.Add((nx, "widgets.photoNext"));
            _hoverBar.Children.Add(_navGroup);

            var acts = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
            var pBtn = MakeRoundIcon("\uE91B", () => _controller.PickWidgetPhotos(), Loc.T("widgets.photoPickBtn"));
            acts.Children.Add(pBtn);
            _toolTipButtons.Add((pBtn, "widgets.photoPickBtn"));
            var fBtn = MakeRoundIcon("\uE8B7", () => _controller.PickWidgetPhotoFolder(), Loc.T("widgets.photoFolderBtn"));
            fBtn.Margin = new Thickness(4, 0, 4, 0);
            acts.Children.Add(fBtn);
            _toolTipButtons.Add((fBtn, "widgets.photoFolderBtn"));
            var cBtn = MakeRoundIcon("\uE74D", () => _controller.ClearWidgetPhotos(), Loc.T("widgets.photoClearBtn"), SolidAlpha(220, 244, 63, 94));
            acts.Children.Add(cBtn);
            _toolTipButtons.Add((cBtn, "widgets.photoClearBtn"));
            _hoverBar.Children.Add(acts);
        }
        layer.Children.Add(_hoverBar);

        // Empty State
        _emptyState = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12) };
        var emCv = new Canvas { Width = 42, Height = 42, Margin = new Thickness(0, 0, 0, 6) };
        emCv.Children.Add(new Border
        {
            Width = 36, Height = 32, CornerRadius = new CornerRadius(8),
            Background = Solid("#1E2028"), BorderBrush = SolidAlpha(36, 255, 255, 255), BorderThickness = new Thickness(1.2),
            Margin = new Thickness(3, 5, 0, 0),
        });
        var sun = new System.Windows.Shapes.Ellipse { Width = 6, Height = 6, Fill = Solid("#FF9F0A") };
        Canvas.SetLeft(sun, 10.5); Canvas.SetTop(sun, 11);
        emCv.Children.Add(sun);
        emCv.Children.Add(MakeVectorPath("M7,31 L15.5,21.5 L21.5,27.7 L26,23.2 L35,31 Z", SolidAlpha(210, 255, 255, 255)));
        _emptyState.Children.Add(emCv);

        _emptyText = new TextBlock
        {
            Text = Loc.T("widgets.photoEmpty"),
            FontFamily = UiFont,
            FontSize = 10.8,
            FontWeight = FontWeights.Medium,
            Foreground = SolidAlpha(168, 255, 255, 255),
            TextWrapping = TextWrapping.Wrap,
            TextAlignment = TextAlignment.Center,
            Margin = new Thickness(0, 0, 0, 8),
        };
        _emptyState.Children.Add(_emptyText);

        if (!_isPreview)
        {
            var btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
            _emptyPickLabel = new TextBlock { Text = Loc.T("widgets.photoPickBtn"), FontFamily = UiFont, FontSize = 9.8, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(235, 255, 255, 255) };
            btns.Children.Add(CreatePlainButton(
                _emptyPickLabel,
                () => _controller.PickWidgetPhotos(),
                bg: Solid("#22252E"), hoverBg: Solid("#2D313D"), borderBrush: SolidAlpha(26, 255, 255, 255), borderThickness: 1,
                radius: new CornerRadius(11), padding: new Thickness(7.5, 4, 7.5, 4)));
            _emptyFolderLabel = new TextBlock { Text = Loc.T("widgets.photoFolderBtn"), FontFamily = UiFont, FontSize = 9.8, FontWeight = FontWeights.SemiBold, Foreground = SolidAlpha(235, 255, 255, 255) };
            var fPill = CreatePlainButton(
                _emptyFolderLabel,
                () => _controller.PickWidgetPhotoFolder(),
                bg: Solid("#22252E"), hoverBg: Solid("#2D313D"), borderBrush: SolidAlpha(26, 255, 255, 255), borderThickness: 1,
                radius: new CornerRadius(11), padding: new Thickness(7.5, 4, 7.5, 4));
            fPill.Margin = new Thickness(4, 0, 0, 0);
            btns.Children.Add(fPill);
            _emptyState.Children.Add(btns);
        }
        layer.Children.Add(_emptyState);

        var card = CreateCardShell(158, 158, MatteObsidianBrush, MatteObsidianBorder, 26);
        card.Child = layer;
        if (!_isPreview)
        {
            card.MouseEnter += (_, _) => { if (_photos.Count > 0) { _hoverBar.Opacity = 1; _dots.Opacity = 0; } };
            card.MouseLeave += (_, _) => { _hoverBar.Opacity = 0; _dots.Opacity = 1; };
            _cycleTimer = new DispatcherTimer(DispatcherPriority.Background, card.Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(12),
            };
            _cycleTimer.Tick += (_, _) =>
            {
                if (_controller.IsFullscreen) return;
                if (_photos.Count > 1) { _index = (_index + 1) % _photos.Count; RenderPhoto(); }
            };
        }

        Root = card;
        OnPhotosUpdated(initial);
    }

    private static System.Windows.Controls.Button MakeRoundIcon(string glyph, Action onClick, string? tip = null, System.Windows.Media.Brush? hoverBg = null) =>
        CreatePlainButton(MakeFluentGlyph(glyph, 9.5, Brushes.White), onClick,
            bg: Solid("#16171C"), hoverBg: hoverBg ?? Solid("#252730"),
            borderBrush: SolidAlpha(38, 255, 255, 255), borderThickness: 1,
            radius: new CornerRadius(12), width: 24, height: 24, toolTip: tip);

    public override void OnPhotosUpdated(IReadOnlyList<BitmapSource> photos)
    {
        _photos = photos;
        if (_index >= _photos.Count) _index = 0;
        RenderPhoto();
        if (_cycleTimer != null)
        {
            if (_photos.Count > 1) _cycleTimer.Start();
            else _cycleTimer.Stop();
        }
    }

    private void RenderPhoto()
    {
        bool has = _photos.Count > 0;
        _photoImg.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _bottomGrad.Visibility = has ? Visibility.Visible : Visibility.Collapsed;
        _dots.Visibility = (_photos.Count > 1) ? Visibility.Visible : Visibility.Collapsed;
        _navGroup.Visibility = (_photos.Count > 1) ? Visibility.Visible : Visibility.Collapsed;
        _emptyState.Visibility = has ? Visibility.Collapsed : Visibility.Visible;

        if (!has)
        {
            _photoImg.Source = null;
            _hoverBar.Opacity = 0;
            return;
        }

        int active = _index % _photos.Count;
        _photoImg.Source = _photos[active];
        _dots.Children.Clear();
        int dotCount = Math.Min(_photos.Count, 5);
        for (int i = 0; i < dotCount; i++)
        {
            bool cur = i == (active % dotCount);
            _dots.Children.Add(new Border
            {
                Width = cur ? 10 : 4,
                Height = 4,
                CornerRadius = new CornerRadius(2),
                Background = cur ? Brushes.White : SolidAlpha(115, 255, 255, 255),
                Margin = new Thickness(2, 0, 2, 0),
            });
        }
    }

    public override void OnLocaleOrSettingsUpdated()
    {
        _emptyText.Text = Loc.T("widgets.photoEmpty");
        if (_emptyPickLabel != null) _emptyPickLabel.Text = Loc.T("widgets.photoPickBtn");
        if (_emptyFolderLabel != null) _emptyFolderLabel.Text = Loc.T("widgets.photoFolderBtn");
        foreach (var (btn, key) in _toolTipButtons) btn.ToolTip = Loc.T(key);
    }
    public override void Dispose() => _cycleTimer?.Stop();
}
