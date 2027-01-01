using System.Windows;
using System.Windows.Media;

namespace ShotOverlay.Views;

/// <summary>Тёмный модальный диалог для сообщений и подтверждений.</summary>
public partial class MessageDialog : Window
{
    private readonly bool _cancelVisible;

    private MessageDialog(Window? owner, string title, string message, string confirmText, bool showCancel, bool danger)
    {
        InitializeComponent();
        _cancelVisible = showCancel;
        TitleText.Text = title;
        MessageText.Text = message;
        ConfirmButton.Content = confirmText;
        CancelButton.Visibility = showCancel ? Visibility.Visible : Visibility.Collapsed;
        ConfirmButton.IsDefault = true;
        CancelButton.IsCancel = showCancel;

        if (danger)
        {
            IconGlyph.Text = "\uE7BA";
            IconGlyph.Foreground = (Brush)FindResource("DangerBrush");
            IconBadge.Background = (Brush)FindResource("DangerBgBrush");
            ConfirmButton.Style = (Style)FindResource("DangerButton");
            ConfirmButton.Background = new SolidColorBrush(Color.FromRgb(229, 72, 77));
            ConfirmButton.Foreground = Brushes.White;
            ConfirmButton.BorderBrush = Brushes.Transparent;
        }

        if (owner != null && owner.IsVisible)
        {
            Owner = owner;
        }
        else
        {
            WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        Loaded += (_, _) =>
        {
            Activate();
            if (showCancel) ConfirmButton.Focus();
            else ConfirmButton.Focus();
        };
    }

    public static void Info(Window? owner, string title, string message)
    {
        var dialog = new MessageDialog(owner, title, message, "Понятно", showCancel: false, danger: false);
        dialog.ShowDialog();
    }

    public static bool Confirm(Window? owner, string title, string message, string confirmText, bool danger = false)
    {
        var dialog = new MessageDialog(owner, title, message, confirmText, showCancel: true, danger: danger);
        return dialog.ShowDialog() == true;
    }

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;

    private void Cancel_Click(object sender, RoutedEventArgs e) => DialogResult = _cancelVisible ? false : true;
}
