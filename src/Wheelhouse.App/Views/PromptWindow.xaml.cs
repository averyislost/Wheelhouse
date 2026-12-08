using System.Windows;

namespace Wheelhouse.App.Views;

public partial class PromptWindow : Window
{
    public PromptWindow(string title, string message, string initialText)
    {
        InitializeComponent();
        Title = title;
        MessageText.Text = message;
        AnswerBox.Text = initialText;
        Loaded += (_, _) =>
        {
            AnswerBox.Focus();
            AnswerBox.SelectAll();
        };
    }

    public string Answer => AnswerBox.Text.Trim();

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (Answer.Length == 0) return;
        DialogResult = true;
    }
}
