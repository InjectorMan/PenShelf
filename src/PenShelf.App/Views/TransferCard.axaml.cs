using System.ComponentModel;
using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class TransferCard : UserControl
{
    /// <summary>How much of each waiting card shows below the one in front of it.</summary>
    private const double Peek = 8;

    private TransferBarViewModel? _viewModel;
    private string? _title;

    public TransferCard()
    {
        InitializeComponent();
        StackEdges.PointerPressed += (_, e) =>
        {
            if (_viewModel is not { HasQueue: true } vm) return;
            vm.IsQueueOpen = true;
            e.Handled = true;
        };
    }

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_viewModel is not null) _viewModel.PropertyChanged -= OnViewModelChanged;
        _viewModel = DataContext as TransferBarViewModel;
        if (_viewModel is not null) _viewModel.PropertyChanged += OnViewModelChanged;
        ArrangeStack();
    }

    private void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(TransferBarViewModel.QueuedCount) or nameof(TransferBarViewModel.IsQueueOpen):
                ArrangeStack();
                break;
            case nameof(TransferBarViewModel.ActiveTitle):
                var title = _viewModel?.ActiveTitle;
                // The next one was behind the finished one: it comes to the front.
                if (_title is not null && title is not null) ComeForward();
                _title = title;
                break;
        }
    }

    private void ArrangeStack()
    {
        var edges = _viewModel is not { IsQueueOpen: false } vm ? 0 : Math.Min(vm.QueuedCount, 2);
        Front.Margin = new Thickness(0, 0, 0, edges * Peek);
        NearEdge.Margin = new Thickness(9, 0, 9, (edges - 1) * Peek);
    }

    private void ComeForward()
    {
        _ = new Animation
        {
            Duration = TimeSpan.FromMilliseconds(280),
            Easing = new CubicEaseOut(),
            Children = { Frame(0, 0.4, Peek, 0.94), Frame(1, 1, 0, 1) },
        }.RunAsync(Front);

        static KeyFrame Frame(double cue, double opacity, double y, double scale) => new()
        {
            Cue = new Cue(cue),
            Setters =
            {
                new Setter(OpacityProperty, opacity),
                new Setter(TranslateTransform.YProperty, y),
                new Setter(ScaleTransform.ScaleXProperty, scale),
            },
        };
    }
}
