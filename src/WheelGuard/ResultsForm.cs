using System.Diagnostics;
using WheelGuard.Core;

namespace WheelGuard;

/// <summary>Shows the most recent saved mouse test.</summary>
internal sealed class ResultsForm : Form
{
    public ResultsForm(CalibrationRecord record)
    {
        Text = "WheelGuard - Last test results";
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(520, 560);
        MinimumSize = new Size(440, 400);
        MaximizeBox = false;
        MinimizeBox = false;
        Padding = new Padding(16);

        var when = record.TimestampUtc.ToLocalTime();
        var header = new Label
        {
            Dock = DockStyle.Top,
            Height = 52,
            Font = new Font(Font.FontFamily, 11, FontStyle.Bold),
            Text = $"Test from {when:dddd d MMM yyyy, HH:mm}\n" +
                   (record.Applied ? "These settings were applied." : "These settings were NOT applied."),
        };

        var view = new CalibrationReportView { Dock = DockStyle.Fill };
        view.ShowRecord(record);

        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, FlowDirection = FlowDirection.RightToLeft, Height = 40 };
        var close = new Button { Text = "Close", AutoSize = true };
        close.Click += (_, _) => Close();
        var folder = new Button { Text = "Open folder with all tests", AutoSize = true };
        folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(CalibrationStore.DefaultDirectory);
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{CalibrationStore.DefaultDirectory}\"") { UseShellExecute = true });
        };
        buttons.Controls.Add(close);
        buttons.Controls.Add(folder);
        AcceptButton = close;
        CancelButton = close;

        Controls.Add(view);
        Controls.Add(header);
        Controls.Add(buttons);
    }
}
