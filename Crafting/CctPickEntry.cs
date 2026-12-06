using System.Windows.Media;

namespace CradleToolkit.Crafting;

/// <summary>选择列表里的一项：key 是要写进文件的值，Name 是给人看的名字。</summary>
internal sealed class CctPickEntry
{
    public CctPickEntry(string key, string name, string detail, ImageSource? image = null, bool isMod = false)
    {
        Key = key;
        Name = name;
        Detail = detail;
        Image = image;
        IsMod = isMod;
    }

    public string Key { get; }

    public string Name { get; }

    /// <summary>第二行的小字：物品的编号、"mod"、类别的 key 等。</summary>
    public string Detail { get; }

    public ImageSource? Image { get; }

    /// <summary>本项目的物品（.citem），列表里标 mod。</summary>
    public bool IsMod { get; }

    /// <summary>搜索用的文字：key 和名字都能搜。</summary>
    public string SearchText => Key + " " + Name;
}
