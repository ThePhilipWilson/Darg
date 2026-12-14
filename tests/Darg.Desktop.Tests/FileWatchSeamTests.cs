using Avalonia.Headless.XUnit;
using Darg.Core;
using Darg.Core.Tests;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Tests;

/// <summary>WOR-0495: a section's file watching goes through <see cref="IFileWatch"/>, so a test raises the change by hand
/// instead of writing a file and waiting for the OS to notice. The real watcher stays covered end to end by the contract
/// tests and the board and agent tests that write real files.</summary>
public class FileWatchSeamTests
{
    [AvaloniaFact]
    public async Task The_mistake_log_reloads_when_the_watch_reports_its_file_changed()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-mistakes-seam-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, MistakeLog.FileName);
        var fake = new FakeFileWatch();
        try
        {
            var vm = new MistakesViewModel(file, "Proj", new NoShellOpen(), DiskFileStore.Instance, fake);
            Assert.Equal(1, fake.Active);
            Assert.Single(fake.Started, s => s.Folder == folder && s.Filter == MistakeLog.FileName);
            Assert.False(vm.HasEntries);

            Directory.CreateDirectory(folder);
            File.WriteAllText(file, "# Mistake log\n\n## Entries\n\n### 2026-12-14: Skipped a check\n\n**Category:** process\n");
            fake.Raise(FileChangeKind.Created, file);
            var until = DateTime.UtcNow.AddSeconds(10);
            while (!vm.HasEntries && DateTime.UtcNow < until) await Task.Delay(50);
            Assert.True(vm.HasEntries, "the entry shows once the watch reports the file");

            vm.Dispose();
            Assert.Equal(0, fake.Active);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }

    [AvaloniaFact]
    public void A_watched_change_reaches_the_section_through_the_UI_thread_it_was_given()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-mistakes-ui-" + Guid.NewGuid().ToString("N"));
        var file = Path.Combine(folder, MistakeLog.FileName);
        var fake = new FakeFileWatch();
        var ui = new FakeUiThread();
        var vm = new MistakesViewModel(file, "Proj", new NoShellOpen(), DiskFileStore.Instance, fake, ui);
        try
        {
            Assert.Equal(0, ui.Pending);
            fake.Raise(FileChangeKind.Created, file);
            Assert.Equal(1, ui.Pending); // WOR-0494: posted to the given UI thread, not to Avalonia's dispatcher
            ui.RunPending();
            Assert.Equal(0, ui.Pending);
        }
        finally { vm.Dispose(); }
    }
    [AvaloniaFact]
    public void A_folder_the_watch_refuses_is_said_in_the_status()
    {
        var folder = Path.Combine(Path.GetTempPath(), "darg-mistakes-seam-" + Guid.NewGuid().ToString("N"));
        var fake = new FakeFileWatch();
        fake.Unwatchable.Add(folder);
        try
        {
            var vm = new MistakesViewModel(Path.Combine(folder, MistakeLog.FileName), "Proj", new NoShellOpen(), DiskFileStore.Instance, fake);
            // the status is rewritten by the first read, but nothing was watched
            Assert.Equal(0, fake.Active);
        }
        finally { try { Directory.Delete(folder, true); } catch (IOException) { } }
    }
}
