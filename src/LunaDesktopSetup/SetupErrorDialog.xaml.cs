using System.Runtime.InteropServices;
using System.Windows;

namespace LunaDesktopSetup;

public partial class SetupErrorDialog : Window
{
    private readonly Action<string> copyText;

    public SetupErrorDialog(string message, string diagnosticReport, Action<string>? copyText = null)
    {
        this.copyText = copyText ?? Clipboard.SetText;
        InitializeComponent();
        Summary.Text = message;
        Report.Text = diagnosticReport;
        Width = Math.Min(Width, SystemParameters.WorkArea.Width);
        Height = Math.Min(Height, SystemParameters.WorkArea.Height);
    }

    private void CopyReport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            copyText(Report.Text);
            CopyStatus.Text = "Скопировано";
        }
        catch (ExternalException)
        {
            CopyStatus.Text = "Буфер обмена занят. Повторите копирование.";
        }
    }
}
