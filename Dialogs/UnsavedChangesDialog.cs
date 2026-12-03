using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace GlassDesk.Dialogs;

public enum UnsavedChoice
{
    Save,
    Discard,
    Cancel
}

/// <summary>三个明确按钮的未保存确认框：保存 / 丢弃 / 取消。</summary>
public sealed class UnsavedChangesDialog : Window
{
    public UnsavedChangesDialog(string message)
    {
        Title = "GlassDesk";
        Width = 440;
        SizeToContent = SizeToContent.Height;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStyle = WindowStyle.ToolWindow;
        Background = (Brush?)Application.Current.TryFindResource("CardBackground")
                     ?? SystemColors.WindowBrush;

        var root = new Grid { Margin = new Thickness(24, 22, 24, 18) };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var text = new TextBlock
        {
            Text = message,
            TextWrapping = TextWrapping.Wrap,
            FontSize = 13,
            LineHeight = 22
        };
        text.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimary");
        root.Children.Add(text);

        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 22, 0, 0)
        };
        Grid.SetRow(buttons, 1);

        var save = CreateButton("保存", "PrimaryButton", UnsavedChoice.Save);
        var discard = CreateButton("丢弃", "GhostButton", UnsavedChoice.Discard);
        var cancel = CreateButton("取消", "GhostButton", UnsavedChoice.Cancel);

        save.Margin = new Thickness(0, 0, 8, 0);
        discard.Margin = new Thickness(0, 0, 8, 0);
        buttons.Children.Add(save);
        buttons.Children.Add(discard);
        buttons.Children.Add(cancel);
        root.Children.Add(buttons);

        Content = root;
    }

    public UnsavedChoice Choice { get; private set; } = UnsavedChoice.Cancel;

    private Button CreateButton(string content, string styleKey, UnsavedChoice choice)
    {
        var button = new Button
        {
            Content = content,
            Height = 30,
            MinWidth = 76,
            Padding = new Thickness(16, 0, 16, 0)
        };
        button.SetResourceReference(FrameworkElement.StyleProperty, styleKey);
        button.Click += (_, _) =>
        {
            Choice = choice;
            Close();
        };
        return button;
    }
}
