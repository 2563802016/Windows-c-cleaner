using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using WpfPath = System.Windows.Shapes.Path;

namespace CleanC {
public enum ManualCloseUninstallAction {
    ContinueWaiting,
    Abort,
    ScanNow
}

public sealed class UninstallWaitState {
    public volatile string Status = "正在启动原厂卸载程序，请在弹出的卸载窗口中完成操作…";
    public volatile bool AutoCompleted;
    public ManualCloseUninstallAction ManualAction = ManualCloseUninstallAction.ContinueWaiting;
}

public partial class MainWindowController {
    sealed class LeftoverKindBrushConverter : IValueConverter {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            var kind = value is LeftoverKind ? (LeftoverKind)value : LeftoverKind.File;
            string mode = parameter as string ?? "";
            if (mode == "bg") {
                if (kind == LeftoverKind.Category) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#E8F8F0"));
                if (kind == LeftoverKind.Directory) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FEF3C7"));
                if (kind == LeftoverKind.File) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#F2F2F7"));
                if (kind == LeftoverKind.RegistryKey) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#DBEAFE"));
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#EDE9FE"));
            }
            if (mode == "fg") {
                if (kind == LeftoverKind.Category) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#047857"));
                if (kind == LeftoverKind.Directory) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#B45309"));
                if (kind == LeftoverKind.File) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#4B5563"));
                if (kind == LeftoverKind.RegistryKey) return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#1D4ED8"));
                return new SolidColorBrush((Color)ColorConverter.ConvertFromString("#6D28D9"));
            }
            if (mode == "weight") {
                return kind == LeftoverKind.Category ? FontWeights.SemiBold : FontWeights.Normal;
            }
            if (mode == "tag") {
                if (kind == LeftoverKind.RegistryValue) return "ab";
                if (kind == LeftoverKind.RegistryKey) return "键";
                if (kind == LeftoverKind.Directory) return "目录";
                if (kind == LeftoverKind.File) return "文件";
                return "";
            }
            return null;
        }
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            throw new NotSupportedException();
        }
    }

    sealed class LeftoverGlyphConverter : IValueConverter {
        static readonly Geometry DiskGlyph = Parse("M3,6 A2,2 0 0 1 5,4 H19 A2,2 0 0 1 21,6 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z M3,14 H21 M16,17 H18");
        static readonly Geometry RegCatGlyph = Parse("M4,4 H10 V10 H4 Z M14,4 H20 V10 H14 Z M4,14 H10 V20 H4 Z M14,14 H20 V20 H14 Z");
        static readonly Geometry FolderGlyph = Parse("M3,6 A2,2 0 0 1 5,4 H10 L12,6 H19 A2,2 0 0 1 21,8 V18 A2,2 0 0 1 19,20 H5 A2,2 0 0 1 3,18 Z");
        static readonly Geometry FileGlyph = Parse("M14,2 H6 A2,2 0 0 0 4,4 V20 A2,2 0 0 0 6,22 H18 A2,2 0 0 0 20,20 V8 Z M14,2 V8 H20");
        static readonly Geometry KeyGlyph = Parse("M4,5 H10 L12,7 H20 V19 H4 Z M9,13 H15");

        static Geometry Parse(string d) {
            var g = Geometry.Parse(d);
            g.Freeze();
            return g;
        }

        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            var node = value as LeftoverNode;
            if (node == null) return FileGlyph;
            if (node.Kind == LeftoverKind.Category) {
                return node.Label != null && node.Label.StartsWith("注册表", StringComparison.Ordinal) ? RegCatGlyph : DiskGlyph;
            }
            if (node.Kind == LeftoverKind.Directory) return FolderGlyph;
            if (node.Kind == LeftoverKind.RegistryKey) return KeyGlyph;
            return FileGlyph;
        }
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            throw new NotSupportedException();
        }
    }

    sealed class LeftoverTextIconVisConverter : IValueConverter {
        public object Convert(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            var kind = value is LeftoverKind ? (LeftoverKind)value : LeftoverKind.File;
            bool wantText = (parameter as string) == "text";
            bool isValue = kind == LeftoverKind.RegistryValue;
            return (wantText ? isValue : !isValue) ? Visibility.Visible : Visibility.Collapsed;
        }
        public object ConvertBack(object value, Type targetType, object parameter, System.Globalization.CultureInfo culture) {
            throw new NotSupportedException();
        }
    }

    static void CountSelectedLeftovers(LeftoverNode node, ref int fsItems, ref long fsBytes, ref int regItems) {
        if (node == null || node.IsChecked == false) return;
        if (node.Kind == LeftoverKind.Category) {
            foreach (var child in node.Children) CountSelectedLeftovers(child, ref fsItems, ref fsBytes, ref regItems);
            return;
        }
        if (node.Kind == LeftoverKind.Directory) {
            if (node.IsChecked == true) {
                fsItems++;
                fsBytes += Math.Max(0, node.Bytes);
            } else if (node.IsChecked == null && node.Children.Count > 0) {
                foreach (var child in node.Children) CountSelectedLeftovers(child, ref fsItems, ref fsBytes, ref regItems);
            }
            return;
        }
        if (node.Kind == LeftoverKind.File) {
            if (node.IsChecked == true) {
                fsItems++;
                fsBytes += Math.Max(0, node.Bytes);
            }
            return;
        }
        if (node.Kind == LeftoverKind.RegistryKey || node.Kind == LeftoverKind.RegistryValue) {
            if (node.IsChecked == true) regItems++;
        }
    }

    static IEnumerable<LeftoverNode> WalkLeftoverNodes(IEnumerable<LeftoverNode> nodes) {
        foreach (var n in nodes) {
            yield return n;
            foreach (var child in WalkLeftoverNodes(n.Children)) yield return child;
        }
    }

    Style BuildLeftoverTreeItemStyle() {
        var style = new Style(typeof(TreeViewItem));
        style.Setters.Add(new Setter(TreeViewItem.IsExpandedProperty, new Binding("IsExpanded") { Mode = BindingMode.TwoWay }));
        style.Setters.Add(new Setter(Control.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(Control.BackgroundProperty, Brushes.Transparent));
        style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
        style.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty, HorizontalAlignment.Stretch));

        var tpl = new ControlTemplate(typeof(TreeViewItem));
        var stack = new FrameworkElementFactory(typeof(StackPanel));

        var rowBorder = new FrameworkElementFactory(typeof(Border));
        rowBorder.Name = "RowBg";
        rowBorder.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        rowBorder.SetValue(Border.CornerRadiusProperty, new CornerRadius(7));
        rowBorder.SetValue(Border.PaddingProperty, new Thickness(4, 3, 6, 3));
        rowBorder.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 1, 2, 1));

        var headerGrid = new FrameworkElementFactory(typeof(Grid));
        var colToggle = new FrameworkElementFactory(typeof(ColumnDefinition));
        colToggle.SetValue(ColumnDefinition.WidthProperty, new GridLength(20));
        var colContent = new FrameworkElementFactory(typeof(ColumnDefinition));
        colContent.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        headerGrid.AppendChild(colToggle);
        headerGrid.AppendChild(colContent);

        var expander = new FrameworkElementFactory(typeof(ToggleButton));
        expander.Name = "Expander";
        expander.SetValue(Grid.ColumnProperty, 0);
        expander.SetValue(ToggleButton.ClickModeProperty, ClickMode.Press);
        expander.SetValue(Control.FocusableProperty, false);
        expander.SetValue(FrameworkElement.WidthProperty, 18.0);
        expander.SetValue(FrameworkElement.HeightProperty, 18.0);
        expander.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        expander.SetValue(Control.CursorProperty, Cursors.Hand);
        expander.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsExpanded") { RelativeSource = RelativeSource.TemplatedParent });

        var expTpl = new ControlTemplate(typeof(ToggleButton));
        var expBorder = new FrameworkElementFactory(typeof(Border));
        expBorder.SetValue(Border.BackgroundProperty, Brushes.Transparent);
        var arrow = new FrameworkElementFactory(typeof(WpfPath));
        arrow.Name = "Arrow";
        arrow.SetValue(WpfPath.DataProperty, Geometry.Parse("M 0 0 L 4.5 4 L 0 8"));
        arrow.SetValue(WpfPath.StrokeProperty, Color("#8E8E93"));
        arrow.SetValue(WpfPath.StrokeThicknessProperty, 1.5);
        arrow.SetValue(WpfPath.StrokeStartLineCapProperty, PenLineCap.Round);
        arrow.SetValue(WpfPath.StrokeEndLineCapProperty, PenLineCap.Round);
        arrow.SetValue(WpfPath.StrokeLineJoinProperty, PenLineJoin.Round);
        arrow.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        arrow.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        expBorder.AppendChild(arrow);
        expTpl.VisualTree = expBorder;
        var expChecked = new Trigger { Property = ToggleButton.IsCheckedProperty, Value = true };
        expChecked.Setters.Add(new Setter(WpfPath.DataProperty, Geometry.Parse("M 0 2 L 4 6.5 L 8 2"), "Arrow"));
        expChecked.Setters.Add(new Setter(WpfPath.StrokeProperty, Color("#059669"), "Arrow"));
        expTpl.Triggers.Add(expChecked);
        expander.SetValue(Control.TemplateProperty, expTpl);

        var headerHost = new FrameworkElementFactory(typeof(ContentPresenter));
        headerHost.Name = "PART_Header";
        headerHost.SetValue(Grid.ColumnProperty, 1);
        headerHost.SetValue(ContentPresenter.ContentSourceProperty, "Header");
        headerHost.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch);
        headerHost.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        headerGrid.AppendChild(expander);
        headerGrid.AppendChild(headerHost);
        rowBorder.AppendChild(headerGrid);
        stack.AppendChild(rowBorder);

        var itemsHost = new FrameworkElementFactory(typeof(ItemsPresenter));
        itemsHost.Name = "ItemsHost";
        itemsHost.SetValue(FrameworkElement.MarginProperty, new Thickness(20, 0, 0, 0));
        stack.AppendChild(itemsHost);

        tpl.VisualTree = stack;

        var notExpanded = new Trigger { Property = TreeViewItem.IsExpandedProperty, Value = false };
        notExpanded.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Collapsed, "ItemsHost"));
        tpl.Triggers.Add(notExpanded);

        var noItems = new Trigger { Property = ItemsControl.HasItemsProperty, Value = false };
        noItems.Setters.Add(new Setter(UIElement.VisibilityProperty, Visibility.Hidden, "Expander"));
        tpl.Triggers.Add(noItems);

        var hover = new Trigger { Property = UIElement.IsMouseOverProperty, Value = true, SourceName = "RowBg" };
        hover.Setters.Add(new Setter(Border.BackgroundProperty, Color("#F5F5F7"), "RowBg"));
        tpl.Triggers.Add(hover);

        style.Setters.Add(new Setter(Control.TemplateProperty, tpl));
        return style;
    }

    HierarchicalDataTemplate BuildLeftoverNodeTemplate() {
        var visConv = (IValueConverter)Window.Resources["vis"];
        var kindConv = new LeftoverKindBrushConverter();
        var glyphConv = new LeftoverGlyphConverter();
        var iconVisConv = new LeftoverTextIconVisConverter();

        var grid = new FrameworkElementFactory(typeof(Grid));
        grid.SetValue(FrameworkElement.MinHeightProperty, 28.0);
        grid.SetBinding(FrameworkElement.ToolTipProperty, new Binding("ToolTipText"));

        var cCheck = new FrameworkElementFactory(typeof(ColumnDefinition)); cCheck.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var cIcon = new FrameworkElementFactory(typeof(ColumnDefinition)); cIcon.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var cLabel = new FrameworkElementFactory(typeof(ColumnDefinition)); cLabel.SetValue(ColumnDefinition.WidthProperty, new GridLength(1, GridUnitType.Star));
        var cReason = new FrameworkElementFactory(typeof(ColumnDefinition)); cReason.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var cSize = new FrameworkElementFactory(typeof(ColumnDefinition)); cSize.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        var cLoc = new FrameworkElementFactory(typeof(ColumnDefinition)); cLoc.SetValue(ColumnDefinition.WidthProperty, GridLength.Auto);
        grid.AppendChild(cCheck);
        grid.AppendChild(cIcon);
        grid.AppendChild(cLabel);
        grid.AppendChild(cReason);
        grid.AppendChild(cSize);
        grid.AppendChild(cLoc);

        var chk = new FrameworkElementFactory(typeof(CheckBox));
        chk.SetValue(Grid.ColumnProperty, 0);
        chk.SetValue(ToggleButton.IsThreeStateProperty, false);
        chk.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        chk.SetValue(FrameworkElement.MarginProperty, new Thickness(2, 0, 8, 0));
        chk.SetBinding(ToggleButton.IsCheckedProperty, new Binding("IsChecked") { Mode = BindingMode.TwoWay });
        grid.AppendChild(chk);

        var iconWrap = new FrameworkElementFactory(typeof(Border));
        iconWrap.SetValue(Grid.ColumnProperty, 1);
        iconWrap.SetValue(FrameworkElement.WidthProperty, 22.0);
        iconWrap.SetValue(FrameworkElement.HeightProperty, 22.0);
        iconWrap.SetValue(Border.CornerRadiusProperty, new CornerRadius(5.5));
        iconWrap.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        iconWrap.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        iconWrap.SetBinding(Border.BackgroundProperty, new Binding("Kind") { Converter = kindConv, ConverterParameter = "bg" });

        var iconGrid = new FrameworkElementFactory(typeof(Grid));
        var glyph = new FrameworkElementFactory(typeof(WpfPath));
        glyph.SetValue(FrameworkElement.WidthProperty, 12.5);
        glyph.SetValue(FrameworkElement.HeightProperty, 12.5);
        glyph.SetValue(WpfPath.StretchProperty, Stretch.Uniform);
        glyph.SetValue(WpfPath.StrokeThicknessProperty, 1.7);
        glyph.SetValue(WpfPath.StrokeStartLineCapProperty, PenLineCap.Round);
        glyph.SetValue(WpfPath.StrokeEndLineCapProperty, PenLineCap.Round);
        glyph.SetValue(WpfPath.StrokeLineJoinProperty, PenLineJoin.Round);
        glyph.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        glyph.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        glyph.SetBinding(WpfPath.DataProperty, new Binding { Converter = glyphConv });
        glyph.SetBinding(WpfPath.StrokeProperty, new Binding("Kind") { Converter = kindConv, ConverterParameter = "fg" });
        glyph.SetBinding(UIElement.VisibilityProperty, new Binding("Kind") { Converter = iconVisConv, ConverterParameter = "glyph" });

        var abText = new FrameworkElementFactory(typeof(TextBlock));
        abText.SetValue(TextBlock.TextProperty, "ab");
        abText.SetValue(TextBlock.FontSizeProperty, 10.0);
        abText.SetValue(TextBlock.FontWeightProperty, FontWeights.Bold);
        abText.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        abText.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        abText.SetBinding(TextBlock.ForegroundProperty, new Binding("Kind") { Converter = kindConv, ConverterParameter = "fg" });
        abText.SetBinding(UIElement.VisibilityProperty, new Binding("Kind") { Converter = iconVisConv, ConverterParameter = "text" });

        iconGrid.AppendChild(glyph);
        iconGrid.AppendChild(abText);
        iconWrap.AppendChild(iconGrid);
        grid.AppendChild(iconWrap);

        var label = new FrameworkElementFactory(typeof(TextBlock));
        label.SetValue(Grid.ColumnProperty, 2);
        label.SetValue(TextBlock.FontSizeProperty, 12.5);
        label.SetValue(TextBlock.ForegroundProperty, Color("#1D1D1F"));
        label.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 10, 0));
        label.SetBinding(TextBlock.TextProperty, new Binding("Label"));
        label.SetBinding(TextBlock.FontWeightProperty, new Binding("Kind") { Converter = kindConv, ConverterParameter = "weight" });
        grid.AppendChild(label);

        var reasonBadge = new FrameworkElementFactory(typeof(Border));
        reasonBadge.SetValue(Grid.ColumnProperty, 3);
        reasonBadge.SetValue(Border.BackgroundProperty, Color("#F2F2F7"));
        reasonBadge.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));
        reasonBadge.SetValue(Border.PaddingProperty, new Thickness(7, 2, 7, 2));
        reasonBadge.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        reasonBadge.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 8, 0));
        reasonBadge.SetBinding(UIElement.VisibilityProperty, new Binding("HasReason") { Converter = visConv });
        var reasonTxt = new FrameworkElementFactory(typeof(TextBlock));
        reasonTxt.SetValue(TextBlock.FontSizeProperty, 10.5);
        reasonTxt.SetValue(TextBlock.ForegroundProperty, Color("#61616B"));
        reasonTxt.SetBinding(TextBlock.TextProperty, new Binding("Reason"));
        reasonBadge.AppendChild(reasonTxt);
        grid.AppendChild(reasonBadge);

        var sizeTxt = new FrameworkElementFactory(typeof(TextBlock));
        sizeTxt.SetValue(Grid.ColumnProperty, 4);
        sizeTxt.SetValue(TextBlock.FontFamilyProperty, new FontFamily("Segoe UI"));
        sizeTxt.SetValue(TextBlock.FontSizeProperty, 12.0);
        sizeTxt.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        sizeTxt.SetValue(TextBlock.ForegroundProperty, Color("#3A3A3C"));
        sizeTxt.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        sizeTxt.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 0, 4, 0));
        sizeTxt.SetValue(FrameworkElement.MinWidthProperty, 64.0);
        sizeTxt.SetValue(TextBlock.TextAlignmentProperty, TextAlignment.Right);
        sizeTxt.SetBinding(TextBlock.TextProperty, new Binding("DisplaySize"));
        sizeTxt.SetBinding(UIElement.VisibilityProperty, new Binding("HasSize") { Converter = visConv });
        grid.AppendChild(sizeTxt);

        var locBtn = new FrameworkElementFactory(typeof(Button));
        locBtn.SetValue(Grid.ColumnProperty, 5);
        locBtn.SetValue(FrameworkElement.StyleProperty, Window.Resources["FolderBtn"]);
        locBtn.SetValue(FrameworkElement.MarginProperty, new Thickness(4, 0, 0, 0));
        locBtn.SetBinding(Button.CommandParameterProperty, new Binding("Path"));
        locBtn.SetBinding(UIElement.VisibilityProperty, new Binding("CanLocate") { Converter = visConv });
        grid.AppendChild(locBtn);

        return new HierarchicalDataTemplate {
            ItemsSource = new Binding("Children"),
            VisualTree = grid
        };
    }

    public Window BuildLeftoverDialog(LeftoverScanResult scanResult, out Action refreshSummary, bool unverified = false) {
        string appName = scanResult.Context != null ? scanResult.Context.AppName : "软件";
        if (unverified) foreach (var category in scanResult.Roots) category.IsChecked = false;
        string title = (unverified ? "核对可能的残留 · " : "发现残留痕迹 · ") + appName;
        double w = Window != null && Window.ActualWidth > 100 ? Math.Min(820, Window.ActualWidth - 48) : 780;
        double h = Window != null && Window.ActualHeight > 100 ? Math.Min(580, Window.ActualHeight - 36) : 540;
        var dialog = CreateSheet(title, w, h, true);
        dialog.MinWidth = 560;
        dialog.MinHeight = 380;

        var root = new DockPanel { Margin = new Thickness(20, 16, 20, 18) };

        // Top summary banner
        var topStack = new StackPanel();
        DockPanel.SetDock(topStack, Dock.Top);
        root.Children.Add(topStack);

        var banner = new Border {
            Background = Color("#FFF6E5"),
            BorderBrush = Color("#F4D9AE"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(14, 11, 14, 11)
        };
        var bannerStack = new StackPanel();
        var parts = new List<string>();
        if (scanResult.FileSystemTopCount > 0) {
            parts.Add("文件系统 " + scanResult.FileSystemTopCount + " 处（" + Entry.Format(scanResult.TotalBytes) + "）");
        }
        if (scanResult.RegistryCount > 0) {
            parts.Add("注册表 " + scanResult.RegistryCount + " 项");
        }
        bannerStack.Children.Add(new TextBlock {
            Text = appName + (unverified ? " · 可能的残留：" : " 卸载后仍发现残留：") + string.Join("，", parts),
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#92400E"),
            TextWrapping = TextWrapping.Wrap
        });
        bannerStack.Children.Add(new TextBlock {
            Text = unverified
                ? "CleanC 尚未确认卸载完成，以下项目默认不勾选。请核对安装文件、存档和个人数据，只勾选确定要删除的项目。"
                : "以下残留项已默认勾选，点「删除所选」将直接永久删除，或点「放弃」保留全部项目。可展开目录核对或取消不想删的项。",
            FontSize = 12,
            Foreground = Color("#78350F"),
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 4, 0, 0),
            LineHeight = 18
        });
        banner.Child = bannerStack;
        topStack.Children.Add(banner);

        // Quick toolbar above tree
        var toolbar = new DockPanel { Margin = new Thickness(0, 12, 0, 10) };
        topStack.Children.Add(toolbar);

        var expandBtn = new Button {
            Content = "全部展开",
            Style = (Style)Window.Resources["MiniBtn"],
            Height = 28,
            Padding = new Thickness(11, 0, 11, 0),
            Margin = new Thickness(8, 0, 0, 0)
        };
        var uncheckAllBtn = new Button {
            Content = "取消全选",
            Style = (Style)Window.Resources["MiniBtn"],
            Height = 28,
            Padding = new Thickness(11, 0, 11, 0),
            Margin = new Thickness(8, 0, 0, 0)
        };
        var checkAllBtn = new Button {
            Content = "全选",
            Style = (Style)Window.Resources["SoftGreenBtn"],
            Height = 28,
            Padding = new Thickness(11, 0, 11, 0),
            Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(expandBtn, Dock.Right); toolbar.Children.Add(expandBtn);
        DockPanel.SetDock(uncheckAllBtn, Dock.Right); toolbar.Children.Add(uncheckAllBtn);
        DockPanel.SetDock(checkAllBtn, Dock.Right); toolbar.Children.Add(checkAllBtn);

        var summaryText = new TextBlock {
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 12.5,
            FontWeight = FontWeights.Medium,
            Foreground = Color("#3A3A3C")
        };
        toolbar.Children.Add(summaryText);

        // Footer buttons ("放弃" vs "删除所选")
        var footer = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(footer, Dock.Bottom);
        root.Children.Add(footer);

        var deleteBtn = new Button {
            Name = "DeleteLeftoversBtn",
            Content = "删除所选",
            Style = (Style)Window.Resources["DangerBtn"],
            Height = 34,
            Padding = new Thickness(20, 0, 20, 0),
            Margin = new Thickness(10, 0, 0, 0),
            IsDefault = !unverified
        };
        var skipBtn = new Button {
            Name = "SkipLeftoversBtn",
            Content = "放弃",
            Height = 34,
            Padding = new Thickness(20, 0, 20, 0)
        };
        DockPanel.SetDock(deleteBtn, Dock.Right); footer.Children.Add(deleteBtn);
        DockPanel.SetDock(skipBtn, Dock.Right); footer.Children.Add(skipBtn);

        footer.Children.Add(new TextBlock {
            Text = "确认后将永久删除所选残留，被占用或无权限项会自动跳过。",
            VerticalAlignment = VerticalAlignment.Center,
            FontSize = 11.5,
            Foreground = Color("#86868B"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });

        // Main TreeView container
        var treeWrap = new Border {
            Background = Color("#FFFFFF"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(6)
        };
        var tree = new TreeView {
            Name = "LeftoverTree",
            ItemsSource = scanResult.Roots,
            ItemTemplate = BuildLeftoverNodeTemplate(),
            ItemContainerStyle = BuildLeftoverTreeItemStyle(),
            BorderThickness = new Thickness(0),
            Background = Brushes.Transparent,
            FocusVisualStyle = null
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(tree, ScrollBarVisibility.Disabled);
        tree.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(SheetAction));
        treeWrap.Child = tree;
        root.Children.Add(treeWrap);

        Action updateSummary = () => {
            int fsCount = 0;
            long fsBytes = 0;
            int regCount = 0;
            foreach (var r in scanResult.Roots) {
                CountSelectedLeftovers(r, ref fsCount, ref fsBytes, ref regCount);
            }
            int total = fsCount + regCount;
            if (total == 0) {
                summaryText.Text = "当前未勾选任何残留项";
                deleteBtn.Content = "删除所选";
                deleteBtn.IsEnabled = false;
            } else {
                var detail = new List<string>();
                if (fsCount > 0) detail.Add("文件/目录 " + fsCount + " 项（" + Entry.Format(fsBytes) + "）");
                if (regCount > 0) detail.Add("注册表 " + regCount + " 项");
                summaryText.Text = "已选 " + string.Join(" · ", detail);
                deleteBtn.Content = "删除所选 (" + total + ")";
                deleteBtn.IsEnabled = true;
            }
            bool anyExpandable = WalkLeftoverNodes(scanResult.Roots).Any(n => !n.IsCategory && n.Children.Count > 0);
            expandBtn.Visibility = anyExpandable ? Visibility.Visible : Visibility.Collapsed;
            if (anyExpandable) {
                bool allOpen = WalkLeftoverNodes(scanResult.Roots).Where(n => n.Children.Count > 0).All(n => n.IsExpanded);
                expandBtn.Content = allOpen ? "全部收起" : "全部展开";
            }
        };

        PropertyChangedEventHandler onNodeChanged = (s, e) => {
            if (e.PropertyName == "IsChecked" || e.PropertyName == "IsExpanded") updateSummary();
        };
        foreach (var node in WalkLeftoverNodes(scanResult.Roots)) {
            node.PropertyChanged += onNodeChanged;
        }

        checkAllBtn.Click += (s, e) => {
            foreach (var r in scanResult.Roots) r.IsChecked = true;
            updateSummary();
        };
        uncheckAllBtn.Click += (s, e) => {
            foreach (var r in scanResult.Roots) r.IsChecked = false;
            updateSummary();
        };
        expandBtn.Click += (s, e) => {
            bool expand = (string)expandBtn.Content == "全部展开";
            foreach (var node in WalkLeftoverNodes(scanResult.Roots)) {
                if (node.Children.Count > 0) {
                    node.IsExpanded = node.IsCategory ? true : expand;
                }
            }
            updateSummary();
        };
        skipBtn.Click += (s, e) => CloseSheet(dialog, false);
        deleteBtn.Click += (s, e) => CloseSheet(dialog, true);

        dialog.PreviewKeyDown += (s, e) => {
            if (e.Key == Key.Escape) {
                CloseSheet(dialog, false);
                e.Handled = true;
            }
        };

        updateSummary();
        refreshSummary = updateSummary;
        SetSheetContent(dialog, title, root);
        return dialog;
    }

    bool ShowLeftoverDialog(LeftoverScanResult scanResult, bool unverified) {
        Action refresh;
        var dialog = BuildLeftoverDialog(scanResult, out refresh, unverified);
        return dialog.ShowDialog() == true;
    }

    public Window BuildManualCloseUninstallPrompt(Window owner, string appName, Action<ManualCloseUninstallAction> onChoice) {
        string title = "未检测到卸载完成 · " + appName;
        var dialog = CreateSheet(title, 520, 0, false);
        if (owner != null) dialog.Owner = owner;

        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var badge = new Border {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
            Background = Color("#FFF6E5"),
            BorderBrush = Color("#F4D9AE"),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new WpfPath {
                Width = 17, Height = 17, Stretch = Stretch.Uniform,
                Data = Geometry.Parse("M12,3 L2.5,19.5 H21.5 Z M12,10 V14 M12,17 V17.2"),
                Stroke = Color("#B45309"),
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            }
        };
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(badge);

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock {
            Text = "尚未检测到「" + appName + "」卸载完成",
            FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F"),
            TextWrapping = TextWrapping.Wrap
        });
        titles.Children.Add(new TextBlock {
            Text = "你刚刚手动关闭了等待窗口，系统里仍保留着该软件的安装登记。",
            FontSize = 12, Foreground = Color("#6E6E73"), Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        head.Children.Add(titles);
        body.Children.Add(head);

        var infoBox = new Border {
            Background = Color("#F5F5F7"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(9),
            Padding = new Thickness(14, 11, 14, 11),
            Margin = new Thickness(0, 0, 0, 18),
            Child = new TextBlock {
                Text = "• 如果原厂卸载程序还在运行，建议点「继续等待」，等卸载完成后会自动扫描残留。\n• 如果你已取消卸载，点「停止并退出」即可。\n• 如果确认已经卸载完毕，可点「直接扫描残留」。",
                FontSize = 12.5,
                LineHeight = 20,
                Foreground = Color("#3A3A3C"),
                TextWrapping = TextWrapping.Wrap
            }
        };
        body.Children.Add(infoBox);

        var foot = new DockPanel { LastChildFill = false };
        var abortBtn = new Button {
            Name = "ManualAbortBtn",
            Content = "停止并退出",
            Height = 33,
            Padding = new Thickness(16, 0, 16, 0)
        };
        var scanNowBtn = new Button {
            Name = "ManualScanNowBtn",
            Content = "直接扫描残留",
            Style = (Style)Window.Resources["SoftGreenBtn"],
            Height = 33,
            Padding = new Thickness(15, 0, 15, 0),
            Margin = new Thickness(8, 0, 0, 0)
        };
        var waitBtn = new Button {
            Name = "ManualContinueBtn",
            Content = "继续等待",
            Style = (Style)Window.Resources["PrimaryBtn"],
            Height = 33,
            Padding = new Thickness(18, 0, 18, 0),
            Margin = new Thickness(8, 0, 0, 0),
            IsDefault = true
        };
        DockPanel.SetDock(abortBtn, Dock.Left);
        DockPanel.SetDock(waitBtn, Dock.Right);
        DockPanel.SetDock(scanNowBtn, Dock.Right);
        foot.Children.Add(abortBtn);
        foot.Children.Add(waitBtn);
        foot.Children.Add(scanNowBtn);
        body.Children.Add(foot);

        abortBtn.Click += (s, e) => { if (onChoice != null) onChoice(ManualCloseUninstallAction.Abort); CloseSheet(dialog, false); };
        scanNowBtn.Click += (s, e) => { if (onChoice != null) onChoice(ManualCloseUninstallAction.ScanNow); CloseSheet(dialog, true); };
        waitBtn.Click += (s, e) => { if (onChoice != null) onChoice(ManualCloseUninstallAction.ContinueWaiting); CloseSheet(dialog, false); };
        dialog.PreviewKeyDown += (s, e) => {
            if (e.Key == Key.Escape) {
                if (onChoice != null) onChoice(ManualCloseUninstallAction.ContinueWaiting);
                CloseSheet(dialog, false);
                e.Handled = true;
            }
        };

        SetSheetContent(dialog, title, body);
        return dialog;
    }

    ManualCloseUninstallAction ShowManualCloseUninstallPrompt(Window owner, string appName) {
        var choice = ManualCloseUninstallAction.ContinueWaiting;
        var prompt = BuildManualCloseUninstallPrompt(owner, appName, c => choice = c);
        prompt.ShowDialog();
        return choice;
    }

    public Window BuildUninstallWaitDialog(string appName, UninstallWaitState state, Func<Window, ManualCloseUninstallAction> promptHandler = null) {
        string title = "等待卸载完成 · " + appName;
        var dialog = CreateSheet(title, 540, 0, false);

        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 14), LastChildFill = true };
        var badge = new Border {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
            Background = Color("#E8F8F0"),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = new WpfPath {
                Width = 17, Height = 17, Stretch = Stretch.Uniform,
                Data = Icons.Sparkle,
                Stroke = Color("#059669"),
                StrokeThickness = 1.8,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            }
        };
        DockPanel.SetDock(badge, Dock.Left);
        head.Children.Add(badge);

        var elapsedText = new TextBlock {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = Color("#047857"),
            Text = "已等待 00:00"
        };
        var elapsedPill = new Border {
            Background = Color("#E8F8F0"),
            BorderBrush = Color("#BEEAD3"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(9, 3, 9, 3),
            Margin = new Thickness(12, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Child = elapsedText
        };
        DockPanel.SetDock(elapsedPill, Dock.Right);
        head.Children.Add(elapsedPill);

        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock {
            Text = "正在等待卸载 " + appName,
            FontSize = 15.5, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F"),
            TextTrimming = TextTrimming.CharacterEllipsis
        });
        titles.Children.Add(new TextBlock {
            Text = "请在卸载程序中完成操作。检测到卸载完成后会自动检查残留。",
            FontSize = 11.5, Foreground = Color("#6E6E73"), Margin = new Thickness(0, 2, 0, 0),
            TextWrapping = TextWrapping.Wrap
        });
        head.Children.Add(titles);
        body.Children.Add(head);

        var bar = new ProgressBar {
            IsIndeterminate = true,
            Height = 7,
            Foreground = Color("#059669"),
            Background = Color("#E6F6EE"),
            BorderThickness = new Thickness(0),
            Margin = new Thickness(0, 0, 0, 12)
        };
        body.Children.Add(bar);

        var statusText = new TextBlock {
            Name = "WaitStatusText",
            Text = state.Status,
            FontSize = 12,
            Foreground = Color("#3A3A3C"),
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        var statusBox = new Border {
            Background = Color("#F5F5F7"),
            BorderBrush = Color("#E5E5EA"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(11, 8, 11, 8),
            Child = statusText
        };
        body.Children.Add(statusBox);

        var foot = new DockPanel { Margin = new Thickness(0, 14, 0, 0) };
        var scanBtn = new Button {
            Name = "WaitScanNowBtn",
            Content = "已卸载，检查残留",
            ToolTip = "确认软件已卸载后点击。只扫描文件、快捷方式和注册表，不会自动删除。",
            Style = (Style)Window.Resources["PrimaryBtn"],
            Height = 32,
            Padding = new Thickness(14, 0, 14, 0),
            Margin = new Thickness(8, 0, 0, 0)
        };
        DockPanel.SetDock(scanBtn, Dock.Right);
        foot.Children.Add(scanBtn);
        var stopBtn = new Button {
            Name = "ManualStopWaitBtn",
            Content = "停止等待",
            Style = (Style)Window.Resources["MiniBtn"],
            Height = 32,
            Padding = new Thickness(15, 0, 15, 0),
            Margin = new Thickness(12, 0, 0, 0)
        };
        DockPanel.SetDock(stopBtn, Dock.Right);
        foot.Children.Add(stopBtn);
        foot.Children.Add(new TextBlock {
            Text = "若已卸载但仍在等待，可手动检查残留。",
            FontSize = 11.5,
            Foreground = Color("#86868B"),
            VerticalAlignment = VerticalAlignment.Center,
            TextWrapping = TextWrapping.Wrap
        });
        body.Children.Add(foot);

        var watch = Stopwatch.StartNew();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (s, e) => {
            var ts = watch.Elapsed;
            elapsedText.Text = "已等待 " + ((int)ts.TotalMinutes).ToString("00") + ":" + ts.Seconds.ToString("00");
            statusText.Text = state.Status;
        };
        timer.Start();

        bool manualConfirmed = false;
        bool inPrompt = false;
        Window activePrompt = null;

        Action<ManualCloseUninstallAction> finishWait = action => {
            if (state.AutoCompleted || manualConfirmed || action == ManualCloseUninstallAction.ContinueWaiting) return;
            state.ManualAction = action;
            manualConfirmed = true;
            dialog.Close();
        };
        scanBtn.Click += (s, e) => {
            if (!inPrompt) finishWait(ManualCloseUninstallAction.ScanNow);
        };

        Action requestManualClose = () => {
            if (state.AutoCompleted || manualConfirmed || inPrompt) return;
            inPrompt = true;
            try {
                ManualCloseUninstallAction action;
                if (promptHandler != null) {
                    action = promptHandler(dialog);
                } else {
                    var choice = ManualCloseUninstallAction.ContinueWaiting;
                    var prompt = BuildManualCloseUninstallPrompt(dialog, appName, c => choice = c);
                    activePrompt = prompt;
                    try {
                        prompt.ShowDialog();
                    } finally {
                        activePrompt = null;
                    }
                    action = choice;
                }
                if (state.AutoCompleted) {
                    timer.Stop();
                    if (dialog.IsLoaded) dialog.Close();
                    return;
                }
                finishWait(action);
            } finally {
                inPrompt = false;
            }
        };

        timer.Tick += (s, e) => {
            if (state.AutoCompleted) {
                timer.Stop();
                if (activePrompt != null) {
                    try { activePrompt.Close(); } catch { }
                }
                if (dialog.IsLoaded) {
                    try { dialog.Close(); } catch { }
                }
            }
        };

        dialog.Closing += (s, e) => {
            if (state.AutoCompleted || manualConfirmed) {
                timer.Stop();
                return;
            }
            e.Cancel = true;
            if (!inPrompt) {
                dialog.Dispatcher.BeginInvoke(requestManualClose);
            }
        };
        dialog.Closed += (s, e) => timer.Stop();
        stopBtn.Click += (s, e) => dialog.Close();
        dialog.PreviewKeyDown += (s, e) => {
            if (e.Key == Key.Escape) {
                dialog.Close();
                e.Handled = true;
            }
        };

        SetSheetContent(dialog, title, body);
        return dialog;
    }

    void ShowLeftoverCleanSummary(string appName, LeftoverCleanResult clean) {
        string title = "残留清理完成 · " + appName;
        bool hasFailures = clean.Failures.Count > 0;
        var dialog = CreateSheet(title, hasFailures ? 640 : 500, 0, hasFailures);
        if (hasFailures) { dialog.MinWidth = 480; dialog.MinHeight = 320; }

        var body = new StackPanel { Margin = new Thickness(22, 18, 22, 20) };

        var header = new DockPanel { Margin = new Thickness(0, 0, 0, 14) };
        var iconBox = new Border {
            Width = 36, Height = 36, CornerRadius = new CornerRadius(10),
            Background = Color(hasFailures ? "#FFF6E5" : "#E8F8F0"),
            Margin = new Thickness(0, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center,
            Child = new WpfPath {
                Width = 17, Height = 17, Stretch = Stretch.Uniform,
                Data = Icons.Shield,
                Stroke = Color(hasFailures ? "#B45309" : "#059669"),
                StrokeThickness = 1.9,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            }
        };
        DockPanel.SetDock(iconBox, Dock.Left);
        header.Children.Add(iconBox);
        var titles = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titles.Children.Add(new TextBlock {
            Text = hasFailures ? "残留已大部分清理，部分项目已跳过" : "残留痕迹已全部清理干净",
            FontSize = 15, FontWeight = FontWeights.Bold, Foreground = Color("#1D1D1F")
        });
        titles.Children.Add(new TextBlock {
            Text = appName + " 的所选残留文件与注册表项已处理完毕。",
            FontSize = 12, Foreground = Color("#6E6E73"), Margin = new Thickness(0, 2, 0, 0)
        });
        header.Children.Add(titles);
        body.Children.Add(header);

        // 3 metric cards
        var cards = new Grid { Margin = new Thickness(0, 0, 0, 14) };
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        cards.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        AddReportCard(cards, 0, "文件与目录", clean.DeletedFiles + " 文件", clean.DeletedDirectories + " 个目录已移除", "#1D1D1F");
        AddReportCard(cards, 1, "已释放空间", Entry.Format(clean.DeletedBytes), "已删除残留合计", "#059669");
        AddReportCard(cards, 2, "注册表清理", clean.TotalRegistryDeleted + " 项", clean.DeletedRegistryKeys + " 项键 · " + clean.DeletedRegistryValues + " 项值", "#1D1D1F");
        body.Children.Add(cards);

        if (hasFailures) {
            body.Children.Add(new TextBlock {
                Text = "以下 " + clean.Failures.Count + " 项因被占用或权限不足未能删除：",
                FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = Color("#92400E"),
                Margin = new Thickness(0, 0, 0, 8)
            });
            var rows = clean.Failures.Select(f => new FailureRow { Reason = f.Reason, Path = f.Path }).ToList();
            var listWrap = new Border {
                Background = Color("#FFFFFF"), BorderBrush = Color("#E5E5EA"), BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9), Padding = new Thickness(4), MaxHeight = 200, Margin = new Thickness(0, 0, 0, 14)
            };
            var lb = new ListBox {
                ItemsSource = rows,
                ItemTemplate = BuildFailureRowTemplate(),
                ItemContainerStyle = (Style)Window.Resources["ReadOnlySheetItem"],
                BorderThickness = new Thickness(0), Background = Brushes.Transparent,
                HorizontalContentAlignment = HorizontalAlignment.Stretch, FocusVisualStyle = null
            };
            lb.AddHandler(ButtonBase.ClickEvent, new RoutedEventHandler(SheetAction));
            ScrollViewer.SetHorizontalScrollBarVisibility(lb, ScrollBarVisibility.Disabled);
            listWrap.Child = lb;
            body.Children.Add(listWrap);
        }

        var ok = new Button {
            Content = "完成",
            Style = (Style)Window.Resources["PrimaryBtn"],
            HorizontalAlignment = HorizontalAlignment.Right,
            Height = 32,
            Padding = new Thickness(24, 0, 24, 0),
            IsDefault = true
        };
        ok.Click += (s, e) => CloseSheet(dialog, true);
        dialog.PreviewKeyDown += (s, e) => { if (e.Key == Key.Escape) { CloseSheet(dialog, false); e.Handled = true; } };
        body.Children.Add(ok);

        SetSheetContent(dialog, title, body);
        dialog.ShowDialog();
    }
}
}
