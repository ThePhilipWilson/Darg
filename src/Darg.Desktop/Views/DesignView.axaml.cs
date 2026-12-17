using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Darg.Desktop.ViewModels;

namespace Darg.Desktop.Views;

public partial class DesignView : UserControl
{
    public static readonly IValueConverter ChangeLabel = new FuncValueConverter<bool, string>(changing => changing ? "Cancel" : "Change");

    StickToBottom? _follow;
    DesignViewModel? _vm;

    public DesignView()
    {
        InitializeComponent();
        InitializeComponentState();
    }

    void InitializeComponentState()
    {
        _follow = new StickToBottom(ChatScroll, ChatToBottom);
        MiddleScroll.On(ChatScroll);
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null) { _vm.QuestionShown -= ShowQuestion; _vm.ChatShown -= ShowChat; }
        _vm = DataContext as DesignViewModel;
        if (_vm is not null) { _vm.QuestionShown += ShowQuestion; _vm.ChatShown += ShowChat; }
    }

    void ShowQuestion(PlanQuestionRow question) =>
        UiThreads.Real.Post(() =>
        {
            UpdateLayout();
            var box = PageParts.GetVisualDescendants().OfType<Border>().FirstOrDefault(b => b.Classes.Contains("question") && b.DataContext == question);
            box?.BringIntoView();
        }, UiPriority.Loaded);

    void ShowChat() => _follow?.Reset();
}
