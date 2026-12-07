using System.Windows.Input;

namespace CradleToolkit.Editors;

/// <summary>Gets the real key from a key event. With a Chinese IME active, letter keys arrive as <see cref="Key.ImeProcessed"/> and the real key is in <see cref="KeyEventArgs.ImeProcessedKey"/>; Alt combinations arrive as <see cref="Key.System"/>.</summary>
public static class CradleKeys
{
    public static Key Of(KeyEventArgs e) => e.Key switch
    {
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.System => e.SystemKey,
        _ => e.Key,
    };
}
