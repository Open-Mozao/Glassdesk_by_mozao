using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using GlassDesk.Models;

namespace GlassDesk.Controls;

/// <summary>
/// Dock 上的单个图标。放大只走 ScaleTransform（原点 0.5,1，从托盘底部向上生长），禁止 LayoutTransform。
/// 阶段 8 起 RenderTransform 改成 TransformGroup = [ScaleTransform, TranslateTransform]：
/// 悬停放大只写 Scale，点击弹跳只写 Translate.Y，两条变换互不覆盖。
/// 倒影/光斑由 DockWindow 的反光层统一承载，控件本身只管图标。
/// </summary>
public partial class IconItem : UserControl
{
    public static readonly DependencyProperty IconProperty = DependencyProperty.Register(
        nameof(Icon),
        typeof(ImageSource),
        typeof(IconItem),
        new PropertyMetadata(null, OnIconChanged));

    private readonly ScaleTransform _scale = new(1, 1);
    private readonly TranslateTransform _bounce = new(0, 0);

    /// <summary>图标圆角半径（DIP）：由 DockSettings.IconCornerRadius 绑定，0–24，默认 12。</summary>
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(
        nameof(CornerRadius),
        typeof(double),
        typeof(IconItem),
        new PropertyMetadata(12.0));

    /// <summary>启动目标失效时置 true：显示一层灰色蒙版（不删条目、不改图标位图）。</summary>
    public static readonly DependencyProperty IsUnavailableProperty = DependencyProperty.Register(
        nameof(IsUnavailable),
        typeof(bool),
        typeof(IconItem),
        new PropertyMetadata(false));

    public IconItem()
    {
        InitializeComponent();

        // 顺序：先缩放、再位移。RenderTransformOrigin 对整组生效，原点仍在图标底部中心。
        // 位移会随当前缩放同比放大（悬停放大时弹跳略高），这是“图标整体一起弹”的预期效果。
        var transforms = new TransformGroup();
        transforms.Children.Add(_scale);
        transforms.Children.Add(_bounce);

        RenderTransform = transforms;
        RenderTransformOrigin = new Point(0.5, 1.0);

        Loaded += (_, _) =>
        {
            if (!Services.DebugFlags.Fps) return;
            Services.AppLog.Info($"icon mask: dip={ActualWidth:F1}x{ActualHeight:F1} corner={CornerRadius:F1} rect={MaskRect.Width:F1}x{MaskRect.Height:F1} radius={MaskRect.RadiusX:F1}");
        };
    }

    /// <summary>
    /// 圆角半径。遮罩用 OpacityMask + VisualBrush（Visual 是带 RadiusX/RadiusY 的 Rectangle，
    /// 宽高绑 ActualWidth/ActualHeight），不用 RectangleGeometry Clip —— 后者要精确 Rect，
    /// 图标尺寸/缩放变化时容易错位。
    /// 放大走控件本体的 ScaleTransform，遮罩在基础坐标系里定义，圆角会随 scale 同比放大。
    /// </summary>
    public double CornerRadius
    {
        get => (double)GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public ImageSource? Icon
    {
        get => (ImageSource?)GetValue(IconProperty);
        set => SetValue(IconProperty, value);
    }

    /// <summary>启动目标失效（图标变灰，仍可点击重试）。</summary>
    public bool IsUnavailable
    {
        get => (bool)GetValue(IsUnavailableProperty);
        set => SetValue(IsUnavailableProperty, value);
    }

    /// <summary>对应的数据项；点击启动时用它取路径。</summary>
    public AppItem? Item { get; set; }

    /// <summary>每帧改写的放大变换（原点为图标底部中心）。</summary>
    public ScaleTransform ScaleTransform => _scale;

    /// <summary>点击弹跳专用的 Y 轴位移（与 ScaleTransform 完全隔离）。</summary>
    public TranslateTransform BounceTransform => _bounce;

    /// <summary>图标位图变换（倒影预计算从这里取源）。</summary>
    public ImageSource? IconSource => IconImage.Source;

    /// <summary>Q 弹动画总时长（毫秒）：0 → 100 → 200 → 300。</summary>
    public const double JumpDurationMs = 300;

    /// <summary>
    /// 播放一次点击弹跳（Q 弹）：
    ///   0ms   Y = 0
    ///   100ms Y = -height   （BackEase EaseOut：冲到 -height 附近再轻微过冲）
    ///   200ms Y = +0.3*height（向下过冲）
    ///   300ms Y = 0         （BackEase EaseOut：回弹时再轻微反向）
    /// 连续点击由 DockWindow 先 CancelJump 再调用，保证 Y 轴永远从 0 起跳、不叠加 KeyFrame。
    /// FillBehavior.Stop：动画结束后回到基值 0，没有残留偏移。
    /// </summary>
    public void PlayJump(double height)
    {
        CancelJump();

        if (height <= 0 || !IsLoaded)
        {
            Services.ClickTrace.Log($"BOUNCE_SKIP icon={Item?.DisplayName ?? "?"} height={height:F1} loaded={IsLoaded}");
            return;
        }

        var animation = new DoubleAnimationUsingKeyFrames
        {
            Duration = TimeSpan.FromMilliseconds(JumpDurationMs),
            FillBehavior = FillBehavior.Stop
        };

        animation.KeyFrames.Add(new EasingDoubleKeyFrame(0, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(
            -height,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(100)),
            new BackEase { Amplitude = 0.35, EasingMode = EasingMode.EaseOut }));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(
            height * 0.3,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(200)),
            new CubicEase { EasingMode = EasingMode.EaseInOut }));
        animation.KeyFrames.Add(new EasingDoubleKeyFrame(
            0,
            KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(300)),
            new BackEase { Amplitude = 0.2, EasingMode = EasingMode.EaseOut }));

        _bounce.BeginAnimation(TranslateTransform.YProperty, animation);
        Services.ClickTrace.Log($"BOUNCE_START icon={Item?.DisplayName ?? "?"} height={height:F1} duration={JumpDurationMs}ms");
    }

    /// <summary>取消弹跳并把 Y 归零（连续点击 / 列表重建时调用）。</summary>
    public void CancelJump()
    {
        var hadAnimation = _bounce.HasAnimatedProperties || Math.Abs(_bounce.Y) > 0.01;
        _bounce.BeginAnimation(TranslateTransform.YProperty, null);
        _bounce.Y = 0;
        if (hadAnimation)
            Services.ClickTrace.Log($"BOUNCE_CANCEL icon={Item?.DisplayName ?? "?"}");
    }

    /// <summary>缓存开关：命中开启 BitmapCache（RenderAtScale 按放大上限，避免放大后糊）。</summary>
    public void SetCached(bool cached)
    {
        CacheMode = cached ? new BitmapCache { RenderAtScale = 2.0, EnableClearType = false } : null;
    }

    /// <summary>动画期间降采样质量，静止后恢复。</summary>
    public void SetFastScaling(bool fast)
        => RenderOptions.SetBitmapScalingMode(IconImage, fast ? BitmapScalingMode.LowQuality : BitmapScalingMode.HighQuality);

    private static void OnIconChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is IconItem item)
            item.IconChanged?.Invoke(item, e.NewValue as ImageSource);
    }

    /// <summary>图标位图就绪（异步取图标完成）时通知 DockWindow 重算反光。</summary>
    public event Action<IconItem, ImageSource?>? IconChanged;
}
