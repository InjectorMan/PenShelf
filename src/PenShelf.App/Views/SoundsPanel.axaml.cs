using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Platform.Storage;
using Avalonia.VisualTree;
using PenShelf.App.ViewModels;

namespace PenShelf.App.Views;

public partial class SoundsPanel : UserControl
{
    private ListBoxItem? _dropTarget;

    public SoundsPanel()
    {
        InitializeComponent();
        foreach (var list in new[] { StickerSheet, SongList }) list.Tapped += OnTapped;
        DragDrop.SetAllowDrop(this, true);
        AddHandler(DragDrop.DragOverEvent, OnDragOver);
        AddHandler(DragDrop.DragLeaveEvent, (_, _) => ShowDrop(false, null));
        AddHandler(DragDrop.DropEvent, OnDrop);
    }

    /// <summary>One click opens a sticker or a song, unless it was on a button of its own.</summary>
    private static void OnTapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual source || source.FindAncestorOfType<Button>(includeSelf: true) is not null) return;
        if (source.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext is SoundItemViewModel { OpenCommand: var open }
            && open.CanExecute(null))
            open.Execute(null);
    }

    private void OnDragOver(object? sender, DragEventArgs e)
    {
        var accepts = DataContext is SoundsViewModel { HasPen: true } && e.DataTransfer.Contains(DataFormat.File);
        e.DragEffects = accepts ? DragDropEffects.Copy : DragDropEffects.None;
        ShowDrop(accepts, accepts ? StickerUnder(e) : null);
        e.Handled = true;
    }

    private void OnDrop(object? sender, DragEventArgs e)
    {
        var sticker = StickerUnder(e)?.DataContext as SoundItemViewModel;
        ShowDrop(false, null);
        e.Handled = true;
        if (DataContext is not SoundsViewModel sounds) return;
        var files = e.DataTransfer.TryGetFiles()?.Select(f => f.TryGetLocalPath()).OfType<string>().Where(File.Exists).ToList();
        if (files is { Count: > 0 }) sounds.Add(files, sticker?.Number);
    }

    private static ListBoxItem? StickerUnder(DragEventArgs e) =>
        (e.Source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true) is
            { DataContext: SoundItemViewModel { Number: not null, IsBusy: false } } item ? item : null;

    /// <summary>A ring around the sticker the file would land on, else around the whole page.</summary>
    private void ShowDrop(bool accepts, ListBoxItem? target)
    {
        DropFrame.IsVisible = accepts && target is null;
        if (_dropTarget == target) return;
        _dropTarget?.Classes.Remove("drop");
        _dropTarget = target;
        target?.Classes.Add("drop");
    }
}
