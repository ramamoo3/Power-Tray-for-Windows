using System.Windows;
using PowerTray.Core;

namespace PowerTray.App;

public partial class RestorePreviewDialog : Window
{
    public bool Confirmed { get; private set; }

    public RestorePreviewDialog(
        IReadOnlyList<string> recordedItems,
        JournalReadStatus journalStatus,
        bool hasManualFanOnlyHint)
    {
        InitializeComponent();

        if (journalStatus is JournalReadStatus.Corrupt or JournalReadStatus.UnsupportedSchema or JournalReadStatus.IoError)
        {
            IntroText.Text = $"The recovery journal is unreadable ({journalStatus}). Power Tray will preserve the file untouched and attempt a safe live Auto check on verified hardware.";
            ItemsList.ItemsSource = new[] { $"Unreadable recovery journal ({journalStatus})" };
            NoteText.Text = "If you only need fans returned to Auto, use Return to Auto directly instead of a full restore.";
        }
        else if (recordedItems.Count == 0)
        {
            IntroText.Text = "No recorded setting changes remain in the recovery journal.";
            ItemsList.ItemsSource = new[] { "Everything matches your original recorded state." };
            NoteText.Text = "Running Restore will verify state without rewriting unrelated settings.";
            BtnConfirm.Content = "Verify";
        }
        else
        {
            IntroText.Text = "Power Tray will switch to monitoring mode and attempt to restore the recorded items below:";
            ItemsList.ItemsSource = recordedItems;
            NoteText.Text = hasManualFanOnlyHint
                ? "Tip: If you only want fans back on OEM Auto while keeping your power profile, click Cancel and use Return to Auto."
                : "Already-restored items are verified without replay. Any unavailable device item stays recorded for retry.";
        }
    }

    private void OnCancelClick(object sender, RoutedEventArgs e)
    {
        Confirmed = false;
        Close();
    }

    private void OnRestoreClick(object sender, RoutedEventArgs e)
    {
        Confirmed = true;
        Close();
    }
}
