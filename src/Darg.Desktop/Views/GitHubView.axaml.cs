using Avalonia.Controls;
using Avalonia.Interactivity;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class GitHubView : UserControl
{
    public GitHubView() => InitializeComponent();

    void OnMarkdownLoaded(object? sender, RoutedEventArgs e)
    {
        if (sender is not MarkdownView md) return;
        md.LinkClicked -= Browse;
        md.LinkClicked += Browse;
    }

    void Browse(string link) => (DataContext as GitHubViewModel)?.Browse(link);
}
