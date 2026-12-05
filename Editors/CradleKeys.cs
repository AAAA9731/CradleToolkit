using System.Windows.Input;

namespace CradleToolkit.Editors;

/// <summary>取键事件里的真正按键。输入法中文模式下字母键是 <see cref="Key.ImeProcessed"/>，真正的键在 <see cref="KeyEventArgs.ImeProcessedKey"/>；Alt 组合是 <see cref="Key.System"/>。</summary>
public static class CradleKeys
{
    public static Key Of(KeyEventArgs e) => e.Key switch
    {
        Key.ImeProcessed => e.ImeProcessedKey,
        Key.System => e.SystemKey,
        _ => e.Key,
    };
}
