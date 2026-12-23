using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using EarPC.Bluetooth;

namespace EarPC.App.Services;

/// <summary>Translates static XAML text of every window as it loads. Text set later in code uses UiText.T directly.</summary>
internal static class UiTranslator
{
    public static void Install()
    {
        if (UiText.Strings.Count > 0)
        {
            EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
                new RoutedEventHandler((sender, _) => Translate((DependencyObject)sender)));
        }
    }

    private static void Translate(DependencyObject node)
    {
        if (node is Window window)
        {
            window.Title = UiText.T(window.Title);
        }
        if (node is TextBlock text && text.Inlines.Count <= 1 && !BindingOperations.IsDataBound(text, TextBlock.TextProperty))
        {
            string translated = UiText.T(text.Text);
            if (translated != text.Text)
            {
                text.Text = translated;
            }
        }
        if (node is ContentControl { Content: string content } control and not Window)
        {
            control.Content = UiText.T(content);
        }
        if (node is FrameworkElement { ToolTip: string tip } element)
        {
            element.ToolTip = UiText.T(tip);
        }
        foreach (DependencyObject child in LogicalTreeHelper.GetChildren(node).OfType<DependencyObject>())
        {
            Translate(child);
        }
    }
}
