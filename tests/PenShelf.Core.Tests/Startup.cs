using System.Runtime.CompilerServices;
using PenShelf.Core.Transfers;

namespace PenShelf.Core.Tests;

internal static class Startup
{
    /// <summary>Folders that stand for pens do not need a moment to disappear.</summary>
    [ModuleInitializer]
    internal static void Initialize() => TransferQueue.LeavingTime = TimeSpan.Zero;
}
