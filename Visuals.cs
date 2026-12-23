using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI.Text;

namespace ProjectNodeManager;

/// <summary>
/// 界面层唯一的「数据 → 画刷」映射点。所有画刷都取自 WinUI 主题资源，
/// 只在 UI 线程访问，模型与扫描线程不接触任何画刷。
/// </summary>
public static class Visuals
{
    private static Brush Res(string key)
    {
        if (Application.Current.Resources.TryGetValue(key, out var value) && value is Brush brush)
            return brush;
        return Application.Current.Resources["TextFillColorTertiaryBrush"] as Brush
               ?? new SolidColorBrush(Windows.UI.Color.FromArgb(255, 128, 128, 128));
    }

    public static Visibility Visible(bool value) => value ? Visibility.Visible : Visibility.Collapsed;
    public static Visibility Collapsed(bool value) => value ? Visibility.Collapsed : Visibility.Visible;

    /* ---------------- 状态色 ---------------- */

    public static Brush ToneBackground(NodeTone tone) => Res(tone switch
    {
        NodeTone.Done => "SystemFillColorSuccessBackgroundBrush",
        NodeTone.Active => "SystemFillColorAttentionBackgroundBrush",
        NodeTone.Warning => "SystemFillColorCautionBackgroundBrush",
        _ => "ControlFillColorDefaultBrush"
    });

    public static Brush ToneForeground(NodeTone tone) => Res(tone switch
    {
        NodeTone.Done => "SystemFillColorSuccessBrush",
        NodeTone.Active => "SystemFillColorAttentionBrush",
        NodeTone.Warning => "SystemFillColorCautionBrush",
        _ => "TextFillColorTertiaryBrush"
    });

    public static Brush StateBackground(ProjectState state) => Res(state switch
    {
        ProjectState.Done => "SystemFillColorSuccessBackgroundBrush",
        ProjectState.Active => "SystemFillColorAttentionBackgroundBrush",
        _ => "ControlFillColorDefaultBrush"
    });

    public static Brush StateForeground(ProjectState state) => Res(state switch
    {
        ProjectState.Done => "SystemFillColorSuccessBrush",
        ProjectState.Active => "SystemFillColorAttentionBrush",
        _ => "TextFillColorTertiaryBrush"
    });

    /* ---------------- 节点卡片 ---------------- */

    public static Brush CardBackground(bool selected) => Res(selected
        ? "SubtleFillColorSecondaryBrush"
        : "SubtleFillColorTransparentBrush");

    public static Brush CardBorder(bool selected) => Res(selected
        ? "AccentFillColorDefaultBrush"
        : "CardStrokeColorDefaultBrush");

    public static Thickness CardBorderThickness(bool selected) => new(selected ? 2 : 1);

    /* ---------------- 拖拽落点反馈 ---------------- */

    public static Brush DropBorder(bool over) => Res(over
        ? "AccentFillColorDefaultBrush"
        : "CardStrokeColorDefaultBrush");

    public static Brush DropBackground(bool over) => Res(over
        ? "SubtleFillColorSecondaryBrush"
        : "CardBackgroundFillColorDefaultBrush");

    /* ---------------- 目录树行 ---------------- */

    public static Brush RowBackground(bool selected) => Res(selected
        ? "SubtleFillColorSecondaryBrush"
        : "SubtleFillColorTransparentBrush");

    public static Brush RowForeground(bool selected, int level)
        => Res(selected || level == 0 ? "TextFillColorPrimaryBrush" : "TextFillColorSecondaryBrush");

    public static FontWeight RowWeight(bool selected, int level)
        => selected ? FontWeights.SemiBold : level == 0 ? FontWeights.SemiBold : FontWeights.Normal;

    public static string Chevron(bool expanded) => expanded ? "\uE70D" : "\uE76C";

    /* ---------------- 附件图标 ---------------- */

    public static Brush IconBackground(AttachmentIconKind kind) => Res(kind switch
    {
        AttachmentIconKind.Directory or AttachmentIconKind.Archive => "SystemFillColorCautionBackgroundBrush",
        AttachmentIconKind.Document or AttachmentIconKind.Image => "SystemFillColorAttentionBackgroundBrush",
        AttachmentIconKind.Pdf => "SystemFillColorCriticalBackgroundBrush",
        AttachmentIconKind.Spreadsheet => "SystemFillColorSuccessBackgroundBrush",
        _ => "ControlFillColorDefaultBrush"
    });

    public static Brush IconForeground(AttachmentIconKind kind) => Res(kind switch
    {
        AttachmentIconKind.Directory or AttachmentIconKind.Archive => "SystemFillColorCautionBrush",
        AttachmentIconKind.Document or AttachmentIconKind.Image => "SystemFillColorAttentionBrush",
        AttachmentIconKind.Pdf => "SystemFillColorCriticalBrush",
        AttachmentIconKind.Spreadsheet => "SystemFillColorSuccessBrush",
        _ => "TextFillColorSecondaryBrush"
    });
}
