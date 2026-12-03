using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace ETab.UI;

internal static class TrayEditorStyle
{
    internal static ControlTemplate Input(TrayMenuWindow menu)
    {
        var host = new FrameworkElementFactory(typeof(ScrollViewer), "PART_ContentHost");
        var template = Frame(typeof(TextBox), host, 6);
        AddState(template, UIElement.IsKeyboardFocusWithinProperty, Border.BorderBrushProperty, menu.MenuFocus);
        return template;
    }

    internal static ControlTemplate ActionButton(TrayMenuWindow menu)
    {
        var label = new FrameworkElementFactory(typeof(ContentPresenter));
        label.SetValue(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Center);
        label.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);
        label.SetValue(ContentPresenter.RecognizesAccessKeyProperty, true);
        var template = Frame(typeof(Button), label, 6);
        AddState(template, UIElement.IsMouseOverProperty, Border.BackgroundProperty, menu.MenuAccent);
        AddState(template, Button.IsPressedProperty, Border.BorderBrushProperty, menu.MenuFocus);
        AddState(template, UIElement.IsKeyboardFocusedProperty, Border.BorderBrushProperty, menu.MenuFocus);
        return template;
    }

    internal static ControlTemplate FolderList(TrayMenuWindow menu)
    {
        var scroll = new FrameworkElementFactory(typeof(ScrollViewer));
        scroll.SetValue(ScrollViewer.VerticalScrollBarVisibilityProperty, ScrollBarVisibility.Auto);
        scroll.SetValue(ScrollViewer.HorizontalScrollBarVisibilityProperty, ScrollBarVisibility.Disabled);
        scroll.SetValue(FrameworkElement.StyleProperty, ScrollViewerStyle(menu));
        scroll.AppendChild(new FrameworkElementFactory(typeof(ItemsPresenter)));
        return Frame(typeof(ListBox), scroll, 8);
    }

    internal static Style ScrollViewerStyle(TrayMenuWindow menu)
    {
        var templates = new ResourceDictionary
        {
            Source = new Uri("/E-Tab;component/UI/TrayScrollBar.xaml", UriKind.Relative),
        };
        var bar = new Style(typeof(System.Windows.Controls.Primitives.ScrollBar));
        bar.Setters.Add(new Setter(FrameworkElement.WidthProperty, 10d));
        bar.Setters.Add(new Setter(Control.BackgroundProperty, menu.MenuHover));
        bar.Setters.Add(new Setter(Control.ForegroundProperty, menu.MenuSecondaryText));
        bar.Setters.Add(new Setter(Control.TemplateProperty, templates["TrayScrollBarTemplate"]));
        var viewer = new Style(typeof(ScrollViewer));
        viewer.Resources.Add(typeof(System.Windows.Controls.Primitives.ScrollBar), bar);
        return viewer;
    }

    internal static ControlTemplate FolderRow(TrayMenuWindow menu)
    {
        var label = new FrameworkElementFactory(typeof(ContentPresenter));
        var template = Frame(typeof(ListBoxItem), label, 5);
        AddState(template, UIElement.IsMouseOverProperty, Border.BackgroundProperty, menu.MenuHover);
        AddState(template, ListBoxItem.IsSelectedProperty, Border.BackgroundProperty, menu.MenuAccent);
        AddState(template, UIElement.IsKeyboardFocusedProperty, Border.BorderBrushProperty, menu.MenuFocus);
        return template;
    }

    private static ControlTemplate Frame(Type control, FrameworkElementFactory content, double radius)
    {
        var border = new FrameworkElementFactory(typeof(Border), "Chrome");
        border.SetValue(Border.CornerRadiusProperty, new CornerRadius(radius));
        border.SetValue(Border.BackgroundProperty, new TemplateBindingExtension(Control.BackgroundProperty));
        border.SetValue(Border.BorderBrushProperty, new TemplateBindingExtension(Control.BorderBrushProperty));
        border.SetValue(Border.BorderThicknessProperty, new TemplateBindingExtension(Control.BorderThicknessProperty));
        border.SetValue(Border.PaddingProperty, new TemplateBindingExtension(Control.PaddingProperty));
        border.SetValue(UIElement.SnapsToDevicePixelsProperty, true);
        border.AppendChild(content);
        return new ControlTemplate(control) { VisualTree = border };
    }

    private static void AddState(ControlTemplate template, DependencyProperty state, DependencyProperty property, Brush brush)
    {
        var trigger = new Trigger { Property = state, Value = true };
        trigger.Setters.Add(new Setter(property, brush, "Chrome"));
        template.Triggers.Add(trigger);
    }
}
