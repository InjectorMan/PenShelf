using Avalonia;
using Avalonia.Controls;

namespace PenShelf.App.Views;

/// <summary>
/// A panel header: the first child is the heading, the others are actions aligned to the right. When they do not
/// fit on one line (a narrow window, 200 % zoom, a language with long texts), the actions move below the heading
/// and wrap onto as many right-aligned lines as needed, instead of squeezing the heading or being cut off at the
/// panel edge. The heading can also be a longer text with a few buttons, see <see cref="SmallestHeading"/>.
/// </summary>
public sealed class HeaderPanel : Panel
{
    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<HeaderPanel, double>(nameof(Spacing), 8);

    public static readonly StyledProperty<double> RowSpacingProperty =
        AvaloniaProperty.Register<HeaderPanel, double>(nameof(RowSpacing), 4);

    public static readonly StyledProperty<double> SmallestHeadingProperty =
        AvaloniaProperty.Register<HeaderPanel, double>(nameof(SmallestHeading), double.PositiveInfinity);

    public static readonly StyledProperty<double> WrapsBelowProperty =
        AvaloniaProperty.Register<HeaderPanel, double>(nameof(WrapsBelow));

    public static readonly StyledProperty<double> LineHeightProperty =
        AvaloniaProperty.Register<HeaderPanel, double>(nameof(LineHeight));

    /// <summary>
    /// An action that is left out when they are below the heading and do not fit on one line there, because another one tells the same.
    /// </summary>
    public static readonly AttachedProperty<bool> IsOptionalProperty =
        AvaloniaProperty.RegisterAttached<HeaderPanel, Control, bool>("IsOptional");

    public static bool GetIsOptional(Control control) => control.GetValue(IsOptionalProperty);
    public static void SetIsOptional(Control control, bool value) => control.SetValue(IsOptionalProperty, value);

    static HeaderPanel() =>
        AffectsMeasure<HeaderPanel>(SpacingProperty, RowSpacingProperty, SmallestHeadingProperty, WrapsBelowProperty, LineHeightProperty);

    private List<List<Control>> _lines = [];
    private List<Control> _leftOut = [];

    /// <summary>Gap between the heading and the actions, and between the actions.</summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>Gap between lines when the header takes more than one.</summary>
    public double RowSpacing
    {
        get => GetValue(RowSpacingProperty);
        set => SetValue(RowSpacingProperty, value);
    }

    /// <summary>A heading that wraps onto more lines stays next to the actions as long as it gets this width there.</summary>
    public double SmallestHeading
    {
        get => GetValue(SmallestHeadingProperty);
        set => SetValue(SmallestHeadingProperty, value);
    }

    /// <summary>
    /// With less room than that the actions are always below the heading. In a list whose rows have different actions, and others while
    /// something happens to them, all the rows are the same then.
    /// </summary>
    public double WrapsBelow
    {
        get => GetValue(WrapsBelowProperty);
        set => SetValue(WrapsBelowProperty, value);
    }

    /// <summary>The smallest height of a line of actions below the heading, for the same reason.</summary>
    public double LineHeight
    {
        get => GetValue(LineHeightProperty);
        set => SetValue(LineHeightProperty, value);
    }

    /// <summary>True when the actions are below the heading.</summary>
    public bool IsWrapped { get; private set; }

    private Control? Heading => Children.Count > 0 && Children[0].IsVisible ? Children[0] : null;
    private List<Control> Actions => Children.Skip(1).Where(c => c.IsVisible).ToList();

    private double LineWidth(IReadOnlyList<Control> line) =>
        line.Sum(c => c.DesiredSize.Width) + Spacing * Math.Max(0, line.Count - 1);

    private static double HeightOf(IReadOnlyList<Control> line) =>
        line.Select(c => c.DesiredSize.Height).DefaultIfEmpty(0).Max();

    private double WrappedHeightOf(IReadOnlyList<Control> line) => Math.Max(HeightOf(line), LineHeight);

    protected override Size MeasureOverride(Size availableSize)
    {
        var infinite = new Size(double.PositiveInfinity, double.PositiveInfinity);
        var actions = Actions;
        foreach (var action in actions) action.Measure(infinite);
        var actionsWidth = LineWidth(actions);

        _leftOut = [];

        var heading = Heading;
        heading?.Measure(infinite);
        var headingWidth = heading?.DesiredSize.Width ?? 0;
        var gap = heading is not null && actions.Count > 0 ? Spacing : 0;
        IsWrapped = heading is not null && actions.Count > 0
            && (availableSize.Width < WrapsBelow || Math.Min(headingWidth, SmallestHeading) + gap + actionsWidth > availableSize.Width);

        if (!IsWrapped)
        {
            _lines = [actions];
            heading?.Measure(new Size(Math.Max(0, availableSize.Width - gap - actionsWidth), availableSize.Height));
            return new Size((heading?.DesiredSize.Width ?? 0) + gap + actionsWidth,
                Math.Max(heading?.DesiredSize.Height ?? 0, HeightOf(actions)));
        }

        heading!.Measure(availableSize);
        if (actionsWidth > availableSize.Width && !actions.All(GetIsOptional)) _leftOut = actions.Where(GetIsOptional).ToList();
        _lines = Wrap(actions.Except(_leftOut).ToList(), availableSize.Width);
        var height = heading.DesiredSize.Height + _lines.Sum(l => RowSpacing + WrappedHeightOf(l));
        var width = Math.Max(heading.DesiredSize.Width, _lines.Max(LineWidth));
        return new Size(Math.Min(availableSize.Width, width), height);
    }

    /// <summary>Fills lines in order; an action wider than the whole line gets a line of its own.</summary>
    private List<List<Control>> Wrap(List<Control> actions, double width)
    {
        var lines = new List<List<Control>> { new() };
        foreach (var action in actions)
        {
            var line = lines[^1];
            if (line.Count > 0 && LineWidth(line) + Spacing + action.DesiredSize.Width > width) lines.Add(line = []);
            line.Add(action);
        }
        return lines;
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var heading = Heading;
        var headingHeight = heading?.DesiredSize.Height ?? 0;
        double top;

        if (!IsWrapped)
        {
            var actions = _lines.Count > 0 ? _lines[0] : [];
            var rowHeight = Math.Max(headingHeight, HeightOf(actions));
            var gap = heading is not null && actions.Count > 0 ? Spacing : 0;
            heading?.Arrange(new Rect(0, (rowHeight - headingHeight) / 2,
                Math.Max(0, finalSize.Width - gap - LineWidth(actions)), headingHeight));
            ArrangeLine(actions, 0, rowHeight, finalSize.Width);
            return finalSize;
        }

        heading?.Arrange(new Rect(0, 0, finalSize.Width, headingHeight));
        foreach (var action in _leftOut) action.Arrange(default);
        top = headingHeight;
        foreach (var line in _lines)
        {
            top += RowSpacing;
            var lineHeight = WrappedHeightOf(line);
            ArrangeLine(line, top, lineHeight, finalSize.Width);
            top += lineHeight;
        }
        return finalSize;
    }

    /// <summary>Right-aligned, all as tall as the tallest, like buttons in a grid row.</summary>
    private void ArrangeLine(List<Control> line, double top, double height, double width)
    {
        var x = Math.Max(0, width - LineWidth(line));
        foreach (var action in line)
        {
            action.Arrange(new Rect(x, top, action.DesiredSize.Width, height));
            x += action.DesiredSize.Width + Spacing;
        }
    }
}
