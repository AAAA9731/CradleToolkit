using System.Windows.Media;

namespace CradleToolkit.Crafting;

/// <summary>An entry in a pick list: key is the value written to the file, Name is the name shown to people.</summary>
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

    /// <summary>Small text on the second line: the item's index, "mod", the category key, etc.</summary>
    public string Detail { get; }

    public ImageSource? Image { get; }

    /// <summary>An item from this project (.citem), marked mod in the list.</summary>
    public bool IsMod { get; }

    /// <summary>Text to search: both key and name are searchable.</summary>
    public string SearchText => Key + " " + Name;
}
