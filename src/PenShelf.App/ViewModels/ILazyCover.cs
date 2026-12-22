namespace PenShelf.App.ViewModels;

/// <summary>Something with a picture worth loading only while it is on screen or close to it.</summary>
public interface ILazyCover
{
    /// <param name="near">True when the card came near the visible part of the list, false when it left it.</param>
    void ShowCover(bool near);
}
